using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FocusTodo.Desktop.Views;

namespace FocusTodo.Desktop;

public static class Capture
{
    public static RenderTargetBitmap Snapshot(MainView view)
    {
        Dispatcher.UIThread.RunJobs();
        TopLevel.GetTopLevel(view)!.UpdateLayout();
        var bitmap = new RenderTargetBitmap(PixelSize.FromSize(view.Bounds.Size, 1.5), new Vector(144, 144));
        bitmap.Render(view);
        return bitmap;
    }

    // Only invoked after the headless backend is initialized. Never starts the desktop lifetime.
    public static void Render(MainViewModel vm, string directory)
    {
        Directory.CreateDirectory(directory);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.Show();
        vm.Settings = vm.Settings with { Theme = "dark" };
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 420, Height = 1020, SystemDecorations = SystemDecorations.None };
        window.Show();
        void Save(string name)
        {
            using var bitmap = Snapshot(view);
            bitmap.Save(Path.Combine(directory, name));
        }
        try
        {
            Save("01-drawer-dark.png");
            drawer.ToggleWide();
            window.Width = vm.Settings.WideWidth;
            window.Height = 920;
            Save("02-wide-dark.png");
            drawer.ToggleWide();
            window.Width = 420;
            window.Height = 1020;
            vm.Settings = vm.Settings with { Theme = "light" };
            Save("03-drawer-light.png");
            vm.Settings = vm.Settings with { Theme = "dark" };
            var longest = vm.Open.MaxBy(t => t.Text.Length);
            if (longest != null) vm.ToggleExpanded(longest);
            else view.QuickAdd();
            vm.ShowCompleted = true;
            window.Height = 1280;
            Save("04-expanded-edit.png");
        }
        finally { window.Close(); }
    }
}
