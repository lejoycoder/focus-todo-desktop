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
        Dispatcher.UIThread.RunJobs();
        TopLevel.GetTopLevel(view)!.UpdateLayout();
        var bitmap = new RenderTargetBitmap(PixelSize.FromSize(view.Bounds.Size, 1.5), new Vector(144, 144));
        bitmap.Render(view);
        return bitmap;
    }

    // Only invoked after the headless backend is initialized. Never starts the desktop lifetime.
    public static void Render(MainViewModel vm, string directory, bool dialogs = false)
    {
        Directory.CreateDirectory(directory);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        vm.Settings = vm.Settings with { Theme = "dark", SidebarCollapsed = false };
        var view = new MainView(vm, drawer);
        var window = new Window
        {
            Content = view,
            Width = 1140,
            Height = 740,
            SystemDecorations = SystemDecorations.None
        };
        window.Show();

        void Save(string name)
        {
            using var bitmap = Snapshot(view);
            bitmap.Save(Path.Combine(directory, name));
        }

        try
        {
            // 1. Standard desktop window (Dark)
            Save("01-desktop-dark.png");

            // 2. Standard desktop window (Light)
            vm.Settings = vm.Settings with { Theme = "light" };
            Save("02-desktop-light.png");

            // 3. Right drawer mode (Dark)
            vm.Settings = vm.Settings with { Theme = "dark" };
            drawer.ShowDrawer();
            window.Width = 420;
            window.Height = 780;
            Save("03-drawer-dark.png");

            // 4. Right drawer mode (Light)
            vm.Settings = vm.Settings with { Theme = "light" };
            Save("04-drawer-light.png");

            // 5. Desktop window with expanded long card + expanded completed section
            vm.Settings = vm.Settings with { Theme = "dark" };
            drawer.ShowDesktop();
            window.Width = 1140;
            window.Height = 860;
            var longest = vm.Open.MaxBy(t => t.Text.Length);
            if (longest != null && !vm.IsExpanded(longest)) vm.ToggleExpanded(longest);
            vm.ShowCompleted = true;
            Save("05-expanded-and-completed.png");

            if (dialogs)
            {
                if (longest != null && vm.IsExpanded(longest)) vm.ToggleExpanded(longest);
                vm.ShowCompleted = false;
                window.Width = 1140;
                window.Height = 740;

                // 6. Send to Orca dialog (Dark)
                var todo = vm.Open.FirstOrDefault(t => t.BotChat != null && t.BotItem?.Status == "needs_you")
                    ?? vm.Open.FirstOrDefault(t => t.BotChat != null)
                    ?? new Core.Todo("preview", "敲定 Focus Todo 桌面版交互方案")
                    {
                        BotChat = new("桌面端 Bot", 1) { ChatId = "review", Title = "桌面版交互设计" },
                        BotItem = new("桌面端 Bot", 408) { Status = "needs_you", Title = "确认桌面版交互方案", Summary = "默认打开标准窗口，保留右侧抽屉？" }
                    };
                view.Send(todo);
                Save("06-send-dialog-dark.png");

                // 7. Settings dialog (Dark)
                view.ShowSettings();
                Save("07-settings-dialog-dark.png");

                // 8. Bind Orca Item picker dialog (Dark)
                var items = vm.Store.Todos.Select(t => t.BotItem).OfType<Core.BotItemLink>()
                    .Select(Orca.PickerEntry.ForItem).ToList();
                if (items.Count < 3)
                {
                    items.Add(Orca.PickerEntry.ForItem(new("协作 Bot", 415)
                    {
                        Status = "planned", Title = "梳理本周迭代中的阻塞项", Summary = "等待周会纪要"
                    }));
                }
                view.ShowPicker(todo, false, items.ToArray());
                Save("08-bind-picker-dark.png");
            }
        }
        finally { window.Close(); }
    }
}
