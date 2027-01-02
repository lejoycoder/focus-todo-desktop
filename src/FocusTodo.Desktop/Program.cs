using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Desktop;

public static class Program
{
    public const long DesktopSkiaMaxGpuResourceBytes = 16 * 1024 * 1024;

    public static SkiaOptions CreateDesktopSkiaOptions() => new()
    {
        MaxGpuResourceSizeBytes = DesktopSkiaMaxGpuResourceBytes
    };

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
                if (options.CaptureEnterKeyframes) Capture.RenderEnterKeyframes(vm, output);
                else if (options.CaptureDrawerKeyframes) Capture.RenderDrawerKeyframes(vm, output);
                else if (options.CaptureSliceKeyframes) Capture.RenderSliceKeyframes(vm, output);
                else if (options.CaptureShowcase) Capture.RenderShowcase(vm, output);
                else Capture.Render(vm, output, dialogs: true);
                return 0;
            }

            var wake = new WakeSignalBuffer();
            using var instance = SingleInstanceGuard.TryAcquire(options.Paths.Directory, wake.Signal);
            if (OperatingSystem.IsWindows() && instance == null) return 0;

            if (OperatingSystem.IsWindows())
                WindowsIntegration.SetCurrentProcessExplicitAppUserModelID("lejoycoder.FocusTodo.Desktop");

            if (options.Theme != null) vm.Settings = vm.Settings with { Theme = options.Theme };
            if (!options.DisableOrca) vm.Connect(new(new Orca.ProcessRunner()), WindowsIntegration.FocusOrcaAsync);
            return AppBuilder.Configure(() => new App
            {
                Options = options,
                Model = vm,
                NativeDesktop = true,
                Instance = instance,
                RegisterWakeHandler = wake.Bind
            }).UsePlatformDetect()
              .With(CreateDesktopSkiaOptions())
              .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}
