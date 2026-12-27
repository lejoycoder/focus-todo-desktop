using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;

namespace FocusTodo.Desktop;

public static class Program
{
    public static AppBuilder Headless() => AppBuilder.Configure<App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var options = LaunchOptions.Parse(args);
            var vm = new MainViewModel(options.Paths, TimeProvider.System);
            vm.LoadAsync().GetAwaiter().GetResult();
            if (options.CaptureDir is { } output)
            {
                Headless().SetupWithoutStarting();
                Capture.Render(vm, output);
                return 0;
            }
            if (options.Theme != null) vm.Settings = vm.Settings with { Theme = options.Theme };
            return AppBuilder.Configure(() => new App { Options = options, Model = vm }).UsePlatformDetect()
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}
