using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Desktop;

public partial class App : Application
{
    public LaunchOptions? Options { get; init; }
    public MainViewModel? Model { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            Dispatcher.UIThread.Post(() => StartDesktop(lifetime, Options!, Model!));
        base.OnFrameworkInitializationCompleted();
    }

    public bool NativeDesktop { get; init; }

    private void StartDesktop(IClassicDesktopStyleApplicationLifetime lifetime, LaunchOptions options, MainViewModel vm)
    {
        static void Dispatch(Action action) => Dispatcher.UIThread.Post(action);
        var drawer = new DrawerStateMachine(TimeProvider.System, Dispatch);
        var shell = new DrawerShell(vm, drawer);
        bool exiting = false;
        async void Exit()
        {
            if (exiting) return;
            exiting = true;
            await shell.FlushAsync();
            lifetime.Shutdown();
        }
        var integration = new DesktopIntegration(options, shell, drawer, Exit);
        var watch = vm.Watch(Dispatch, shell.View.Report);
        void Schedule(Func<Task> operation) => Dispatch(async () =>
        {
            if (exiting) return;
            try { await operation(); }
            catch (Exception e) { shell.View.Report(e); }
        });
        nint handle = 0;
        if (NativeDesktop && OperatingSystem.IsWindows())
        {
            shell.View.Startup = new WindowsStartup();
            if (integration.HasTray && options.Tray)
            {
                handle = shell.Main.TryGetPlatformHandle()?.Handle ?? 0;
                vm.Reminder += message =>
                {
                    shell.View.Notify(message);
                    if (handle != 0) WindowsIntegration.Notify(handle, message);
                };
            }
        }
        var maintenance = NativeDesktop ? vm.StartMaintenance(Schedule) : null;
        ITimer? poll = null;
        if (vm.Bridge != null)
        {
            void Sync() => Schedule(vm.SyncAsync);
            shell.Main.Activated += (_, _) => Sync();
            drawer.Changed += () => { if (drawer.State != DrawerState.Collapsed) Sync(); };
            poll = TimeProvider.System.CreateTimer(_ => Sync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(20));
        }
        shell.Main.Closing += (_, e) =>
        {
            if (exiting || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (integration.HasTray) drawer.ToggleVisibility();
            else Dispatch(Exit);
        };
        lifetime.Exit += (_, _) =>
        {
            poll?.Dispose();
            maintenance?.Dispose();
            if (handle != 0) WindowsIntegration.Notify(handle, null);
            integration.Dispose();
            watch.DisposeAsync().AsTask().GetAwaiter().GetResult();
            drawer.Dispose();
        };
        shell.Start(options.Mode);
    }
}
