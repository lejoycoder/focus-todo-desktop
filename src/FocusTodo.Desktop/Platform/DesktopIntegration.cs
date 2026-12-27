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

    public DesktopIntegration(LaunchOptions options, DrawerShell shell, DrawerStateMachine drawer, Action exit)
    {
        if (options.Hotkey && OperatingSystem.IsWindows())
            hotkeys = new(shell.Main, drawer.ToggleVisibility, shell.QuickAdd);
        if (hotkeys != null) shell.View.HotkeyStatus = hotkeys.Status;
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
            Add("显示 / 隐藏", drawer.ToggleVisibility);
            Add("快速新建", shell.QuickAdd);
            Add("抽屉 / 宽窗", drawer.ToggleWide);
            Add("深色 / 浅色", async () =>
            {
                try { await shell.View.ToggleThemeAsync(); }
                catch (Exception e) { shell.View.Report(e); }
            });
            Add("退出", exit);
            using var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
            using (var canvas = bitmap.CreateDrawingContext())
            {
                canvas.DrawRectangle(Brush.Parse("#7456E8"), null, new Rect(0, 0, 32, 32), 9, 9);
                var pen = new Pen(Brushes.White, 3.5, lineCap: PenLineCap.Round);
                canvas.DrawLine(pen, new(8, 16), new(14, 22));
                canvas.DrawLine(pen, new(14, 22), new(24, 10));
            }
            tray = new TrayIcon { Menu = menu, Icon = new WindowIcon(bitmap), ToolTipText = "Focus Todo", IsVisible = true };
            tray.Clicked += (_, _) => drawer.ToggleVisibility();
        }
        catch (PlatformNotSupportedException) { tray = null; }
    }

    public bool HasTray => tray != null;

    public void Dispose()
    {
        hotkeys?.Dispose();
        tray?.Dispose();
    }
}
