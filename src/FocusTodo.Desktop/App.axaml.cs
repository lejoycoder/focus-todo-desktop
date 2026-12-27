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

    private static void StartDesktop(IClassicDesktopStyleApplicationLifetime lifetime, LaunchOptions options, MainViewModel vm)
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
        shell.Main.Closing += (_, e) =>
        {
            if (exiting || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (integration.HasTray) drawer.ToggleVisibility();
            else Dispatch(Exit);
        };
        lifetime.Exit += (_, _) =>
        {
            integration.Dispose();
            drawer.Dispose();
            Task.Run(async () => await watch.DisposeAsync()).GetAwaiter().GetResult();
        };
        shell.Start(options.Mode);
    }
}
