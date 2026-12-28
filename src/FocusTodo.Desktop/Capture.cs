using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Core;
using FocusTodo.Desktop.Views;

namespace FocusTodo.Desktop;

public sealed record CaptureReport(
    IReadOnlyList<string> Files,
    int CardMenuItemCount,
    string NeedsTooltipText,
    bool UsedMemoryPreview,
    string? ExpandedTodoId = null,
    int ExpandedSubtaskCount = 0,
    int VisibleCompletedCount = 0,
    bool CompletedTimePillsVisible = false);

public static class Capture
{
    public static readonly IReadOnlyList<string> BaseFiles =
    [
        "01-desktop-dark.png",
        "02-desktop-light.png",
        "03-drawer-dark.png",
        "04-drawer-light.png",
        "05-expanded-and-completed.png"
    ];

    public static readonly IReadOnlyList<string> ContractFiles =
    [
        "01-desktop-dark.png",
        "02-desktop-light.png",
        "03-drawer-dark.png",
        "04-drawer-light.png",
        "05-expanded-and-completed.png",
        "06-send-dialog-dark.png",
        "07-settings-dialog-dark.png",
        "08-bind-picker-dark.png",
        "09-card-menu-dark.png",
        "10-needs-tooltip-dark.png"
    ];

    private static long PreviewTimestamp(DateOnly today)
    {
        var noon = today.ToDateTime(new TimeOnly(12, 0));
        return new DateTimeOffset(noon, TimeZoneInfo.Local.GetUtcOffset(noon)).ToUnixTimeMilliseconds();
    }

    private static bool IsExpandableTodo(Todo todo)
    {
        var lines = todo.Text.ReplaceLineEndings("\n").Split('\n');
        if (lines.Length == 0) return false;
        bool firstIsStep = MainViewModel.Step.IsMatch(lines[0]);
        int start = firstIsStep ? 0 : 1;
        int subtasks = 0;
        int prose = 0;
        for (int i = start; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            if (MainViewModel.Step.IsMatch(lines[i])) subtasks++;
            else prose++;
        }
        return subtasks > 2 || prose > (subtasks > 0 ? 2 : 3);
    }

    private static int SubtaskCount(Todo todo) =>
        todo.Text.ReplaceLineEndings("\n").Split('\n').Count(l => MainViewModel.Step.IsMatch(l));

    private static Todo CreatePreviewNeedsTodo(long now) => new("capture-preview-needs",
        "拍板 Focus Todo 桌面版 UI 细节精修方向\n对比三套结构原型，确认主窗口排版、无框细线层次与抽屉切换手感。",
        now - 540_000)
    {
        Priority = "high",
        Bot = new("Shirley"),
        BotChat = new("Shirley", 1) { ChatId = "review", Title = "Focus Todo 桌面版 UI 重构" },
        BotItem = new("Shirley", 408)
        {
            Status = "needs_you",
            Title = "确认 Focus Todo 桌面端视觉精修方向",
            Summary = "三套 UI 原型你更倾向哪一套作为最终骨架？",
            Detail = "三套 UI 原型你更倾向哪一套作为最终骨架？\n\nA 采用方案 A（静墨清单 · 无框细线阅读流）（推荐）\nB 采用方案 B（双栏工作台 · 极窄图标栏 + 右侧直编）\nC 采用方案 C（态势分流 · 去侧边栏 + 需决策置顶）"
        }
    };

    private static Todo CreatePreviewExpandableTodo(long now) => new("capture-preview-checklist",
        "激光标定界面与整体风格对齐模板管理页\n把视觉密度和交互手势统一收口，减少现场调机误操作：\n- [x] 标题字号与卡片外间距对齐模板管理页\n- [x] 允许用户戳点直接落在 Z=0 位置\n- [ ] 按住 Alt 时的十字光标改为高对比不透明色\n- [ ] 移除图片编辑区多余的「草稿/已应用」角标",
        now - 3_600_000)
    {
        Priority = "medium",
        Bot = new("小星")
    };

    private static Todo CreatePreviewCompletedTodo(long now) => new("capture-preview-done",
        "修复打开对话触发 Orca 新窗口的问题（统一同窗切页）",
        now - 200_000)
    {
        Done = true,
        DoneAt = now - 120_000,
        Bot = new("Shirley")
    };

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

