using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using WirelessBatteryWidget.Services;

namespace WirelessBatteryWidget;

public partial class App : Application
{
    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--scan-hid", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            try
            {
                var diags = new List<string>();
                var list = Win32Hid.EnumerateVendorInterfaces(diags)
                    .Select(i => new
                    {
                        vendorId = $"0x{i.VendorId:X4}",
                        productId = $"0x{i.ProductId:X4}",
                        usagePage = $"0x{i.UsagePage:X4}",
                        usage = $"0x{i.Usage:X4}",
                        inputLen = i.InputReportByteLength,
                        outputLen = i.OutputReportByteLength,
                        productName = i.ProductName
                    })
                    .ToList();

                var json = JsonSerializer.Serialize(new { vendorHidInterfaces = list, diagnostics = diags }, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
                Console.WriteLine(json);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Scan error: {ex.Message}");
                Shutdown(1);
            }
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            try
            {
                var coordinator = new BatteryCoordinator();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var snapshot = await coordinator.ReadAsync(cts.Token);

                var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
                Console.WriteLine(json);
                Shutdown(snapshot.Keyboard is not null || snapshot.Mouse is not null ? 0 : 1);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Probe error: {ex.Message}");
                Shutdown(1);
            }
            return;
        }

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }
}
