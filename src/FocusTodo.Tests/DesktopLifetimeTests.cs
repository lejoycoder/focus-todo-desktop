using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using FocusTodo.Desktop;

namespace FocusTodo.Tests;

public class DesktopLifetimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowCloseOrTrayExitFlushesSettingsAndExits(bool tray)
    {
        var temp = Directory.CreateTempSubdirectory("focus-lifetime-");
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(DesktopLifetimeTests).Assembly.Location, temp.FullName, tray.ToString() },
                Environment = { ["ORCA_FOCUS_TODO_DIR"] = temp.FullName },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            })!;
            var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    await process.WaitForExitAsync();
                }
            }
            Assert.True(process.ExitCode == 0, await errors);
            Assert.True(File.Exists(new StorePaths(temp.FullName).SettingsFile));
        }
        finally { temp.Delete(true); }
    }

    // A separate process owns the real dispatcher loop so a deadlocked Exit cannot hang xUnit.
    [STAThread]
    private static int Main(string[] args)
    {
        var options = new LaunchOptions(new StorePaths(args[0]), "wide", null, bool.Parse(args[1]), false, null);
        var vm = new MainViewModel(options.Paths, TimeProvider.System);
        vm.LoadAsync().GetAwaiter().GetResult();
        NativeMenu? menu = null;
        return AppBuilder.Configure(() => new App { Options = options, Model = vm }).UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .AfterSetup(_ => TrayIcon.MenuProperty.Changed.AddClassHandler<TrayIcon>((icon, _) => menu = icon.Menu))
            .AfterSetup(builder => Dispatcher.UIThread.Post(() =>
            {
                var lifetime = (IClassicDesktopStyleApplicationLifetime)builder.Instance!.ApplicationLifetime!;
                var window = lifetime.Windows.Single(w => w.IsVisible);
                window.Close();
                if (!options.Tray) return;

                Assert.False(window.IsVisible);
                var exit = menu!.Items.OfType<NativeMenuItem>().Single(item => item.Header == "退出");
                ((INativeMenuItemExporterEventsImplBridge)exit).RaiseClicked();
            }, DispatcherPriority.Background))
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }
}
