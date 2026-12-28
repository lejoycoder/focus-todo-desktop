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
    public bool NativeDesktop { get; init; }
    public Action<Action>? RegisterWakeHandler { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            Dispatcher.UIThread.Post(() => StartDesktop(lifetime, Options!, Model!));
        base.OnFrameworkInitializationCompleted();
    }

    private void StartDesktop(IClassicDesktopStyleApplicationLifetime lifetime, LaunchOptions options, MainViewModel vm)
    {
        static void Dispatch(Action action) => Dispatcher.UIThread.Post(action);
        var drawer = new DrawerStateMachine(TimeProvider.System, Dispatch);
        var shell = new DrawerShell(vm, drawer);
        RegisterWakeHandler?.Invoke(() => Dispatch(shell.RestoreAndActivate));
        bool exiting = false;
        void Schedule(Func<Task> operation) => Dispatch(() => _ = shell.View.Run(operation));
        var watch = vm.Watch(Schedule, shell.View.Report);
        ITimer? poll = null, maintenance = null;
        async void Exit()
        {
            if (exiting) return;
            exiting = true;
            poll?.Dispose();
            maintenance?.Dispose();
            try
            {
                await Task.WhenAll(vm.Shutdown.CancelAsync(), watch.DisposeAsync().AsTask(),
                    shell.View.DrainAsync(), shell.FlushAsync()).WaitAsync(TimeSpan.FromSeconds(4));
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
            finally { lifetime.Shutdown(); }
        }
        var integration = new DesktopIntegration(options, vm, shell, drawer, Exit);
        nint handle = 0;
        if (NativeDesktop && OperatingSystem.IsWindows())
        {
            shell.View.Startup = new WindowsStartup();
            shell.View.SoundPlayer = new SliceSoundController(new WindowsWaveOutSoundBackend());
            shell.View.OwnsSoundPlayer = true;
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
        if (NativeDesktop) maintenance = vm.StartMaintenance(Schedule);
        if (vm.Bridge != null)
        {
            void Sync() => Schedule(vm.SyncAsync);
            shell.Main.Activated += (_, _) => Sync();
            drawer.Changed += () => { if (drawer.State != DrawerState.Collapsed) Sync(); };
            poll = TimeProvider.System.CreateTimer(_ => Sync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(20));
        }
        shell.Main.Closing += (_, e) =>
        {
            if (e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (exiting) return;
            if (integration.HasTray && vm.Settings.CloseToTray) drawer.HideToTray();
            else Dispatch(Exit);
        };
        lifetime.Exit += (_, _) =>
        {
            if (handle != 0) WindowsIntegration.Notify(handle, null);
            integration.Dispose();
            shell.Dispose();
            vm.Shutdown.Dispose();
            drawer.Dispose();
        };
        shell.Start(options.Mode);
    }
}
