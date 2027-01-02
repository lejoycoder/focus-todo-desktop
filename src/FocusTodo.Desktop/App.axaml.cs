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
    public SingleInstanceGuard? Instance { get; init; }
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
        OrcaSyncScheduler? syncScheduler = null;
        ITimer? maintenance = null;
        async void Exit()
        {
            if (exiting) return;
            exiting = true;
            syncScheduler?.Dispose();
            maintenance?.Dispose();
            try
            {
                await Task.WhenAll(vm.Shutdown.CancelAsync(), watch.DisposeAsync().AsTask(),
                    shell.View.DrainAsync(), shell.FlushAsync()).WaitAsync(TimeSpan.FromSeconds(4));
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
            finally { lifetime.Shutdown(); }
        }
        if (NativeDesktop && options.AllowsBackgroundUpdates)
        {
            shell.View.Updates = new UpdateService(vm, Exit);
            _ = shell.View.Updates.PollAsync(shell);
        }
        var integration = new DesktopIntegration(options, vm, shell, drawer, Exit);
        nint handle = 0;
        if (NativeDesktop && OperatingSystem.IsWindows())
        {
            if (Environment.ProcessPath is { } path &&
                Path.GetFileName(path).Equals("FocusTodo.Desktop.exe", StringComparison.OrdinalIgnoreCase))
            {
                try { shell.View.Startup = WindowsStartup.Create(path).InitializeFor(options); }
                catch (Exception e) { shell.View.Report(e); }
            }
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
        System.ComponentModel.PropertyChangedEventHandler? onVmSettingsChanged = null;
        if (vm.Bridge != null)
        {
            syncScheduler = new OrcaSyncScheduler(
                TimeProvider.System,
                () => shell.IsEffectivelyVisible,
                () => vm.Settings.DueReminders,
                () =>
                {
                    var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Dispatch(async () =>
                    {
                        try { await shell.View.Run(vm.SyncAsync); }
                        finally { done.TrySetResult(); }
                    });
                    return done.Task;
                });
            shell.Main.Activated += (_, _) => syncScheduler.NotifyActivated();
            shell.VisibilityChanged += _ => syncScheduler.NotifyStateChanged();
            onVmSettingsChanged = (_, e) =>
            {
                if (e.PropertyName == nameof(vm.Settings)) syncScheduler.NotifyStateChanged();
            };
            vm.PropertyChanged += onVmSettingsChanged;
        }
        shell.Main.Closing += (_, e) =>
        {
            // Only a user's close request may be redirected to the tray.
            if (exiting || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (integration.HasTray && vm.Settings.CloseToTray) drawer.HideToTray();
            else Dispatch(Exit);
        };
        lifetime.Exit += (_, _) =>
        {
            if (onVmSettingsChanged != null) vm.PropertyChanged -= onVmSettingsChanged;
            syncScheduler?.Dispose();
            if (handle != 0) WindowsIntegration.Notify(handle, null);
            shell.View.Updates?.Dispose();
            integration.Dispose();
            shell.Dispose();
            vm.Shutdown.Dispose();
            drawer.Dispose();
        };
        Instance?.RegisterShutdown(() => Dispatch(Exit));
        shell.Start(options.Mode);
        syncScheduler?.Start();
    }
}