    public static void ValidateOutput(string directory, IReadOnlyList<string> expectedFiles)
    {
        foreach (var name in expectedFiles)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path))
                throw new InvalidOperationException($"Offscreen capture contract violated: missing '{name}'.");
            if (new FileInfo(path).Length == 0)
                throw new InvalidOperationException($"Offscreen capture contract violated: empty file '{name}'.");
        }
    }

    // Only invoked after the headless backend is initialized. Never starts the desktop lifetime.
    public static void Render(MainViewModel vm, string directory, bool dialogs = false) =>
        RenderWithReport(vm, directory, dialogs);

    public static CaptureReport RenderWithReport(MainViewModel vm, string directory, bool dialogs = false)
    {
        Directory.CreateDirectory(directory);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var originalStore = vm.Store;
        var originalSettings = vm.Settings;
        var originalCompletedScope = vm.CompletedScope;
        var originalShowCompleted = vm.ShowCompleted;
        var previewNow = PreviewTimestamp(vm.TodayDate);
        bool previewInjected = false;
        int cardMenuItemCount = 0;
        string needsTooltipText = "";
        string? expandedTodoId = null;
        int expandedSubtaskCount = 0;
        int visibleCompletedCount = 0;
        bool completedTimePillsVisible = false;
        Todo? expandTarget = null;

        // Ensure all 3 core capture scenarios exist in memory before rendering; never mutate disk.
        var activeTodos = originalStore.Todos.Where(t => t.ArchivedAt == null).ToList();
        var additions = new List<Todo>();
        if (!activeTodos.Any(t => !t.Done && t.BotItem?.Status == "needs_you"))
            additions.Add(CreatePreviewNeedsTodo(previewNow));
        if (!activeTodos.Any(t => !t.Done && IsExpandableTodo(t)))
            additions.Add(CreatePreviewExpandableTodo(previewNow));
        if (!activeTodos.Any(t => t.Done && TodoQuery.MatchesCompletedRange(t, DoneRange.LastSevenDays, vm.TodayDate)))
            additions.Add(CreatePreviewCompletedTodo(previewNow));
        if (additions.Count > 0)
        {
            vm.SwapMemoryStoreForPreview(originalStore with
            {
                Todos = [.. additions, .. originalStore.Todos]
            });
            previewInjected = true;
        }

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

        void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        void Save(string name)
        {
            using var bitmap = Snapshot(view);
            bitmap.Save(Path.Combine(directory, name));
        }

        byte[] CaptureCompositorBytes(string scenario)
        {
            Pump();
            using var frame = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException($"Compositor frame capture returned null for '{scenario}'.");
            using var ms = new MemoryStream();
            frame.Save(ms);
            var bytes = ms.ToArray();
            if (bytes.Length == 0)
                throw new InvalidOperationException($"Compositor frame capture produced 0 bytes for '{scenario}'.");
            return bytes;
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
            vm.CompletedScope = CompletedTimeScope.LastSevenDays;
            vm.ShowCompleted = true;
            Pump();

            var cardsPanel = view.FindControl<StackPanel>("Cards")!;
            expandTarget = cardsPanel.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Tag is Todo t && !t.Done &&
                            b.GetVisualDescendants().OfType<Button>().Any(btn => btn.Name == "ExpandText" && btn.IsVisible))
                .Select(b => (Todo)b.Tag!)
                .OrderByDescending(SubtaskCount)
                .ThenByDescending(t => t.Text.Length)
                .FirstOrDefault();
            if (expandTarget == null)
                throw new InvalidOperationException("Offscreen capture failed: no expandable open card available for 05-expanded-and-completed.png.");

            if (!vm.IsExpanded(expandTarget)) vm.ToggleExpanded(expandTarget);
            Pump();

            var expandedCard = cardsPanel.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => b.Tag is Todo t && t.Id == expandTarget.Id);
            var collapseBtn = expandedCard?.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(btn => btn.Name == "ExpandText" && btn.IsVisible);
            bool showsCollapseLabel = collapseBtn?.GetVisualDescendants().OfType<TextBlock>()
                .Any(tb => tb.Text == "收起") == true;
            if (expandedCard == null || !vm.IsExpanded(expandTarget) || !showsCollapseLabel)
                throw new InvalidOperationException("Offscreen capture failed: target card did not render in expanded state for 05-expanded-and-completed.png.");

            var completedHeader = cardsPanel.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Name == "CompletedHeader" && b.IsVisible);
            string[] pillNames = ["DoneScopeToday", "DoneScopeWeek", "DoneScopeAll"];
            bool allPillsVisible = pillNames.All(name =>
                cardsPanel.GetVisualDescendants().OfType<Button>().Any(b => b.Name == name && b.IsVisible));
            int renderedCompletedCount = cardsPanel.GetVisualDescendants().OfType<Border>()
                .Count(b => b.Tag is Todo t && t.Done && b.IsVisible);
            if (completedHeader == null || !vm.CompletedVisible || !allPillsVisible || renderedCompletedCount == 0)
                throw new InvalidOperationException("Offscreen capture failed: completed section or time range pills missing in 05-expanded-and-completed.png.");

            expandedTodoId = expandTarget.Id;
            expandedSubtaskCount = expandedCard.GetVisualDescendants().OfType<CheckBox>()
                .Count(c => c.Name != "Complete" && c.IsVisible);
            visibleCompletedCount = renderedCompletedCount;
            completedTimePillsVisible = allPillsVisible;

            var scroller = view.FindControl<ScrollViewer>("Scroller");
            if (scroller != null && scroller.ScrollBarMaximum.Y > 0)
                scroller.Offset = new Vector(0, Math.Min(200, scroller.ScrollBarMaximum.Y));
            Save("05-expanded-and-completed.png");
            if (scroller != null) scroller.Offset = default;

            if (dialogs)
            {
                if (vm.IsExpanded(expandTarget)) vm.ToggleExpanded(expandTarget);
                vm.CompletedScope = CompletedTimeScope.All;
                vm.ShowCompleted = false;
                window.Width = 1140;
                window.Height = 740;
                Pump();

                // 6. Send to Orca dialog (Dark)
                var todo = vm.Open.FirstOrDefault(t => t.BotChat != null && t.BotItem?.Status == "needs_you")
                    ?? vm.Open.FirstOrDefault(t => t.BotChat != null)
                    ?? vm.Open.FirstOrDefault()
                    ?? CreatePreviewNeedsTodo(previewNow);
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
                Pump();

                // 9. Open card "..." MenuFlyout (Dark)
                var more = cardsPanel.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "More");
                if (more?.Flyout is not MenuFlyout flyout)
                    throw new InvalidOperationException("Offscreen capture failed: no card '...' MenuFlyout available for 09-card-menu-dark.png.");

                var beforeMenu = CaptureCompositorBytes("09-card-menu-dark.png (before)");
                flyout.ShowAt(more);
                try
                {
                    Pump();
                    cardMenuItemCount = flyout.Items.OfType<MenuItem>().Count();
                    if (cardMenuItemCount == 0)
                        throw new InvalidOperationException("Offscreen capture failed: card MenuFlyout opened with 0 items.");
                    var afterMenu = CaptureCompositorBytes("09-card-menu-dark.png");
                    if (afterMenu.AsSpan().SequenceEqual(beforeMenu))
                        throw new InvalidOperationException("Offscreen capture failed: card MenuFlyout did not render visibly.");
                    File.WriteAllBytes(Path.Combine(directory, "09-card-menu-dark.png"), afterMenu);
                }
                finally
                {
                    flyout.Hide();
                    Pump();
                }

                // 10. Open Needs you hover Tooltip card (Dark) — match ONLY true needs-you-strip controls
                var needsBtn = cardsPanel.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => b.Classes.Contains("needs-you-strip"));
                if (needsBtn == null)
                    throw new InvalidOperationException("Offscreen capture failed: no Needs you trigger available for 10-needs-tooltip-dark.png.");

                if (ToolTip.GetTip(needsBtn) is not Control tipControl)
                    throw new InvalidOperationException("Offscreen capture failed: Needs you trigger does not carry a structured tooltip card.");

                needsTooltipText = string.Join("\n", tipControl.GetLogicalDescendants()
                    .OfType<TextBlock>().Select(t => t.Text).Where(s => !string.IsNullOrWhiteSpace(s)));
                if (!needsTooltipText.Contains("Needs you", StringComparison.Ordinal))
                    throw new InvalidOperationException("Offscreen capture failed: tooltip content does not represent a Needs you decision card.");

                var beforeTooltip = CaptureCompositorBytes("10-needs-tooltip-dark.png (before)");
                ToolTip.SetIsOpen(needsBtn, true);
                try
                {
                    Pump();
                    if (!ToolTip.GetIsOpen(needsBtn))
                        throw new InvalidOperationException("Offscreen capture failed: Needs you tooltip did not open.");
                    var afterTooltip = CaptureCompositorBytes("10-needs-tooltip-dark.png");
                    if (afterTooltip.AsSpan().SequenceEqual(beforeTooltip))
                        throw new InvalidOperationException("Offscreen capture failed: Needs you tooltip did not render visibly.");
                    File.WriteAllBytes(Path.Combine(directory, "10-needs-tooltip-dark.png"), afterTooltip);
                }
                finally
                {
                    ToolTip.SetIsOpen(needsBtn, false);
                    Pump();
                }
            }
        }
        finally
        {
            if (expandTarget != null && vm.IsExpanded(expandTarget)) vm.ToggleExpanded(expandTarget);
            vm.CompletedScope = originalCompletedScope;
            vm.ShowCompleted = originalShowCompleted;
            vm.Settings = originalSettings;
            window.Close();
            if (previewInjected) vm.SwapMemoryStoreForPreview(originalStore);
        }

        var expected = dialogs ? ContractFiles : BaseFiles;
        ValidateOutput(directory, expected);
        return new CaptureReport(
            expected.Select(name => Path.Combine(directory, name)).ToArray(),
            cardMenuItemCount,
            needsTooltipText,
            previewInjected,
            expandedTodoId,
            expandedSubtaskCount,
            visibleCompletedCount,
            completedTimePillsVisible);
    }
}
