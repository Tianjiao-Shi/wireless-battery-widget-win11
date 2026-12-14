using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WirelessBatteryWidget.Services;

namespace WirelessBatteryWidget;

public partial class MainWindow : Window
{
    private const int LowBatteryThreshold = 20;
    private const double BarMaxWidth = 46.0;

    // Right offset (in logical DIPs) reserved for the Win11 secondary taskbar clock + right padding.
    private const double SecondaryClockReserveDip = 88.0;

    private const string StartupKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
    private const string StartupValueName = "WirelessBatteryWidget";
    private const string PersonalizeKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize";

    private readonly BatteryCoordinator _coordinator = new();
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly DispatcherTimer _dockSyncTimer;

    private BatterySnapshot? _lastSnapshot;
    private ContextMenu? _activeContextMenu;
    private bool _refreshing;
    private bool _isHovered;
    private bool _isLowBattery;
    private bool _pulseActive;
    private bool _isLightTheme;

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        _isLightTheme = DetectSystemLightTaskbar();

        _autoRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            if (!_refreshing) await RefreshAsync(animateBars: false);
        };

        _dockSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _dockSyncTimer.Tick += (_, _) => SyncToTaskbar();

        SourceInitialized += (_, _) => ApplyWindowStyles();
        SizeChanged += (_, _) => SyncToTaskbar();
        Deactivated += (_, _) =>
        {
            if (_activeContextMenu is { IsOpen: true })
            {
                _activeContextMenu.IsOpen = false;
            }
            // Re-assert topmost immediately so clicking the taskbar never covers the widget.
            SyncToTaskbar();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, SyncToTaskbar);
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        Loaded += async (_, _) =>
        {
            ApplyThemeToStaticChrome();
            SyncToTaskbar();
            _dockSyncTimer.Start();
            _autoRefreshTimer.Start();
            await RefreshAsync(animateBars: true);
        };

        Closed += (_, _) =>
        {
            _autoRefreshTimer.Stop();
            _dockSyncTimer.Stop();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        };
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(SyncToTaskbar);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        Dispatcher.Invoke(() =>
        {
            var nextLight = DetectSystemLightTaskbar();
            if (nextLight == _isLightTheme) return;
            _isLightTheme = nextLight;
            ApplyThemeToStaticChrome();
            ReapplySnapshot(animateBars: false);
        });
    }

    private static bool DetectSystemLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: false);
            if (key?.GetValue("SystemUsesLightTheme") is int value)
            {
                return value == 1;
            }
        }
        catch
        {
            // Default to dark taskbar palette if registry query fails.
        }
        return false;
    }

    private void ApplyThemeToStaticChrome()
    {
        var trackColor = _isLightTheme ? "#22000000" : "#24FFFFFF";
        KeyboardTrack.Background = BrushFromHex(trackColor);
        MouseTrack.Background = BrushFromHex(trackColor);

        LowAlertPill.Background = BrushFromHex(_isLightTheme ? "#28E11D48" : "#38FB7185");
        LowAlertText.Foreground = BrushFromHex(_isLightTheme ? "#BE123C" : "#FECDD3");
        UpdatePillChrome();
    }

    private void ApplyWindowStyles()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    private void SyncToTaskbar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || ActualWidth <= 0 || ActualHeight <= 0) return;

        if (_settings.DockMode == DockMode.SecondaryTaskbar)
        {
            var secondaryTaskbar = FindSecondaryTaskbar();
            if (secondaryTaskbar != IntPtr.Zero && IsWindowVisible(secondaryTaskbar))
            {
                DockInsideTaskbar(hwnd, secondaryTaskbar, isPrimaryTaskbar: false);
                return;
            }
        }
        else if (_settings.DockMode == DockMode.PrimaryTaskbar)
        {
            var primaryTb = FindPrimaryTaskbar();
            if (primaryTb != IntPtr.Zero && IsWindowVisible(primaryTb))
            {
                DockInsideTaskbar(hwnd, primaryTb, isPrimaryTaskbar: true);
                return;
            }
        }

        // Primary bottom-right (explicit mode or fallback when secondary taskbar is unavailable).
        var primaryTaskbar = FindPrimaryTaskbar();
        if (primaryTaskbar != IntPtr.Zero && IsFullscreenCoveringMonitorOf(primaryTaskbar))
        {
            if (IsVisible) Hide();
            return;
        }

        var area = SystemParameters.WorkArea;
        if (!IsVisible) Show();
        Left = area.Right - ActualWidth - 12;
        Top = area.Bottom - ActualHeight - 10;
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void DockInsideTaskbar(IntPtr hwnd, IntPtr targetTaskbar, bool isPrimaryTaskbar)
    {
        if (IsFullscreenCoveringMonitorOf(targetTaskbar))
        {
            if (IsVisible) Hide();
            return;
        }

        if (!IsVisible) Show();

        GetWindowRect(targetTaskbar, out var tbRect);
        var dpi = GetDpiForWindow(targetTaskbar);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;

        var widgetWidthPx = (int)Math.Round(ActualWidth * scale);
        var widgetHeightPx = (int)Math.Round(ActualHeight * scale);
        var tbHeight = tbRect.Bottom - tbRect.Top;
        var targetY = tbRect.Top + (tbHeight - widgetHeightPx) / 2;

        int targetX;
        if (isPrimaryTaskbar)
        {
            var trayNotify = FindWindowEx(targetTaskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            var gapPx = (int)Math.Round(8.0 * scale);
            if (trayNotify != IntPtr.Zero && GetWindowRect(trayNotify, out var trayRect) && trayRect.Left > tbRect.Left)
            {
                targetX = trayRect.Left - gapPx - widgetWidthPx;
            }
            else
            {
                var fallbackReservePx = (int)Math.Round(240.0 * scale);
                targetX = tbRect.Right - fallbackReservePx - widgetWidthPx;
            }
            targetX = Math.Max(tbRect.Left + gapPx, targetX);
        }
        else
        {
            var clockReservePx = (int)Math.Round(SecondaryClockReserveDip * scale);
            targetX = tbRect.Right - clockReservePx - widgetWidthPx;
        }

        SetWindowPos(
            hwnd,
            HWND_TOPMOST,
            targetX,
            targetY,
            widgetWidthPx,
            widgetHeightPx,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private static IntPtr FindPrimaryTaskbar() => FindWindowByClassName("Shell_TrayWnd");

    private static IntPtr FindSecondaryTaskbar() => FindWindowByClassName("Shell_SecondaryTrayWnd");

    private static IntPtr FindWindowByClassName(string targetClass)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            var sb = new StringBuilder(64);
            GetClassName(hWnd, sb, sb.Capacity);
            if (sb.ToString() == targetClass)
            {
                found = hWnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static bool IsFullscreenCoveringMonitorOf(IntPtr taskbarHwnd)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == taskbarHwnd) return false;

        var cls = new StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        var className = cls.ToString();
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "XamlExplorerHostIslandWindow" or "TopLevelWindowForOverflowXamlIsland")
        {
            return false;
        }

        var tbMonitor = MonitorFromWindow(taskbarHwnd, MONITOR_DEFAULTTONEAREST);
        var fgMonitor = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
        if (tbMonitor == IntPtr.Zero || tbMonitor != fgMonitor) return false;

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(tbMonitor, ref mi)) return false;
        if (!GetWindowRect(fg, out var fgRect)) return false;

        return fgRect.Left <= mi.rcMonitor.Left
               && fgRect.Top <= mi.rcMonitor.Top
               && fgRect.Right >= mi.rcMonitor.Right
               && fgRect.Bottom >= mi.rcMonitor.Bottom;
    }

    private void Root_MouseEnter(object sender, MouseEventArgs e)
    {
        _isHovered = true;
        UpdatePillChrome();
    }

    private void Root_MouseLeave(object sender, MouseEventArgs e)
    {
        _isHovered = false;
        UpdatePillChrome();
    }

    private async void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_activeContextMenu is { IsOpen: true })
        {
            _activeContextMenu.IsOpen = false;
            return;
        }
        if (!_refreshing)
        {
            await RefreshAsync(animateBars: true);
        }
    }

    private void Root_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_activeContextMenu is { IsOpen: true })
        {
            _activeContextMenu.IsOpen = false;
        }

        var menuStyleKey = _isLightTheme ? "LightContextMenuStyle" : "DarkContextMenuStyle";
        var itemStyleKey = _isLightTheme ? "LightMenuItemStyle" : "DarkMenuItemStyle";

        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource(menuStyleKey),
            PlacementTarget = PillBorder,
            StaysOpen = false
        };
        var itemStyle = (Style)Application.Current.FindResource(itemStyleKey);

        var dockMenu = new MenuItem
        {
            Header = "停靠位置",
            Style = itemStyle
        };

        var dockPrimaryTaskbar = new MenuItem
        {
            Header = "主屏任务栏",
            IsCheckable = true,
            IsChecked = _settings.DockMode == DockMode.PrimaryTaskbar,
            Style = itemStyle
        };
        dockPrimaryTaskbar.Click += (_, _) => SetDockMode(DockMode.PrimaryTaskbar);

        var dockSecondaryTaskbar = new MenuItem
        {
            Header = "副屏任务栏",
            IsCheckable = true,
            IsChecked = _settings.DockMode == DockMode.SecondaryTaskbar,
            Style = itemStyle
        };
        dockSecondaryTaskbar.Click += (_, _) => SetDockMode(DockMode.SecondaryTaskbar);

        var dockPrimaryCorner = new MenuItem
        {
            Header = "主屏右下角",
            IsCheckable = true,
            IsChecked = _settings.DockMode == DockMode.PrimaryBottomRight,
            Style = itemStyle
        };
        dockPrimaryCorner.Click += (_, _) => SetDockMode(DockMode.PrimaryBottomRight);

        dockMenu.Items.Add(dockPrimaryTaskbar);
        dockMenu.Items.Add(dockSecondaryTaskbar);
        dockMenu.Items.Add(dockPrimaryCorner);

        var startup = new MenuItem
        {
            Header = "开机启动",
            IsCheckable = true,
            IsChecked = IsStartupEnabled(),
            Style = itemStyle
        };
        startup.Click += (_, _) => SetStartupEnabled(startup.IsChecked);

        var exit = new MenuItem
        {
            Header = "退出",
            Style = itemStyle
        };
        exit.Click += (_, _) => Close();

        menu.Items.Add(dockMenu);
        menu.Items.Add(startup);
        menu.Items.Add(exit);

        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeContextMenu, menu))
            {
                _activeContextMenu = null;
            }
            SyncToTaskbar();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, SyncToTaskbar);
        };

        // KB135788: Make the owner window foreground BEFORE opening the context menu so
        // clicking anywhere outside (desktop, taskbar, other apps) natively dismisses it.
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }

        _activeContextMenu = menu;
        menu.IsOpen = true;
    }

    private void SetDockMode(DockMode mode)
    {
        _settings.DockMode = mode;
        _settings.Save();
        SyncToTaskbar();
    }

    private async Task RefreshAsync(bool animateBars)
    {
        _refreshing = true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            _lastSnapshot = await _coordinator.ReadAsync(cts.Token);
            ReapplySnapshot(animateBars);
        }
        catch
        {
            _lastSnapshot = null;
            ReapplySnapshot(animateBars: false);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ReapplySnapshot(bool animateBars)
    {
        var kb = _lastSnapshot?.Keyboard;
        var ms = _lastSnapshot?.Mouse;

        ApplyBatteryRow(kb, KeyboardIcon, KeyboardBarFill, KeyboardText, KeyboardBolt, animateBars);
        ApplyBatteryRow(ms, MouseIcon, MouseBarFill, MouseText, MouseBolt, animateBars);

        var kbLow = kb is { IsCharging: false, Percent: <= LowBatteryThreshold };
        var msLow = ms is { IsCharging: false, Percent: <= LowBatteryThreshold };
        _isLowBattery = kbLow || msLow;

        LowAlertPill.Visibility = _isLowBattery ? Visibility.Visible : Visibility.Collapsed;
        UpdatePillChrome();
        if (_isLowBattery) StartPulse(); else StopPulse();

        PillBorder.ToolTip = BuildTooltip(kb, ms);
        SyncToTaskbar();
    }

    private static string BuildTooltip(DeviceBatteryReading? kb, DeviceBatteryReading? ms)
    {
        static string FormatLine(string role, DeviceBatteryReading? reading)
        {
            if (reading is null) return $"{role}：未检测到设备";
            var chargeTag = reading.IsCharging ? " · 充电中" : string.Empty;
            return $"{role}：{reading.DeviceName} ({reading.Transport}) {reading.Percent}%{chargeTag}";
        }

        return $"{FormatLine("键盘", kb)}\n{FormatLine("鼠标", ms)}\n左键刷新 · 右键菜单";
    }

    private void UpdatePillChrome()
    {
        if (_isLowBattery)
        {
            PillBorder.Background = BrushFromHex(_isLightTheme
                ? (_isHovered ? "#28E11D48" : "#1AE11D48")
                : (_isHovered ? "#29FB7185" : "#1CFB7185"));
            PillBorder.BorderBrush = BrushFromHex(_isLightTheme
                ? (_isHovered ? "#70E11D48" : "#4CE11D48")
                : (_isHovered ? "#78FB7185" : "#57FB7185"));
        }
        else if (_isHovered)
        {
            PillBorder.Background = BrushFromHex(_isLightTheme ? "#12000000" : "#12FFFFFF");
            PillBorder.BorderBrush = BrushFromHex(_isLightTheme ? "#18000000" : "#14FFFFFF");
        }
        else
        {
            // #01000000 stays visually transparent while preserving mouse hit-testing over the taskbar.
            PillBorder.Background = BrushFromHex("#01000000");
            PillBorder.BorderBrush = Brushes.Transparent;
        }
    }

    private void ApplyBatteryRow(
        DeviceBatteryReading? battery,
        System.Windows.Shapes.Path icon,
        Border barFill,
        TextBlock label,
        UIElement bolt,
        bool animate)
    {
        if (battery is null)
        {
            icon.Stroke = BrushFromHex(_isLightTheme ? "#94A3B8" : "#708090");
            label.Text = "—";
            label.Foreground = BrushFromHex(_isLightTheme ? "#64748B" : "#94A3B8");
            label.FontWeight = FontWeights.Medium;
            bolt.Visibility = Visibility.Collapsed;
            barFill.BeginAnimation(WidthProperty, null);
            barFill.Width = 0;
            return;
        }

        var pct = Math.Clamp(battery.Percent, 0, 100);
        var isLow = !battery.IsCharging && pct <= LowBatteryThreshold;

        icon.Stroke = BrushFromHex(isLow
            ? (_isLightTheme ? "#E11D48" : "#FDA4AF")
            : (_isLightTheme ? "#334155" : "#C7D2E2"));
        label.Text = $"{pct}%";
        label.Foreground = BrushFromHex(isLow
            ? (_isLightTheme ? "#BE123C" : "#FECDD3")
            : (_isLightTheme ? "#1E293B" : "#EBEDF2"));
        label.FontWeight = isLow ? FontWeights.SemiBold : FontWeights.Medium;
        bolt.Visibility = battery.IsCharging ? Visibility.Visible : Visibility.Collapsed;

        barFill.Background = BuildBarBrush(pct, battery.IsCharging);
        var targetWidth = BarMaxWidth * (pct / 100.0);

        if (animate)
        {
            var anim = new DoubleAnimation(0, targetWidth, TimeSpan.FromMilliseconds(380))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            barFill.BeginAnimation(WidthProperty, anim);
        }
        else
        {
            barFill.BeginAnimation(WidthProperty, null);
            barFill.Width = targetWidth;
        }
    }

    private static SolidColorBrush BrushFromHex(string hex)
        => new((Color)ColorConverter.ConvertFromString(hex));

    private static Brush BuildBarBrush(int percent, bool charging)
    {
        if (charging)
        {
            return new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#0EA5E9"),
                (Color)ColorConverter.ConvertFromString("#38BDF8"),
                new Point(0, 0.5),
                new Point(1, 0.5));
        }
        if (percent <= LowBatteryThreshold)
        {
            return new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#F43F5E"),
                (Color)ColorConverter.ConvertFromString("#FB7185"),
                new Point(0, 0.5),
                new Point(1, 0.5));
        }
        if (percent <= 45)
        {
            return new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#F59E0B"),
                (Color)ColorConverter.ConvertFromString("#FBBF24"),
                new Point(0, 0.5),
                new Point(1, 0.5));
        }
        return new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString("#10B981"),
            (Color)ColorConverter.ConvertFromString("#4ADE80"),
            new Point(0, 0.5),
            new Point(1, 0.5));
    }

    private void StartPulse()
    {
        if (_pulseActive) return;
        _pulseActive = true;

        var scaleAnim = new DoubleAnimation(1.0, 2.0, TimeSpan.FromMilliseconds(1500))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var opacityAnim = new DoubleAnimation(0.75, 0.0, TimeSpan.FromMilliseconds(1500))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        PulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        PulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        PulseRing.BeginAnimation(OpacityProperty, opacityAnim);
    }

    private void StopPulse()
    {
        if (!_pulseActive) return;
        _pulseActive = false;

        PulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PulseRing.BeginAnimation(OpacityProperty, null);
        PulseScale.ScaleX = 1;
        PulseScale.ScaleY = 1;
        PulseRing.Opacity = 0;
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupKey, writable: false);
        return key?.GetValue(StartupValueName) is string;
    }

    private static void SetStartupEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
        if (enabled)
        {
            var executable = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(executable)) key?.SetValue(StartupValueName, $"\"{executable}\"");
        }
        else
        {
            key?.DeleteValue(StartupValueName, throwOnMissingValue: false);
        }
    }

    #region Win32 Interop

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern IntPtr GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, dwNewLong);

    #endregion
}
