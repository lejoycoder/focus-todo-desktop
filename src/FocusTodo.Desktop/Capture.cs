using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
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

                // 9. Short right-click opens the same card MenuFlyout (Dark)
                var more = cardsPanel.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "More");
                if (more?.Flyout is not MenuFlyout flyout)
                    throw new InvalidOperationException("Offscreen capture failed: no card '...' MenuFlyout available for 09-card-menu-dark.png.");

                var beforeMenu = CaptureCompositorBytes("09-card-menu-dark.png (before)");
                var row = more.GetVisualAncestors().OfType<Border>().First(b => b.Tag is Todo);
                var menuAt = row.TranslatePoint(new Point(row.Bounds.Width * 0.65, 20), window)!.Value;
                window.MouseMove(menuAt);
                window.MouseDown(menuAt, MouseButton.Right);
                window.MouseUp(menuAt, MouseButton.Right);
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

                var beforeTooltip = CaptureCompositorBytes("10-needs-tooltip-dark.png (before)");
                ToolTip.SetIsOpen(needsBtn, true);
                try
                {
                    Pump();
                    if (!ToolTip.GetIsOpen(needsBtn))
                        throw new InvalidOperationException("Offscreen capture failed: Needs you tooltip did not open.");
                    if (ToolTip.GetTip(needsBtn) is not Control tipControl)
                        throw new InvalidOperationException("Offscreen capture failed: Needs you trigger does not carry a structured tooltip card.");
                    needsTooltipText = string.Join("\n", tipControl.GetLogicalDescendants()
                        .OfType<TextBlock>().Select(t => t.Text).Where(s => !string.IsNullOrWhiteSpace(s)));
                    if (!needsTooltipText.Contains("Needs you", StringComparison.Ordinal))
                        throw new InvalidOperationException("Offscreen capture failed: tooltip content does not represent a Needs you decision card.");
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

    public static readonly IReadOnlyList<string> ShowcaseFiles =
    [
        "01-desktop-dark-polished.png",
        "02-desktop-light-polished.png",
        "03-drawer-dark-polished.png",
        "04-drawer-light-polished.png",
        "05a-edge-handle-dark.png",
        "05b-edge-handle-light.png",
        "06-tooltip-plain-dark.png",
        "07-tooltip-plain-light.png",
        "08-tooltip-needsyou-dark.png",
        "09-tooltip-needsyou-light.png",
        "10-edit-priority-dropdown-dark.png",
        "11-edit-priority-dropdown-light.png",
        "12-filter-priority-dark.png",
        "13-card-menu-dark.png",
        "14-settings-dialog-dark.png"
    ];

    public static void RenderShowcase(MainViewModel vm, string directory)
    {
        Directory.CreateDirectory(directory);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var originalStore = vm.Store;
        var originalSettings = vm.Settings;
        var previewNow = PreviewTimestamp(vm.TodayDate);
        bool previewInjected = false;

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
            vm.SwapMemoryStoreForPreview(originalStore with { Todos = [.. additions, .. originalStore.Todos] });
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

        void Pump(Window w)
        {
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
        }

        void SaveSnap(string name)
        {
            Pump(window);
            using var bitmap = Snapshot(view);
            bitmap.Save(Path.Combine(directory, name));
        }

        void SaveCompositor(string name)
        {
            Pump(window);
            using var frame = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException($"Compositor frame capture returned null for '{name}'.");
            frame.Save(Path.Combine(directory, name));
        }

        void ClickControl(Control ctrl)
        {
            Pump(window);
            var pt = ctrl.TranslatePoint(new Point(ctrl.Bounds.Width / 2, ctrl.Bounds.Height / 2), window)!.Value;
            window.MouseMove(pt);
            window.MouseDown(pt, MouseButton.Left);
            window.MouseUp(pt, MouseButton.Left);
            Pump(window);
        }

        void CaptureEdge(string theme, string fileName)
        {
            vm.Settings = vm.Settings with { Theme = theme, SidebarCollapsed = false };
            using var edgeDrawer = new DrawerStateMachine(TimeProvider.System);
            using var shell = new DrawerShell(vm, edgeDrawer);
            shell.Start("drawer");
            Pump(shell.Edge);

            bool light = theme == "light";
            var bgHex = light ? "#F4F6F9" : "#181B20";
            var paneHex = light ? "#FFFFFF" : "#20242C";
            var lineHex = light ? "#E2E8F0" : "#2B303B";
            var inkHex = light ? "#1E293B" : "#CBD5E1";
            var mutedHex = light ? "#64748B" : "#8B95A9";
            var thumbHex = light ? "#CBD5E1" : "#3B4252";
            var outerHex = light ? "#E9EEF5" : "#0E1015";

            var bitmaps = new List<Bitmap>();
            Border RenderPanel(bool hovered, string caption)
            {
                shell.SetEdgeHovered(hovered);
                Pump(shell.Edge);
                var edgeBmp = new RenderTargetBitmap(
                    PixelSize.FromSize(new Size(shell.Edge.Width, shell.Edge.Height), 1.0),
                    new Vector(96, 96));
                edgeBmp.Render(shell.Edge);
                bitmaps.Add(edgeBmp);

                var scene = new Grid { Width = 280, Height = 260, Background = Brush.Parse(bgHex) };
                var txtStack = new StackPanel { Spacing = 8, Margin = new Thickness(16, 22, 22, 16) };
                txtStack.Children.Add(new TextBlock
                {
                    Text = caption, FontSize = 12.5, FontWeight = FontWeight.SemiBold,
                    Foreground = Brush.Parse(inkHex)
                });
                txtStack.Children.Add(new TextBlock
                {
                    Text = $"实际窗口尺寸：{shell.Edge.Width:0} × {shell.Edge.Height:0} DIP",
                    FontSize = 11.5, Foreground = Brush.Parse(mutedHex)
                });
                txtStack.Children.Add(new TextBlock
                {
                    Text = "右缘布局示意（实体滚动条命中以真机为准）",
                    FontSize = 11, Foreground = Brush.Parse(mutedHex)
                });
                txtStack.Children.Add(new Border { Height = 1, Background = Brush.Parse(lineHex), Margin = new Thickness(0, 6) });
                foreach (var note in new[]
                {
                    "• 贴右缘纯左圆角 (6,0,0,6)",
                    "• Win32 WS_POPUP + 1px MinTrack",
                    "• 绝不拉伸成肥大蓝块"
                })
                {
                    txtStack.Children.Add(new TextBlock
                    {
                        Text = note, FontSize = 11.5, Foreground = Brush.Parse(inkHex)
                    });
                }

                scene.Children.Add(new Border
                {
                    Background = Brush.Parse(paneHex),
                    BorderBrush = Brush.Parse(lineHex),
                    BorderThickness = new Thickness(0, 0, 1, 0),
                    Margin = new Thickness(0, 0, 18, 0),
                    Child = txtStack
                });
                scene.Children.Add(new Border
                {
                    Width = 6, Height = 72, CornerRadius = new CornerRadius(3),
                    Background = Brush.Parse(thumbHex),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 34, 10, 0)
                });
                scene.Children.Add(new Image
                {
                    Source = edgeBmp,
                    Width = shell.Edge.Width,
                    Height = shell.Edge.Height,
                    Stretch = Stretch.None,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                });

                return new Border
                {
                    BorderBrush = Brush.Parse(lineHex),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Child = scene
                };
            }

            var pair = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                Margin = new Thickness(16),
                Children =
                {
                    RenderPanel(false, "静息态（6 × 68 DIP + 琥珀提示点）"),
                    RenderPanel(true, "悬停态（10 × 76 DIP 轻扩微亮）")
                }
            };
            var hostWin = new Window
            {
                Content = pair,
                Width = 608,
                Height = 292,
                Background = Brush.Parse(outerHex),
                SystemDecorations = SystemDecorations.None
            };
            hostWin.Show();
            try
            {
                Pump(hostWin);
                using var shot = hostWin.CaptureRenderedFrame()
                    ?? throw new InvalidOperationException($"Edge handle frame capture returned null for '{fileName}'.");
                shot.Save(Path.Combine(directory, fileName));
            }
            finally
            {
                hostWin.Close();
                foreach (var b in bitmaps) b.Dispose();
            }
        }

        try
        {
            // 1 & 2: Standard Desktop (Dark & Light)
            SaveSnap("01-desktop-dark-polished.png");
            vm.Settings = vm.Settings with { Theme = "light" };
            SaveSnap("02-desktop-light-polished.png");

            // 3 & 4: Right Drawer (Dark & Light)
            vm.Settings = vm.Settings with { Theme = "dark" };
            drawer.ShowDrawer();
            window.Width = 420;
            window.Height = 780;
            SaveSnap("03-drawer-dark-polished.png");
            vm.Settings = vm.Settings with { Theme = "light" };
            SaveSnap("04-drawer-light-polished.png");

            // Back to Desktop size
            vm.Settings = vm.Settings with { Theme = "dark" };
            drawer.ShowDesktop();
            window.Width = 1140;
            window.Height = 740;
            Pump(window);

            // 5a & 5b: Edge Handle (Dark & Light)
            CaptureEdge("dark", "05a-edge-handle-dark.png");
            CaptureEdge("light", "05b-edge-handle-light.png");

            // 6 & 7: Plain text ToolTip visibly popped open under hovered toolbar button (Dark & Light)
            foreach (var (theme, fname) in new[] { ("dark", "06-tooltip-plain-dark.png"), ("light", "07-tooltip-plain-light.png") })
            {
                vm.Settings = vm.Settings with { Theme = theme };
                Pump(window);
                var tipTarget = view.FindControl<Button>("SwitchToDrawerButton")!;
                var center = tipTarget.TranslatePoint(new Point(tipTarget.Bounds.Width / 2, tipTarget.Bounds.Height / 2), window)!.Value;
                window.MouseMove(center);
                Pump(window);
                ToolTip.SetPlacement(tipTarget, PlacementMode.Bottom);
                ToolTip.SetVerticalOffset(tipTarget, 6);
                ToolTip.SetIsOpen(tipTarget, true);
                try { SaveCompositor(fname); }
                finally
                {
                    ToolTip.SetIsOpen(tipTarget, false);
                    Pump(window);
                }
            }

            // 8 & 9: Needs you rich ToolTip card visibly popped open (Dark & Light)
            foreach (var (theme, fname) in new[] { ("dark", "08-tooltip-needsyou-dark.png"), ("light", "09-tooltip-needsyou-light.png") })
            {
                vm.Settings = vm.Settings with { Theme = theme };
                Pump(window);
                var cardsPanel = view.FindControl<StackPanel>("Cards")!;
                var needsBtn = cardsPanel.GetVisualDescendants().OfType<Button>()
                    .First(b => b.Classes.Contains("needs-you-strip"));
                ToolTip.SetIsOpen(needsBtn, true);
                try { SaveCompositor(fname); }
                finally
                {
                    ToolTip.SetIsOpen(needsBtn, false);
                    Pump(window);
                }
            }

            // 10 & 11: Edit dialog with Priority dropdown expanded (Dark & Light)
            foreach (var (theme, fname) in new[] { ("dark", "10-edit-priority-dropdown-dark.png"), ("light", "11-edit-priority-dropdown-light.png") })
            {
                vm.Settings = vm.Settings with { Theme = theme };
                Pump(window);
                ClickControl(view.FindControl<Button>("AddButton")!);
                var priCombo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PriorityChoice");
                priCombo.SelectedIndex = 1; // 高
                priCombo.IsDropDownOpen = true;
                try { SaveCompositor(fname); }
                finally
                {
                    priCombo.IsDropDownOpen = false;
                    ClickControl(view.FindControl<Button>("DialogClose")!);
                }
            }

            // 12: Filter dialog with Priority dropdown expanded (Dark)
            vm.Settings = vm.Settings with { Theme = "dark" };
            Pump(window);
            ClickControl(view.FindControl<Button>("Filter")!);
            var filterPri = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "FilterPriorityChoice");
            filterPri.SelectedIndex = 2; // 高
            filterPri.IsDropDownOpen = true;
            try { SaveCompositor("12-filter-priority-dark.png"); }
            finally
            {
                filterPri.IsDropDownOpen = false;
                ClickControl(view.FindControl<Button>("DialogClose")!);
            }

            // 13: Card "..." MenuFlyout expanded (Dark)
            var moreBtn = view.FindControl<StackPanel>("Cards")!.GetVisualDescendants().OfType<Button>()
                .First(b => b.Name == "More");
            var flyout = (MenuFlyout)moreBtn.Flyout!;
            flyout.ShowAt(moreBtn);
            try { SaveCompositor("13-card-menu-dark.png"); }
            finally
            {
                flyout.Hide();
                Pump(window);
            }

            // 14: Settings dialog (Dark)
            view.ShowSettings();
            SaveSnap("14-settings-dialog-dark.png");
            ClickControl(view.FindControl<Button>("DialogClose")!);
        }
        finally
        {
            vm.Settings = originalSettings;
            window.Close();
            if (previewInjected) vm.SwapMemoryStoreForPreview(originalStore);
        }

        ValidateOutput(directory, ShowcaseFiles);
    }

    public static readonly IReadOnlyList<string> SliceKeyframeFiles =
    [
        "01-dark-slash-beam.png",
        "02-dark-hitstop-seam.png",
        "03-dark-split-slide.png",
        "04-dark-single-slash-undo.png",
        "05-light-slash-beam.png",
        "06-light-hitstop-seam.png",
        "07-light-split-slide.png",
        "08-settings-slice-toggles-dark.png",
        "09-settings-slice-toggles-light.png"
    ];

    private sealed class DeterministicClock(DateTimeOffset startUtc) : TimeProvider
    {
        private long ticks = startUtc.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(ticks, TimeSpan.Zero);
        public override long GetTimestamp() => ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void AdvanceMs(double ms) => ticks += (long)Math.Round(ms * TimeSpan.TicksPerMillisecond);
    }

    private static void WaitForUiTask(Task task, string operationName)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            if (task.IsCompleted) break;
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException($"Timed out waiting for {operationName}.");
            Thread.Sleep(2);
        }
        task.GetAwaiter().GetResult();
    }

    public static void RenderSliceKeyframes(MainViewModel sourceVm, string directory)
    {
        Directory.CreateDirectory(directory);
        var scratchDir = Directory.CreateTempSubdirectory("focus-slice-keyframes-");
        try
        {
            var previewNow = PreviewTimestamp(sourceVm.TodayDate);
            var baseStore = sourceVm.Store;
            var openCount = baseStore.Todos.Count(t => !t.Done && t.ArchivedAt == null);
            if (openCount < 4)
            {
                baseStore = baseStore with
                {
                    Todos =
                    [
                        CreatePreviewNeedsTodo(previewNow),
                        CreatePreviewExpandableTodo(previewNow),
                        new Todo("slice-demo-1", "完成居合斜斩交互细节与刃光节奏精修\n验证起斩刃光、顿挫闪缝与上下半片错位滑落效果。", previewNow - 240_000)
                        {
                            Priority = "urgent",
                            Bot = new("小星")
                        },
                        new Todo("slice-demo-2", "补充右键横划单次斜切手势与内置轻脆切割音效", previewNow - 180_000)
                        {
                            Priority = "high",
                            Bot = new("Shirley")
                        },
                        CreatePreviewCompletedTodo(previewNow),
                        .. baseStore.Todos
                    ]
                };
            }

            void RenderThemeSequence(
                string theme,
                string slashFile,
                string hitStopFile,
                string splitFile,
                string? gestureFile)
            {
                var runDir = Directory.CreateDirectory(Path.Combine(scratchDir.FullName, theme));
                var storePath = new StorePaths(runDir.FullName);
                File.WriteAllText(storePath.StoreFile, StoreJson.Serialize(baseStore));

                var clock = new DeterministicClock(DateTimeOffset.UtcNow);
                var vm = new MainViewModel(storePath, clock);
                WaitForUiTask(vm.LoadAsync(), "headless capture task");
                vm.Settings = vm.Settings with
                {
                    Theme = theme,
                    SidebarCollapsed = false,
                    CompleteSliceAnimationEnabled = true,
                    CompleteSliceSoundEnabled = true
                };

                using var drawer = new DrawerStateMachine(clock);
                drawer.ShowDesktop();
                var view = new MainView(vm, drawer)
                {
                    MotionPreference = new Platform.FixedMotionPreference(false),
                    SoundPlayer = Platform.SliceSoundController.Silent
                };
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
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }

                void DrainAndPump()
                {
                    Pump();
                    WaitForUiTask(view.DrainAsync(), "headless capture task");
                    Pump();
                }

                void Save(string fileName)
                {
                    view.StepSliceAnimations();
                    Pump();
                    using var bitmap = Snapshot(view);
                    bitmap.Save(Path.Combine(directory, fileName));
                }

                try
                {
                    Pump();
                    // Trigger checkbox auto-center slice on the 2nd visible open row (clean mid-list framing).
                    var cards = view.FindControl<StackPanel>("Cards")!
                        .GetVisualDescendants().OfType<Border>()
                        .Where(b => b.Tag is Todo t && !t.Done)
                        .ToList();
                    var targetCard = cards.Count >= 2 ? cards[1] : cards[0];
                    var check = targetCard.GetVisualDescendants().OfType<CheckBox>()
                        .Single(c => c.Name == "Complete");
                    var pt = check.TranslatePoint(new Point(check.Bounds.Width / 2, check.Bounds.Height / 2), window)!.Value;
                    window.MouseMove(pt);
                    window.MouseDown(pt, MouseButton.Left);
                    window.MouseUp(pt, MouseButton.Left);
                    DrainAndPump();

                    // Frame 1: Slash beam sweeping across row center (t = 54ms)
                    clock.AdvanceMs(54);
                    Save(slashFile);

                    // Frame 2: Hit-stop seam highlight flash + micro-sparks (t = 108ms)
                    clock.AdvanceMs(54);
                    Save(hitStopFile);

                    // Frame 3: Upper & lower halves cleanly split & offset sliding (t = 220ms)
                    clock.AdvanceMs(112);
                    Save(splitFile);

                    // Optional Frame 4: Right-drag across two rows completes only the first
                    if (gestureFile != null)
                    {
                        // Finish first demo slice cleanly.
                        clock.AdvanceMs(240);
                        view.StepSliceAnimations();
                        Pump();

                        var remaining = view.FindControl<StackPanel>("Cards")!
                            .GetVisualDescendants().OfType<Border>()
                            .Where(b => b.Tag is Todo t && !t.Done && b.IsHitTestVisible)
                            .ToList();
                        if (remaining.Count >= 2)
                        {
                            var rA = remaining[0];
                            var rB = remaining[1];
                            var pStart = rA.TranslatePoint(new Point(70, 6), window)!.Value;
                            var pMid = rA.TranslatePoint(new Point(290, rA.Bounds.Height - 4), window)!.Value;
                            var pEnd = rB.TranslatePoint(new Point(520, rB.Bounds.Height - 6), window)!.Value;

                            window.MouseDown(pStart, MouseButton.Right);
                            clock.AdvanceMs(14);
                            window.MouseMove(pMid, RawInputModifiers.RightMouseButton);
                            DrainAndPump();

                            // Let rA enter Split phase (110ms) while dragging down into rB!
                            clock.AdvanceMs(110);
                            window.MouseMove(pEnd, RawInputModifiers.RightMouseButton);
                            DrainAndPump();

                            // Only rA splits. The second row remains open.
                            clock.AdvanceMs(80);
                            Save(gestureFile);
                            window.MouseUp(pEnd, MouseButton.Right);
                            Pump();
                        }
                    }
                }
                finally
                {
                    window.Close();
                }
            }

            RenderThemeSequence(
                "dark",
                "01-dark-slash-beam.png",
                "02-dark-hitstop-seam.png",
                "03-dark-split-slide.png",
                "04-dark-single-slash-undo.png");

            RenderThemeSequence(
                "light",
                "05-light-slash-beam.png",
                "06-light-hitstop-seam.png",
                "07-light-split-slide.png",
                gestureFile: null);

            // Settings dialog screenshots (Dark & Light) showing both slice switches clearly
            foreach (var (theme, fileName) in new[]
            {
                ("dark", "08-settings-slice-toggles-dark.png"),
                ("light", "09-settings-slice-toggles-light.png")
            })
            {
                var runDir = Directory.CreateDirectory(Path.Combine(scratchDir.FullName, "settings-" + theme));
                var storePath = new StorePaths(runDir.FullName);
                File.WriteAllText(storePath.StoreFile, StoreJson.Serialize(baseStore));
                var vm = new MainViewModel(storePath, TimeProvider.System);
                WaitForUiTask(vm.LoadAsync(), "headless capture task");
                vm.Settings = vm.Settings with
                {
                    Theme = theme,
                    SidebarCollapsed = false,
                    CompleteSliceAnimationEnabled = true,
                    CompleteSliceSoundEnabled = true
                };
                using var drawer = new DrawerStateMachine(TimeProvider.System);
                drawer.ShowDesktop();
                var view = new MainView(vm, drawer);
                var window = new Window
                {
                    Content = view,
                    Width = 1140,
                    Height = 740,
                    SystemDecorations = SystemDecorations.None
                };
                window.Show();
                try
                {
                    view.ShowSettings();
                    using var bitmap = Snapshot(view);
                    bitmap.Save(Path.Combine(directory, fileName));
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            try { scratchDir.Delete(true); }
            catch { /* Best-effort temp cleanup. */ }
        }

        ValidateOutput(directory, SliceKeyframeFiles);
    }

    private sealed class ExactBitmapHost(Bitmap bitmap) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var src = new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            var dst = new Rect(0, 0, Bounds.Width, Bounds.Height);
            context.DrawImage(bitmap, src, dst);
        }
    }

    public static readonly IReadOnlyList<string> DrawerKeyframeFiles =
    [
        "01-dark-drawer-start.png",
        "02-dark-drawer-mid.png",
        "03-dark-drawer-settled.png",
        "04-light-drawer-start.png",
        "05-light-drawer-mid.png",
        "06-light-drawer-settled.png"
    ];

    public static void RenderDrawerKeyframes(MainViewModel sourceVm, string directory)
    {
        Directory.CreateDirectory(directory);
        var scratchDir = Directory.CreateTempSubdirectory("focus-drawer-keyframes-");
        try
        {
            var previewNow = PreviewTimestamp(sourceVm.TodayDate);
            var baseStore = sourceVm.Store;
            var openCount = baseStore.Todos.Count(t => !t.Done && t.ArchivedAt == null);
            if (openCount < 3)
            {
                baseStore = baseStore with
                {
                    Todos =
                    [
                        CreatePreviewNeedsTodo(previewNow),
                        CreatePreviewExpandableTodo(previewNow),
                        new Todo("drawer-demo-1", "验证右侧抽屉轻快柔和滑出与收回动画\n检查透明宿主窗口、左侧细边线与半透明淡入观感。", previewNow - 240_000)
                        {
                            Priority = "urgent",
                            Bot = new("小星")
                        },
                        CreatePreviewCompletedTodo(previewNow),
                        .. baseStore.Todos
                    ]
                };
            }

            const double drawerWidth = 420.0;
            const double stageWidth = 660.0;
            const double stageHeight = 760.0;
            const double dpiScale = 1.5;

            void RenderThemeFrames(string theme, (double ElapsedMs, string Label, string FileName)[] keyframes)
            {
                bool light = theme == "light";
                var runDir = Directory.CreateDirectory(Path.Combine(scratchDir.FullName, theme));
                var storePath = new StorePaths(runDir.FullName);
                File.WriteAllText(storePath.StoreFile, StoreJson.Serialize(baseStore));

                var clock = new DeterministicClock(DateTimeOffset.UtcNow);
                var vm = new MainViewModel(storePath, clock);
                WaitForUiTask(vm.LoadAsync(), "headless drawer keyframe task");
                vm.Settings = vm.Settings with { Theme = theme, DrawerWidth = (int)drawerWidth, SidebarCollapsed = false };

                using var drawer = new DrawerStateMachine(clock);
                using var shell = new DrawerShell(vm, drawer, clock, new Platform.FixedMotionPreference(false));
                shell.Start("drawer");

                void Pump(Window w)
                {
                    Dispatcher.UIThread.RunJobs();
                    w.UpdateLayout();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);
                    Dispatcher.UIThread.RunJobs();
                    w.UpdateLayout();
                }

                // Trigger gentle 260ms slide-in from collapsed right edge.
                drawer.Enter();
                shell.Main.Width = drawerWidth;
                shell.Main.Height = stageHeight;
                Pump(shell.Main);

                double currentMs = 0;
                foreach (var (targetMs, stageLabel, fileName) in keyframes)
                {
                    if (targetMs > currentMs)
                    {
                        clock.AdvanceMs(targetMs - currentMs);
                        currentMs = targetMs;
                    }
                    shell.StepSlideAnimation();
                    Pump(shell.Main);

                    var frame = shell.CurrentSlideFrame;
                    using var drawerBmp = new RenderTargetBitmap(
                        PixelSize.FromSize(new Size(drawerWidth, stageHeight), dpiScale),
                        new Vector(96 * dpiScale, 96 * dpiScale));
                    drawerBmp.Render(shell.Main);

                    // Composite the real transparent DrawerShell.Main frame flush right over a calm simulated desktop surface.
                    var deskBg = light ? "#E8EDF4" : "#181C24";
                    var paneBg = light ? "#F6F8FB" : "#1E232D";
                    var lineHex = light ? "#D4DCE7" : "#2B3242";
                    var inkHex = light ? "#1E293B" : "#E2E8F0";
                    var mutedHex = light ? "#64748B" : "#8B95A9";
                    var codeBarHex = light ? "#DCE3EE" : "#272E3D";
                    var accentHex = light ? "#2563EB" : "#4E8CFF";

                    var backdrop = new Grid { Width = stageWidth, Height = stageHeight, Background = Brush.Parse(deskBg) };

                    // Subtle simulated host app editor lines underneath the drawer so translucency & zero white-flash are visible.
                    var editorLines = new StackPanel
                    {
                        Spacing = 12,
                        Margin = new Thickness(24, 152, 28, 24),
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    double[] barWidths = [340, 480, 410, 520, 290, 460, 500, 380, 430, 320, 490, 360, 440, 310];
                    for (int i = 0; i < barWidths.Length; i++)
                    {
                        editorLines.Children.Add(new Border
                        {
                            Width = barWidths[i],
                            Height = i % 4 == 0 ? 12 : 9,
                            CornerRadius = new CornerRadius(4),
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Background = Brush.Parse(i % 4 == 0 ? lineHex : codeBarHex),
                            Opacity = light ? 0.85 : 0.78
                        });
                    }
                    backdrop.Children.Add(new Border
                    {
                        Background = Brush.Parse(paneBg),
                        BorderBrush = Brush.Parse(lineHex),
                        BorderThickness = new Thickness(0, 0, 1, 0),
                        Margin = new Thickness(12, 12, 0, 12),
                        CornerRadius = new CornerRadius(10, 0, 0, 10),
                        Child = editorLines
                    });

                    // Quiet telemetry pill strictly inside the left margin (x: 20..226), never overlapping the 420px drawer landing zone.
                    var hud = new Border
                    {
                        Width = 204,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(20, 22, 0, 0),
                        Padding = new Thickness(12, 10),
                        CornerRadius = new CornerRadius(9),
                        Background = Brush.Parse(light ? "#F0FFFFFF" : "#E612151C"),
                        BorderBrush = Brush.Parse(lineHex),
                        BorderThickness = new Thickness(1),
                        Child = new StackPanel
                        {
                            Spacing = 4,
                            Children =
                            {
                                new TextBlock
                                {
                                    Text = stageLabel,
                                    FontSize = 12.5,
                                    FontWeight = FontWeight.SemiBold,
                                    Foreground = Brush.Parse(accentHex)
                                },
                                new TextBlock
                                {
                                    Text = $"时间：{targetMs:0} / {DrawerSlideController.ExpandDurationMs:0} ms",
                                    FontSize = 11.5,
                                    Foreground = Brush.Parse(inkHex)
                                },
                                new TextBlock
                                {
                                    Text = $"进度：{frame.Progress * 100:0.0}% · 位移 X = {frame.OffsetX:0.0}",
                                    FontSize = 11,
                                    Foreground = Brush.Parse(mutedHex)
                                },
                                new TextBlock
                                {
                                    Text = $"透明度：{frame.Opacity:0.00} · 透明宿主窗口",
                                    FontSize = 11,
                                    Foreground = Brush.Parse(mutedHex)
                                }
                            }
                        }
                    };
                    backdrop.Children.Add(hud);

                    // Real DrawerShell.Main frame docked flush against the right edge using full PixelSize source rect.
                    backdrop.Children.Add(new ExactBitmapHost(drawerBmp)
                    {
                        Width = drawerWidth,
                        Height = stageHeight,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Stretch
                    });

                    var stageWin = new Window
                    {
                        Content = backdrop,
                        Width = stageWidth,
                        Height = stageHeight,
                        SystemDecorations = SystemDecorations.None
                    };
                    stageWin.Show();
                    try
                    {
                        Pump(stageWin);
                        using var outBmp = new RenderTargetBitmap(
                            PixelSize.FromSize(new Size(stageWidth, stageHeight), dpiScale),
                            new Vector(96 * dpiScale, 96 * dpiScale));
                        outBmp.Render(stageWin);
                        outBmp.Save(Path.Combine(directory, fileName));
                    }
                    finally
                    {
                        stageWin.Close();
                    }
                }
            }

            RenderThemeFrames("dark",
            [
                (24, "深色主题 · 起滑帧", "01-dark-drawer-start.png"),
                (65, "深色主题 · 过程半展开帧", "02-dark-drawer-mid.png"),
                (DrawerSlideController.ExpandDurationMs, "深色主题 · 停稳完全展开帧", "03-dark-drawer-settled.png")
            ]);

            RenderThemeFrames("light",
            [
                (24, "浅色主题 · 起滑帧", "04-light-drawer-start.png"),
                (65, "浅色主题 · 过程半展开帧", "05-light-drawer-mid.png"),
                (DrawerSlideController.ExpandDurationMs, "浅色主题 · 停稳完全展开帧", "06-light-drawer-settled.png")
            ]);
        }
        finally
        {
            try { scratchDir.Delete(true); }
            catch { /* Best-effort temp cleanup. */ }
        }

        ValidateOutput(directory, DrawerKeyframeFiles);
    }

    public static readonly IReadOnlyList<string> EnterKeyframeFiles =
    [
        "01-dark-enter-mid-140ms.png",
        "02-dark-enter-glow-scroll-320ms.png",
        "03-light-grouped-enter-180ms.png"
    ];

    public static void RenderEnterKeyframes(MainViewModel sourceVm, string directory)
    {
        Directory.CreateDirectory(directory);
        var scratchDir = Directory.CreateTempSubdirectory("focus-enter-keyframes-");
        try
        {
            var previewNow = PreviewTimestamp(sourceVm.TodayDate);
            var todayStr = sourceVm.TodayDate.ToString("yyyy-MM-dd");

            static void Pump(Window window)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            static void DrainAndPump(MainView view, Window window)
            {
                Pump(window);
                WaitForUiTask(view.DrainAsync(), "headless enter keyframe task");
                Pump(window);
            }

            // 1. Dark theme · Mid-enter keyframe (t = 140ms): smooth expand, gentle slide/fade & peak cobalt glow.
            {
                var runDir = Directory.CreateDirectory(Path.Combine(scratchDir.FullName, "dark-mid"));
                var storePath = new StorePaths(runDir.FullName);
                var demoStore = new FocusTodoStore
                {
                    Lists = [new("default", "收件箱")],
                    Todos =
                    [
                        new Todo("e1", "整理下周版本评审议程并同步给各模块负责人", previewNow - 600_000)
                        {
                            Priority = "high",
                            Due = todayStr,
                            Bot = new("Shirley")
                        },
                        new Todo("e2", "核对鞋面打粗测试集与边缘反光异常基准数据", previewNow - 400_000)
                        {
                            Priority = "medium",
                            Bot = new("小星")
                        },
                        new Todo("e3", "回归右侧抽屉透明宿主滑入与完成居合斜切动效", previewNow - 200_000)
                        {
                            Bot = new("Turtle")
                        }
                    ]
                };
                File.WriteAllText(storePath.StoreFile, StoreJson.Serialize(demoStore));

                var clock = new DeterministicClock(DateTimeOffset.UtcNow);
                var vm = new MainViewModel(storePath, clock);
                WaitForUiTask(vm.LoadAsync(), "headless enter keyframe load");
                vm.Settings = vm.Settings with { Theme = "dark", SidebarCollapsed = false };
                vm.Query = vm.Query with { Sort = TodoSort.Newest };

                using var drawer = new DrawerStateMachine(clock);
                drawer.ShowDesktop();
                var view = new MainView(vm, drawer, clock)
                {
                    MotionPreference = new Platform.FixedMotionPreference(false)
                };
                var window = new Window
                {
                    Content = view,
                    Width = 1140,
                    Height = 740,
                    SystemDecorations = SystemDecorations.None
                };
                window.Show();
                try
                {
                    Pump(window);
                    var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
                    quickInput.Focus();
                    quickInput.Text = "确认「方案 A · 柔和落墨」新增待办入场节奏与钴蓝微光层次\n平滑撑开行高、-8 DIP 轻柔下沉淡入，完成后自动收敛释放定时器。";
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    DrainAndPump(view, window);

                    clock.AdvanceMs(140);
                    view.StepEnterAnimation();
                    Pump(window);

                    using var bitmap = Snapshot(view);
                    bitmap.Save(Path.Combine(directory, EnterKeyframeFiles[0]));
                }
                finally { window.Close(); }
            }

            // 2. Dark theme · Settled glow fading + offscreen auto-scroll into viewport (t = 320ms).
            {
                var runDir = Directory.CreateDirectory(Path.Combine(scratchDir.FullName, "dark-scroll"));
                var storePath = new StorePaths(runDir.FullName);
                var longTodos = new List<Todo>
                {
                    CreatePreviewNeedsTodo(previewNow),
                    new Todo("s01", "核对高频任务看板与顶部快速录入连续回车焦点保持", previewNow - 900_000) { Priority = "urgent", Bot = new("小星") },
                    new Todo("s02", "确认激光标定界面与模板管理页视觉密度对齐方案", previewNow - 850_000) { Priority = "high", Due = todayStr, Bot = new("Shirley") },
                    new Todo("s03", "收口运动准入入口并清理冗余防呆补丁", previewNow - 800_000) { Priority = "high", Bot = new("Turtle") }
                };
                string[] extraTitles =
                [
                    "补充 CLI 与桌面端 store.lock 并发竞争回归用例",
                    "核对深浅双主题 Tooltip 表面与文字对比度（WCAG AA）",
                    "验证窗口最小化至托盘后 8 秒内存静默回收流程",
                    "整理第三方图标许可声明 THIRD-PARTY-NOTICES.txt",
                    "核对高 DPI 缩放下右侧边缘触发条 1px 放行表现",
                    "排查 Bot 事项历史补查节流缓存与手动刷新失效逻辑",
                    "复核应用设置中热键注册状态实时反馈文案",
                    "确认底部 ToastBar 悬停暂停倒计时与错误态警示样式",
                    "整理本周现场调试问题单与优先级重排结论",
                    "验证归档待办与已完成区间自定义日期选择器边界",
                    "检查单分类与多分类视图下侧栏智能收敛显示"
                ];
                for (int i = 0; i < extraTitles.Length; i++)
                    longTodos.Add(new Todo($"s{i + 4:00}", extraTitles[i], previewNow - 700_000 + i * 10_000));

                var longStore = new FocusTodoStore
                {
                    Lists = [new("default", "收件箱")],
                    Todos = longTodos
                };
                File.WriteAllText(storePath.StoreFile, StoreJson.Serialize(longStore));

                // Keep the new row after the noon-based samples even on morning runs.
                var clock = new DeterministicClock(DateTimeOffset.FromUnixTimeMilliseconds(previewNow));
                var vm = new MainViewModel(storePath, clock);
                WaitForUiTask(vm.LoadAsync(), "headless enter scroll load");
                vm.Settings = vm.Settings with { Theme = "dark", SidebarCollapsed = false };

                using var drawer = new DrawerStateMachine(clock);
                drawer.ShowDesktop();
                var view = new MainView(vm, drawer, clock)
                {
                    MotionPreference = new Platform.FixedMotionPreference(false)
                };
                var window = new Window
                {
                    Content = view,
                    Width = 1140,
                    Height = 640,
                    SystemDecorations = SystemDecorations.None
                };
                window.Show();
                try
                {
                    Pump(window);
                    var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
                    quickInput.Focus();
                    quickInput.Text = "长列表超屏新增待办：自动滚入视口并保留柔和钴蓝微光落点提示";
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    DrainAndPump(view, window);

                    // Step cleanly through expansion (140ms -> 280ms) to glow decay keyframe (320ms).
                    clock.AdvanceMs(140);
                    view.StepEnterAnimation();
                    Pump(window);
                    clock.AdvanceMs(140);
                    view.StepEnterAnimation();
                    Pump(window);
                    clock.AdvanceMs(40);
                    view.StepEnterAnimation();
                    Pump(window);

                    var scroller = view.FindControl<ScrollViewer>("Scroller")!;
                    if (scroller.Offset.Y <= 50.0)
                        throw new InvalidOperationException($"Expected offscreen auto-scroll to advance Scroller.Offset.Y, got {scroller.Offset.Y}.");

                    using var bitmap = Snapshot(view);
                    bitmap.Save(Path.Combine(directory, EnterKeyframeFiles[1]));
                }
                finally { window.Close(); }
            }

            // 3. Light theme · Grouped mode enter keyframe (t = 180ms): auto-expanded category + light cobalt glow contrast.
            {
                var runDir = Directory.CreateDirectory(Path.Combine(scratchDir.FullName, "light-grouped"));
                var storePath = new StorePaths(runDir.FullName);
                var groupedStore = new FocusTodoStore
                {
                    Lists =
                    [
                        new("default", "收件箱"),
                        new("dev", "产品研发"),
                        new("team", "团队协作")
                    ],
                    Todos =
                    [
                        CreatePreviewNeedsTodo(previewNow) with { List = "dev" },
                        new Todo("g-def-1", "核对下周客户现场回访日程与演示环境清单", previewNow - 500_000)
                        {
                            Priority = "medium"
                        },
                        new Todo("g-dev-1", "完善跨分类分组折叠态与行内无冲突色标徽章验收", previewNow - 420_000)
                        {
                            List = "dev",
                            Priority = "high",
                            Bot = new("小星")
                        },
                        new Todo("g-team-1", "同步设计系统语义色规范，避免分类色与告警色撞车", previewNow - 320_000)
                        {
                            List = "team",
                            Priority = "low",
                            Bot = new("Turtle")
                        }
                    ]
                };
                File.WriteAllText(storePath.StoreFile, StoreJson.Serialize(groupedStore));

                var clock = new DeterministicClock(DateTimeOffset.UtcNow);
                var vm = new MainViewModel(storePath, clock);
                WaitForUiTask(vm.LoadAsync(), "headless enter grouped load");
                vm.Settings = vm.Settings with { Theme = "light", SidebarCollapsed = false, GroupByCategory = true };

                using var drawer = new DrawerStateMachine(clock);
                drawer.ShowDesktop();
                var view = new MainView(vm, drawer, clock)
                {
                    MotionPreference = new Platform.FixedMotionPreference(false)
                };
                var window = new Window
                {
                    Content = view,
                    Width = 1140,
                    Height = 740,
                    SystemDecorations = SystemDecorations.None
                };
                window.Show();
                try
                {
                    Pump(window);
                    // Collapse "产品研发" first to also demonstrate automatic group expansion on interactive create.
                    vm.ToggleGroupCollapsed(TodoGroupSection.CategoryGroupKey("dev"));
                    Pump(window);

                    var addBtn = view.FindControl<Button>("AddButton")!;
                    var addPt = addBtn.TranslatePoint(new Point(addBtn.Bounds.Width / 2, addBtn.Bounds.Height / 2), window)!.Value;
                    window.MouseMove(addPt);
                    window.MouseDown(addPt, MouseButton.Left);
                    window.MouseUp(addPt, MouseButton.Left);
                    Pump(window);

                    var editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
                    editor.Text = "浅色主题分组模式下新增待办入场微光对比度与自动展开验证";
                    var listCombo = view.GetVisualDescendants().OfType<ComboBox>()
                        .First(c => c.ItemsSource is string[] arr && arr.Contains("产品研发"));
                    listCombo.SelectedIndex = Array.IndexOf((string[])listCombo.ItemsSource!, "产品研发");
                    var saveBtn = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存"));
                    var savePt = saveBtn.TranslatePoint(new Point(saveBtn.Bounds.Width / 2, saveBtn.Bounds.Height / 2), window)!.Value;
                    window.MouseMove(savePt);
                    window.MouseDown(savePt, MouseButton.Left);
                    window.MouseUp(savePt, MouseButton.Left);
                    window.MouseMove(new Point(2, 2));
                    DrainAndPump(view, window);

                    clock.AdvanceMs(180);
                    view.StepEnterAnimation();
                    Pump(window);

                    using var bitmap = Snapshot(view);
                    bitmap.Save(Path.Combine(directory, EnterKeyframeFiles[2]));
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            try { scratchDir.Delete(true); }
            catch { /* Best-effort temp cleanup. */ }
        }

        ValidateOutput(directory, EnterKeyframeFiles);
    }
}
