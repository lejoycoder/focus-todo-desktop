using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Core;
using FocusTodo.Desktop.Views;

namespace FocusTodo.Desktop;

public static class Capture
{
    public static RenderTargetBitmap Snapshot(MainView view)
    {
        Dispatcher.UIThread.RunJobs();
        var topLevel = TopLevel.GetTopLevel(view)!;
        topLevel.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
        var bitmap = new RenderTargetBitmap(PixelSize.FromSize(topLevel.Bounds.Size, 1.5), new Vector(144, 144));
        bitmap.Render(topLevel);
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

        void SaveCompositor(string name)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            if (frame != null) frame.Save(Path.Combine(directory, name));
            else Save(name);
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

            // 5. Desktop window with expanded long/subtask row + completed section with time range pills
            vm.Settings = vm.Settings with { Theme = "dark" };
            drawer.ShowDesktop();
            window.Width = 1140;
            window.Height = 900;
            var longest = vm.Open.MaxBy(t => t.Text.Length);
            if (longest != null && !vm.IsExpanded(longest)) vm.ToggleExpanded(longest);
            vm.CompletedScope = CompletedTimeScope.LastSevenDays;
            vm.ShowCompleted = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var scroller = view.FindControl<ScrollViewer>("Scroller");
            if (scroller != null && scroller.ScrollBarMaximum.Y > 0)
                scroller.Offset = new Vector(0, Math.Min(200, scroller.ScrollBarMaximum.Y));
            Save("05-expanded-and-completed.png");
            if (scroller != null) scroller.Offset = default;

            if (dialogs)
            {
                if (longest != null && vm.IsExpanded(longest)) vm.ToggleExpanded(longest);
                vm.CompletedScope = CompletedTimeScope.All;
                vm.ShowCompleted = false;
                window.Width = 1140;
                window.Height = 740;

                // 6. Send to Orca dialog (Dark)
                var todo = vm.Open.FirstOrDefault(t => t.BotChat != null && t.BotItem?.Status == "needs_you")
                    ?? vm.Open.FirstOrDefault(t => t.BotChat != null)
                    ?? new Todo("preview", "拍板 Focus Todo 桌面版 UI 细节精修方向")
                    {
                        Bot = new("Shirley"),
                        BotChat = new("Shirley", 1) { ChatId = "review", Title = "Focus Todo 桌面版 UI 重构" },
                        BotItem = new("Shirley", 408)
                        {
                            Status = "needs_you",
                            Title = "确认 Focus Todo 桌面端视觉精修方向",
                            Summary = "采用方案 A（静墨清单无框细线阅读流）作为最终骨架？"
                        }
                    };
                view.Send(todo);
                Save("06-send-dialog-dark.png");

                // 7. Settings dialog (Dark)
                view.ShowSettings();
                Save("07-settings-dialog-dark.png");

                // 8. Bind Orca Item picker dialog (Dark)
                var items = vm.Store.Todos.Select(t => t.BotItem).OfType<BotItemLink>()
                    .Select(Orca.PickerEntry.ForItem).ToList();
                if (items.Count < 3)
                {
                    items.Add(Orca.PickerEntry.ForItem(new("Turtle", 415)
                    {
                        Status = "planned", Title = "梳理本周迭代中的阻塞项", Summary = "等待周会纪要"
                    }));
                }
                view.ShowPicker(todo, false, items.ToArray());
                Save("08-bind-picker-dark.png");

                // Close modal before capturing card menu & Needs you hover tooltip
                view.FindControl<Button>("DialogClose")!.RaiseEvent(new(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                // 9. Open card "..." MenuFlyout (Dark) — use real compositor framebuffer for OverlayPopupHost
                var more = view.FindControl<StackPanel>("Cards")!
                    .GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "More");
                if (more?.Flyout is MenuFlyout flyout)
                {
                    flyout.ShowAt(more);
                    SaveCompositor("09-card-menu-dark.png");
                    flyout.Hide();
                    Dispatcher.UIThread.RunJobs();
                }

                // 10. Open Needs you hover Tooltip card (Dark)
                var needsBtn = view.FindControl<StackPanel>("Cards")!
                    .GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => b.Classes.Contains("orca-strip") && ToolTip.GetTip(b) != null);
                if (needsBtn != null)
                {
                    ToolTip.SetIsOpen(needsBtn, true);
                    SaveCompositor("10-needs-tooltip-dark.png");
                    ToolTip.SetIsOpen(needsBtn, false);
                }
                else
                {
                    // Fallback when store has no BotItem (e.g. minimal unit test store): preview tooltip card directly
                    var overlay = OverlayLayer.GetOverlayLayer(window);
                    var tipBox = new Border
                    {
                        Classes = { "modal" },
                        Padding = new Thickness(12, 11),
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        Child = MainView.BuildItemTooltip(todo.BotItem!, "需我决策", "AmberInk")
                    };
                    overlay?.Children.Add(tipBox);
                    Save("10-needs-tooltip-dark.png");
                    overlay?.Children.Remove(tipBox);
                }
            }
        }
        finally { window.Close(); }
    }
}
