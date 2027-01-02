using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace FocusTodo.Desktop.Platform;

internal sealed class DesktopIntegration : IDisposable
{
    private readonly GlobalHotkeys? hotkeys;
    private readonly TrayIcon? tray;
    private readonly MainViewModel vm;

    public DesktopIntegration(LaunchOptions options, MainViewModel vm, DrawerShell shell, DrawerStateMachine drawer, Action exit)
    {
        this.vm = vm;
        if (options.Hotkey && OperatingSystem.IsWindows())
        {
            hotkeys = new(shell.Main, shell.ToggleFromHotkey, shell.QuickAdd, vm.Settings.GlobalHotkeysEnabled);
            shell.View.Hotkeys = hotkeys;
            vm.PropertyChanged += OnModelChanged;
        }
        if (!options.Tray) return;
        try
        {
            var menu = new NativeMenu();
            void Add(string title, Action action)
            {
                var entry = new NativeMenuItem(title);
                entry.Click += (_, _) => Dispatcher.UIThread.Post(action);
                menu.Items.Add(entry);
            }
            Add("打开主窗口", shell.ShowDesktopAndActivate);
            Add("切换右侧抽屉", shell.ToggleDesktopAndDrawer);
            Add("快速新建", shell.QuickAdd);
            menu.Items.Add(new NativeMenuItemSeparator());
            Add("深色 / 浅色", async () =>
            {
                try { await shell.View.ToggleThemeAsync(); }
                catch (Exception e) { shell.View.Report(e); }
            });
            Add("检查更新", () =>
            {
                shell.ShowDesktopAndActivate();
                _ = shell.View.Run(shell.View.CheckFromTrayAsync);
            });
            Add("退出", exit);
            tray = new TrayIcon { Menu = menu, Icon = CreateAppIcon(), ToolTipText = "Focus Todo", IsVisible = true };
            tray.Clicked += (_, _) => Dispatcher.UIThread.Post(shell.HandleTrayClick);
        }
        catch (PlatformNotSupportedException) { tray = null; }
    }

    internal static WindowIcon CreateAppIcon()
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
        using (var canvas = bitmap.CreateDrawingContext())
        {
            var bg = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = [new(Color.Parse("#4E8CFF"), 0), new(Color.Parse("#2563EB"), 1)]
            };
            canvas.DrawRectangle(bg, null, new Rect(0, 0, 32, 32), 9, 9);
            var pen = new Pen(Brushes.White, 3.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            canvas.DrawLine(pen, new(7, 16), new(12.5, 21.5));
            canvas.DrawLine(pen, new(12.5, 21.5), new(23, 10));
        }
        return new WindowIcon(bitmap);
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(vm.Settings))
            hotkeys?.SetEnabled(vm.Settings.GlobalHotkeysEnabled);
    }

    public bool HasTray => tray != null;

    public void Dispose()
    {
        vm.PropertyChanged -= OnModelChanged;
        hotkeys?.Dispose();
        tray?.Dispose();
    }
}
