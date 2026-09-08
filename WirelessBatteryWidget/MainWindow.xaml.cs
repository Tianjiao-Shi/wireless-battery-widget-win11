using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace WirelessBatteryWidget;

public partial class MainWindow : Window
{
    private bool _refreshing;
    private bool _anchored;
    private readonly System.Windows.Threading.DispatcherTimer _autoRefreshTimer;
    private static readonly string SettingsDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WirelessBatteryWidget");
    private static readonly string SettingsPath = System.IO.Path.Combine(SettingsDirectory, "settings.json");
    private const string StartupKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
    private const string StartupValueName = "WirelessBatteryWidget";
    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        _autoRefreshTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(10)
        };
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => { _autoRefreshTimer.Stop(); SaveSettings(); };
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            if (!_refreshing) await RefreshAsync(showHint: false);
        };
        _autoRefreshTimer.Start();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_anchored) return;
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
            SaveSettings();
        }
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var menu = new System.Windows.Controls.ContextMenu();
        var anchor = new System.Windows.Controls.MenuItem
        {
            Header = "锚定",
            IsCheckable = true,
            IsChecked = _anchored
        };
        anchor.Click += (_, _) => { _anchored = anchor.IsChecked; SaveSettings(); };
        var startup = new System.Windows.Controls.MenuItem
        {
            Header = "开机启动",
            IsCheckable = true,
            IsChecked = IsStartupEnabled()
        };
        startup.Click += (_, _) => { SetStartupEnabled(startup.IsChecked); SaveSettings(); };
        var exit = new System.Windows.Controls.MenuItem { Header = "退出" };
        exit.Click += (_, _) => Close();
        menu.Items.Add(anchor);
        menu.Items.Add(startup);
        menu.Items.Add(exit);
        menu.IsOpen = true;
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

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var settings = JsonSerializer.Deserialize<WidgetSettings>(File.ReadAllText(SettingsPath));
            if (settings is null) return;
            _anchored = settings.Anchored;
            if (double.IsFinite(settings.Left) && double.IsFinite(settings.Top))
            {
                Left = settings.Left;
                Top = settings.Top;
            }
        }
        catch
        {
            // A damaged preference file should never prevent the widget from opening.
        }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var settings = new WidgetSettings
            {
                Left = Left,
                Top = Top,
                Anchored = _anchored,
                StartWithWindows = IsStartupEnabled()
            };
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Preferences are optional; a write failure must not affect the widget.
        }
    }

    private async void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_refreshing) await RefreshAsync(showHint: true);
    }

    private async Task RefreshAsync(bool showHint = true)
    {
        _refreshing = true;
        try
        {
            var script = FindReaderScript();
            if (script is null) throw new FileNotFoundException("未找到设备读取器");
            var start = new ProcessStartInfo
            {
                FileName = "uv",
                Arguments = $"run --python 3.12 --with bleak --with hidapi --with winrt-Windows.Devices.Bluetooth --with winrt-Windows.Devices.Bluetooth.GenericAttributeProfile --with winrt-Windows.Storage.Streams --with winrt-Windows.Foundation --with winrt-Windows.Foundation.Collections python \"{script}\"",
                WorkingDirectory = Directory.GetParent(script)!.Parent!.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动读取器");
            var json = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            var result = JsonSerializer.Deserialize<ReaderResult>(json);
            Task? keyboardAnimation = null;
            Task? mouseAnimation = null;
            if (result?.keyboard is not null)
            {
                keyboardAnimation = AnimateBatteryRingAsync(KeyboardArc, KeyboardPercent, result.keyboard.battery_percent);
            }
            else
            {
                KeyboardPercent.Text = "—";
                KeyboardArc.Data = null;
            }
            if (result?.mouse is not null)
            {
                mouseAnimation = AnimateBatteryRingAsync(MouseArc, MousePercent, result.mouse.battery_percent);
            }
            else { MousePercent.Text = "—"; MouseArc.Data = null; }
            var animations = new[] { keyboardAnimation, mouseAnimation }.Where(animation => animation is not null).Cast<Task>();
            await Task.WhenAll(animations);
            if (showHint) await ShowRefreshHintAsync();
        }
        catch { KeyboardPercent.Text = "—"; MousePercent.Text = "—"; }
        finally { _refreshing = false; }
    }

    private static Task AnimateBatteryRingAsync(System.Windows.Shapes.Path path, System.Windows.Controls.TextBlock label, int target)
    {
        path.Data = null;
        label.Text = "0%";
        const double durationMilliseconds = 800;
        var stopwatch = Stopwatch.StartNew();
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler? rendering = null;
        rendering = (_, _) =>
        {
            var t = Math.Clamp(stopwatch.Elapsed.TotalMilliseconds / durationMilliseconds, 0, 1);
            var eased = 1 + 2.2 * Math.Pow(t - 1, 3) + 1.2 * Math.Pow(t - 1, 2);
            SetBatteryRing(path, label, (int)Math.Round(target * Math.Clamp(eased, 0, 1.06)));
            if (t >= 1)
            {
                SetBatteryRing(path, label, target);
                CompositionTarget.Rendering -= rendering;
                completion.TrySetResult(null);
            }
        };
        CompositionTarget.Rendering += rendering;
        return completion.Task;
    }

    private async Task ShowRefreshHintAsync()
    {
        RefreshHint.BeginAnimation(OpacityProperty, null);
        RefreshHint.Opacity = 1;
        await Task.Delay(350);
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(650))
        {
            FillBehavior = FillBehavior.HoldEnd
        };
        RefreshHint.BeginAnimation(OpacityProperty, fade);
        await Task.Delay(700);
        RefreshHint.BeginAnimation(OpacityProperty, null);
        RefreshHint.Opacity = 0;
    }

    private static string? FindReaderScript()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = System.IO.Path.Combine(directory.FullName, "tools", "read_current_battery.py");
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent!;
        }
        return null;
    }

    private static void SetBatteryRing(System.Windows.Shapes.Path path, System.Windows.Controls.TextBlock label, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        label.Text = $"{percent}%";
        path.Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(percent <= 20 ? "#FF5C68" : "#57D68D"));
        // Match the 70px track ellipse with a 7px stroke: its centerline
        // radius is (70 - 7) / 2 = 31.5px.
        const double center = 35;
        const double radius = 31.5;
        var startAngle = -90.0;
        var endAngle = startAngle + (360.0 * percent / 100.0);
        var start = PointOnCircle(center, radius, startAngle);
        var end = PointOnCircle(center, radius, endAngle);
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        if (percent >= 100)
        {
            figure.Segments.Add(new ArcSegment(PointOnCircle(center, radius, 90), new Size(radius, radius), 180, false, SweepDirection.Clockwise, true));
            figure.Segments.Add(new ArcSegment(start, new Size(radius, radius), 180, false, SweepDirection.Clockwise, true));
        }
        else if (percent > 0)
        {
            figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, percent > 50, SweepDirection.Clockwise, true));
        }
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        path.Data = geometry;
    }

    private static Point PointOnCircle(double center, double radius, double angle)
    {
        var radians = angle * Math.PI / 180.0;
        return new Point(center + radius * Math.Cos(radians), center + radius * Math.Sin(radians));
    }

    private sealed class ReaderResult { public Battery? keyboard { get; set; } public Battery? mouse { get; set; } }
    private sealed class Battery { public int battery_percent { get; set; } public bool charging { get; set; } }
    private sealed class WidgetSettings
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public bool Anchored { get; set; }
        public bool StartWithWindows { get; set; }
    }
}
