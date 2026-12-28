using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Desktop;
using FocusTodo.Orca;

namespace FocusTodo.Tests;

public class DesktopLifetimeTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task WindowCloseOrTrayExitFlushesSettingsAndCleansPendingSend(bool tray, bool sending, bool closeToTray)
    {
        var temp = Directory.CreateTempSubdirectory("focus-lifetime-");
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(DesktopLifetimeTests).Assembly.Location, temp.FullName, tray.ToString(), sending.ToString(), closeToTray.ToString() },
                Environment = { ["ORCA_FOCUS_TODO_DIR"] = temp.FullName, ["TEMP"] = temp.FullName,
                    ["TMP"] = temp.FullName, ["TMPDIR"] = temp.FullName },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            })!;
            var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync();
                }
            }
            Assert.True(process.ExitCode == 0, await errors);
            Assert.True(File.Exists(new StorePaths(temp.FullName).SettingsFile));
            if (sending)
            {
                var file = await File.ReadAllTextAsync(Path.Combine(temp.FullName, "body-path"));
                Assert.False(File.Exists(file), $"Plaintext body left behind: {file}");
                var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(temp.FullName, "started")));
                try
                {
                    using var cli = Process.GetProcessById(pid);
                    Assert.True(cli.HasExited, "CLI still running after shutdown");
                }
                catch (ArgumentException) { /* PID no longer present. */ }
                Assert.False(File.Exists(Path.Combine(temp.FullName, "sent")));
            }
        }
        finally { temp.Delete(true); }
    }

    sealed class SlowSend(string directory) : IProcessRunner
    {
        public async Task<string> RunAsync(ProcessStartInfo info, CancellationToken token)
        {
            var args = info.ArgumentList;
            if (args[1] == "list") return """{"ok":true,"result":{"bots":[{"name":"Sam","id":"s"}]}}""";
            if (args[1] != "send") return """{"ok":true,"result":{"items":[]}}""";
            info.FileName = "dotnet";
            args.Insert(0, directory);
            args.Insert(0, "--slow-cli");
            args.Insert(0, typeof(DesktopLifetimeTests).Assembly.Location);
            return await new ProcessRunner().RunAsync(info, token);
        }
    }

    // A separate process owns the real dispatcher loop so a deadlocked Exit cannot hang xUnit.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args[0] == "--slow-cli")
        {
            var file = args[Array.IndexOf(args, "--body-file") + 1];
            using var body = File.OpenText(file);
            Assert.Equal("private body", body.ReadToEnd());
            File.WriteAllText(Path.Combine(args[1], "body-path"), file);
            var pid = Path.Combine(args[1], "pid");
            File.WriteAllText(pid, Environment.ProcessId.ToString());
            File.Move(pid, Path.Combine(args[1], "started"));
            Thread.Sleep(TimeSpan.FromSeconds(5));
            File.WriteAllText(Path.Combine(args[1], "sent"), "");
            Console.WriteLine("""{"ok":true,"result":{"messageId":"sent"}}""");
            return 0;
        }
        var options = new LaunchOptions(new StorePaths(args[0]), "desktop", null, bool.Parse(args[1]), false, null);
        var closeToTray = args.Length > 3 ? bool.Parse(args[3]) : true;
        var vm = new MainViewModel(options.Paths, TimeProvider.System);
        vm.LoadAsync().GetAwaiter().GetResult();
        if (!closeToTray) vm.SaveSettingsAsync(vm.Settings with { CloseToTray = false }).GetAwaiter().GetResult();
        var runner = bool.Parse(args[2]) ? new SlowSend(args[0]) : null;
        if (runner != null)
        {
            vm.Connect(new(runner), () => Task.CompletedTask);
            vm.AddAsync(new Todo("t", "review\nprivate body") { BotChat = new("Sam", 1) { ChatId = "chat:1" } })
                .GetAwaiter().GetResult();
        }
        NativeMenu? menu = null;
        return AppBuilder.Configure(() => new App { Options = options, Model = vm }).UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .AfterSetup(_ => TrayIcon.MenuProperty.Changed.AddClassHandler<TrayIcon>((icon, _) => menu = icon.Menu))
            .AfterSetup(builder => Dispatcher.UIThread.Post(async () =>
            {
                var lifetime = (IClassicDesktopStyleApplicationLifetime)builder.Instance!.ApplicationLifetime!;
                var window = lifetime.Windows.Single(w => w.IsVisible);
                if (runner != null)
                {
                    window.UpdateLayout();
                    var buttons = window.GetVisualDescendants().OfType<Button>();
                    buttons.Single(b => b.Name == "Send").RaiseEvent(new(Button.ClickEvent));
                    window.UpdateLayout();
                    var bots = window.GetVisualDescendants().OfType<ComboBox>().Single();
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    bots.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == Control.IsEnabledProperty && bots.IsEnabled) ready.TrySetResult();
                    };
                    if (!bots.IsEnabled) await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    buttons.Single(b => Equals(b.Content, "确认发送")).RaiseEvent(new(Button.ClickEvent));
                    while (!File.Exists(Path.Combine(args[0], "started"))) await Task.Delay(20);
                }
                window.Close();
                if (!options.Tray || !closeToTray) return;

                Assert.False(window.IsVisible);
                var exit = menu!.Items.OfType<NativeMenuItem>().Single(item => item.Header == "退出");
                ((INativeMenuItemExporterEventsImplBridge)exit).RaiseClicked();
            }, DispatcherPriority.Background))
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }
}
