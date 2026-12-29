using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Desktop;
using FocusTodo.Desktop.Platform;
using FocusTodo.Desktop.Views;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class EnterAnimationViewTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-enter-ui-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Click(Window window, Control control)
    {
        Pump(window);
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Pump(window);
    }

    private static Border RowOf(MainView view, string todoId) =>
        view.FindControl<StackPanel>("Cards")!
            .GetVisualDescendants().OfType<Border>()
            .Single(b => b.Tag is Todo t && t.Id == todoId);

    private static Decorator? EnterHostOf(Border row) =>
        row.GetVisualParent() is Decorator d && d.Name == "EnterRowHost" ? d : null;

    [AvaloniaFact]
    public async Task QuickAddFromAllAndTodayDoneAndFullFormDialogAnimateAndCleanUpAt680ms()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("seed", "已有基线待办", 1000));
        await vm.AddAsync(new Todo("done-today", "今天已完成基线", 1100)
            .WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 1. Quick-add in SmartView.All triggers enter animation.
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "第一条快速录入\n补充第二行描述以验证自然高度量测";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var added1 = vm.Store.Todos.Single(t => t.Text.StartsWith("第一条快速录入", StringComparison.Ordinal));
            Assert.Equal(1, view.ActiveEnterAnimationCount);
            Assert.True(view.IsEnterAnimationActive(added1.Id));
            Assert.True(view.IsEnterTimerRunning);

            var row1 = RowOf(view, added1.Id);
            var host1 = EnterHostOf(row1);
            Assert.NotNull(host1);
            Assert.True(host1!.ClipToBounds);
            Assert.Equal(0.0, host1.Bounds.Height, precision: 2);
            Assert.Equal(0.0, row1.Opacity, precision: 3);
            var t0 = Assert.IsType<TranslateTransform>(row1.RenderTransform);
            Assert.Equal(-8.0, t0.Y, precision: 3);

            // Mid-reveal at t = 140ms: partial height (< natural), partial opacity, small offset, cobalt glow visible.
            clock.Advance(TimeSpan.FromMilliseconds(140));
            view.StepEnterAnimation();
            Pump(window);

            double midHeight = host1.Bounds.Height;
            Assert.True(midHeight > 10.0, $"Expected partial expanded height > 10, got {midHeight}");
            Assert.Equal(0.875, row1.Opacity, precision: 3);
            Assert.Equal(-1.0, t0.Y, precision: 3);
            var glowBrush = Assert.IsAssignableFrom<ISolidColorBrush>(row1.Background);
            Assert.True(glowBrush.Opacity > 0.10, $"Expected cobalt glow opacity > 0.10, got {glowBrush.Opacity}");

            // Reveal finished at t = 280ms: full natural height (> midHeight), OffsetY=0, Opacity=1, glow still active.
            clock.Advance(TimeSpan.FromMilliseconds(140));
            view.StepEnterAnimation();
            Pump(window);

            double fullHeight = host1.Bounds.Height;
            Assert.True(fullHeight > midHeight + 1.0, $"Expected full height ({fullHeight}) > mid height ({midHeight})");
            Assert.True(double.IsNaN(host1.Height));
            Assert.Equal(1.0, row1.Opacity, precision: 3);
            Assert.Equal(0.0, t0.Y, precision: 3);
            Assert.True(glowBrush.Opacity > 0.05, $"Expected lingering cobalt glow at 280ms, got {glowBrush.Opacity}");
            Assert.Equal(1, view.ActiveEnterAnimationCount);

            // Completed at t = 680ms: transform, glow, fixed height cleared and timer stopped.
            clock.Advance(TimeSpan.FromMilliseconds(400));
            view.StepEnterAnimation();
            Pump(window);

            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterAnimationActive(added1.Id));
            Assert.False(view.IsEnterTimerRunning);
            Assert.Null(row1.RenderTransform);
            Assert.Equal(1.0, row1.Opacity, precision: 3);
            Assert.True(double.IsNaN(host1.Height));
            Assert.Equal(Brushes.Transparent, row1.Background);

            // 2. Quick-add while in SmartView.TodayDone switches back to All and MUST still animate!
            vm.SelectSmartView(SmartView.TodayDone);
            Pump(window);
            Assert.Equal(SmartView.TodayDone, vm.ActiveSmartView);

            quickInput.Focus();
            quickInput.Text = "从今天完成视图快速录入";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            Assert.Equal(SmartView.All, vm.ActiveSmartView);
            var added2 = vm.Store.Todos.Single(t => t.Text == "从今天完成视图快速录入");
            Assert.Equal(1, view.ActiveEnterAnimationCount);
            Assert.True(view.IsEnterAnimationActive(added2.Id));
            Assert.True(view.IsEnterTimerRunning);
            Assert.NotNull(EnterHostOf(RowOf(view, added2.Id)));

            clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.TotalDurationMs));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 3. Full-form create via Edit(null) triggers enter animation and cleans up.
            Click(window, view.FindControl<Button>("AddButton")!);
            var editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editor.Text = "完整弹窗新建待办";
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await view.DrainAsync();
            Pump(window);

            var added3 = vm.Store.Todos.Single(t => t.Text == "完整弹窗新建待办");
            Assert.Equal(1, view.ActiveEnterAnimationCount);
            Assert.True(view.IsEnterAnimationActive(added3.Id));
            Assert.True(view.IsEnterTimerRunning);

            clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.TotalDurationMs));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ExternalRefreshUndoDeleteReopenViewSwitchAndHiddenCreatesNeverTriggerEnterAnimation()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("open-1", "待删测试项", 1000));
        await vm.AddAsync(new Todo("done-1", "已完成待重开项", 1100)
            .WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()));
        vm.ShowCompleted = true;

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);

            // 1. External CLI / file write + RefreshAsync must NEVER animate.
            var repo = new FocusTodoStoreRepository(paths);
            var disk = await repo.ReadAsync();
            await repo.SaveAsync(disk, disk with
            {
                Todos = [.. disk.Todos, new Todo("cli-ext", "外部 CLI 新增", 2000)]
            });
            await vm.RefreshAsync();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 1b. ImportAsync must NEVER animate.
            await vm.ImportAsync("- [ ] 导入的新待办不误播入场动效");
            Pump(window);
            Assert.Contains(vm.Store.Todos, t => t.Text == "导入的新待办不误播入场动效");
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 2. Delete + UndoAsync must NEVER animate.
            await vm.DeleteAsync([vm.Store.Todos.Single(t => t.Id == "open-1")]);
            Pump(window);
            await vm.UndoAsync();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 3. Reopening a completed todo must NEVER animate.
            var doneRow = RowOf(view, "done-1");
            var doneCheck = doneRow.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, doneCheck);
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 4. Switching views/sort must NEVER animate.
            vm.SelectSmartView(SmartView.NeedsYou);
            Pump(window);
            vm.SelectSmartView(SmartView.All);
            vm.Query = vm.Query with { Sort = TodoSort.Newest };
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);

            // 5. Quick-add hidden by active search filter must NOT start animation or timer.
            vm.Query = vm.Query with { Search = "不存在的筛选关键词" };
            Pump(window);
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "被搜索隐藏的新项";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);
            Assert.Contains(vm.Store.Todos, t => t.Text == "被搜索隐藏的新项");
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 6. Full-form Edit(null) while staying on TodayDone view (item not in vm.Open) must NOT animate.
            vm.Query = new();
            vm.SelectSmartView(SmartView.TodayDone);
            Pump(window);
            Click(window, view.FindControl<Button>("AddButton")!);
            var editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editor.Text = "在今天完成视图弹窗新建";
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(SmartView.TodayDone, vm.ActiveSmartView);
            Assert.Contains(vm.Store.Todos, t => t.Text == "在今天完成视图弹窗新建");
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RapidConsecutiveQuickAddsContinueFirstRowAcrossFullRenderAndKeepFocusInInput()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();

            // Rapid entry #1
            quickInput.Text = "连发第一条";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var first = vm.Store.Todos.Single(t => t.Text == "连发第一条");
            Assert.True(quickInput.IsFocused);
            Assert.Equal(1, view.ActiveEnterAnimationCount);

            // Advance 140ms, then submit entry #2 (triggers full Render!)
            clock.Advance(TimeSpan.FromMilliseconds(140));
            view.StepEnterAnimation();
            Pump(window);

            quickInput.Text = "连发第二条";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var second = vm.Store.Todos.Single(t => t.Text == "连发第二条");
            Assert.True(quickInput.IsFocused);
            Assert.Equal(2, view.ActiveEnterAnimationCount);

            // First row MUST keep its ~140ms elapsed progress across full Render (NOT reset to 0!)
            var row1AfterRender = RowOf(view, first.Id);
            var row2AfterRender = RowOf(view, second.Id);
            Assert.Equal(0.875, row1AfterRender.Opacity, precision: 3);
            Assert.Equal(-1.0, Assert.IsType<TranslateTransform>(row1AfterRender.RenderTransform).Y, precision: 3);
            Assert.Equal(0.0, row2AfterRender.Opacity, precision: 3);
            Assert.Equal(-8.0, Assert.IsType<TranslateTransform>(row2AfterRender.RenderTransform).Y, precision: 3);

            // Advance 540ms -> first hits 680ms (finished), second is at 540ms (still active)
            clock.Advance(TimeSpan.FromMilliseconds(540));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(1, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterAnimationActive(first.Id));
            Assert.True(view.IsEnterAnimationActive(second.Id));
            Assert.True(view.IsEnterTimerRunning);
            Assert.Null(row1AfterRender.RenderTransform);

            // Advance 140ms -> second hits 680ms, both done and timer stops
            clock.Advance(TimeSpan.FromMilliseconds(140));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
            Assert.Null(row2AfterRender.RenderTransform);
            Assert.True(quickInput.IsFocused);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ReducedMotionSkipsEnterAnimationAndTimerCompletely()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(true) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "减少动画直达终态";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var added = vm.Store.Todos.Single(t => t.Text == "减少动画直达终态");
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
            var row = RowOf(view, added.Id);
            Assert.Null(EnterHostOf(row));
            Assert.Equal(1.0, row.Opacity, precision: 3);
            Assert.Null(row.RenderTransform);
            Assert.True(row.Bounds.Height > 20.0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OffscreenNewTodoAutoScrollsIntoViewportWithoutStealingFocusAndInViewportDoesNotJump(
        bool prefersReducedMotion)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        for (int i = 1; i <= 18; i++)
            await vm.AddAsync(new Todo($"item-{i}", $"已有长列表待办项 #{i:00}", 1000 + i * 10));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(prefersReducedMotion) };
        var window = new Window { Content = view, Width = 1140, Height = 580 };
        window.Show();
        try
        {
            Pump(window);
            var scroller = view.FindControl<ScrollViewer>("Scroller")!;
            var toastBar = view.FindControl<Border>("ToastBar")!;
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;

            Assert.True(scroller.ScrollBarMaximum.Y > 200.0, $"Expected overflowing list, maxY={scroller.ScrollBarMaximum.Y}");
            Assert.Equal(0.0, scroller.Offset.Y, precision: 2);

            // 1. Quick-add while scrolled to top -> new item lands at bottom (Priority sort) -> MUST scroll into view without stealing focus!
            quickInput.Focus();
            Assert.True(quickInput.IsFocused);
            quickInput.Text = "超屏新待办需要自动滚入视口";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            Assert.True(quickInput.IsFocused);
            var added = vm.Store.Todos.Single(t => t.Text == "超屏新待办需要自动滚入视口");
            if (prefersReducedMotion)
            {
                Assert.Equal(0, view.ActiveEnterAnimationCount);
                Assert.False(view.IsEnterTimerRunning);
            }
            else
            {
                Assert.Equal(1, view.ActiveEnterAnimationCount);
                clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.RevealDurationMs));
                view.StepEnterAnimation();
                Pump(window);
            }

            Assert.True(scroller.Offset.Y > 150.0, $"Expected Scroller.Offset.Y to scroll down, got {scroller.Offset.Y}");
            Assert.True(quickInput.IsFocused);

            var addedRow = RowOf(view, added.Id);
            var rowOrigin = addedRow.TranslatePoint(new Point(0, 0), scroller)!.Value;
            double rowBottom = rowOrigin.Y + addedRow.Bounds.Height;
            double viewportHeight = scroller.Viewport.Height > 0 ? scroller.Viewport.Height : scroller.Bounds.Height;
            double toastTop = toastBar.IsVisible && toastBar.TranslatePoint(new Point(0, 0), scroller) is { } tp
                ? tp.Y
                : viewportHeight;

            Assert.True(rowOrigin.Y >= 0.0, $"Expected new row top >= 0 in viewport, got {rowOrigin.Y}");
            Assert.True(rowBottom <= toastTop, $"Expected new row bottom ({rowBottom}) above ToastBar ({toastTop})");

            // 2. When the newly added item is ALREADY completely in the viewport, Scroller.Offset.Y must NOT jump.
            if (!prefersReducedMotion)
            {
                clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.TotalDurationMs));
                view.StepEnterAnimation();
                Pump(window);
            }

            vm.Query = vm.Query with { Sort = TodoSort.Newest };
            Pump(window);
            scroller.Offset = new Vector(0, 0);
            Pump(window);

            quickInput.Focus();
            quickInput.Text = "已在视口顶部的新项不应误滚";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            if (!prefersReducedMotion)
            {
                clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.RevealDurationMs));
                view.StepEnterAnimation();
                Pump(window);
            }
            Assert.Equal(0.0, scroller.Offset.Y, precision: 2);
            Assert.True(quickInput.IsFocused);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VisibleNewRowJustAboveToastDoesNotScrollWhileOccludedRowScrollsWithBreathingPadding(
        bool prefersReducedMotion)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("后续分类");
        var laterId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        for (int i = 0; i < 15; i++)
            await vm.AddAsync(new Todo($"seed-{i}", $"先前待办 {i}", 1000 + i));
        for (int i = 0; i < 15; i++)
            await vm.AddAsync(new Todo($"later-{i}", $"后续待办 {i}", 2000 + i) { List = laterId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(prefersReducedMotion) };
        var window = new Window { Content = view, Width = 1140, Height = 580 };
        window.Show();
        try
        {
            Pump(window);
            Assert.True(vm.IsGroupedByCategory);
            view.Notify("已添加待办");
            Pump(window);

            var scroller = view.FindControl<ScrollViewer>("Scroller")!;
            var toast = view.FindControl<Border>("ToastBar")!;
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            var lastDefault = RowOf(view, vm.OpenGroups.First().Items.Last().Id);
            double toastTop = toast.TranslatePoint(default, scroller)!.Value.Y;

            // 1. Position viewport so the next added row lands fully visible, 5 DIP above ToastBar (inside 14 DIP padding).
            double futureBottomVisible = lastDefault.TranslatePoint(default, scroller)!.Value.Y + 2 * lastDefault.Bounds.Height + 1;
            scroller.Offset = new Vector(0, futureBottomVisible - toastTop + 5);
            Pump(window);
            double beforeVisible = scroller.Offset.Y;
            Assert.True(beforeVisible > 0);

            quickInput.Focus();
            quickInput.Text = "完全可见距Toast5DIP不误滚";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            if (!prefersReducedMotion)
            {
                clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.TotalDurationMs));
                view.StepEnterAnimation();
                Pump(window);
            }

            var visibleRow = RowOf(view, vm.Open.Single(t => t.Text == "完全可见距Toast5DIP不误滚").Id);
            double visibleTopAtOldOffset = visibleRow.TranslatePoint(default, scroller)!.Value.Y + scroller.Offset.Y - beforeVisible;
            double visibleBottomAtOldOffset = visibleTopAtOldOffset + visibleRow.Bounds.Height;
            Assert.True(visibleTopAtOldOffset > 0);
            Assert.InRange(toastTop - visibleBottomAtOldOffset, 3, 7);
            Assert.Equal(beforeVisible, scroller.Offset.Y, precision: 2);
            Assert.True(quickInput.IsFocused);

            // 2. Position viewport so the next added row lands 6 DIP behind ToastBar -> MUST scroll into view with ~14 DIP breathing room.
            view.Notify("已添加待办");
            Pump(window);
            double futureBottomOccluded = visibleRow.TranslatePoint(default, scroller)!.Value.Y + 2 * visibleRow.Bounds.Height + 1;
            scroller.Offset = new Vector(0, scroller.Offset.Y + futureBottomOccluded - toastTop - 6);
            Pump(window);
            double beforeOccluded = scroller.Offset.Y;

            quickInput.Focus();
            quickInput.Text = "被Toast遮挡需要带留白滚入";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            if (!prefersReducedMotion)
            {
                clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.RevealDurationMs));
                view.StepEnterAnimation();
                Pump(window);
            }

            var occludedRow = RowOf(view, vm.Open.Single(t => t.Text == "被Toast遮挡需要带留白滚入").Id);
            double actualTop = occludedRow.TranslatePoint(default, scroller)!.Value.Y;
            double actualBottom = actualTop + occludedRow.Bounds.Height;
            Assert.True(scroller.Offset.Y > beforeOccluded + 10.0,
                $"Expected occluded row to scroll down, offset {beforeOccluded} -> {scroller.Offset.Y}");
            Assert.True(actualTop >= 0.0);
            Assert.InRange(toastTop - actualBottom, 12.0, 16.0);
            Assert.True(quickInput.IsFocused);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ConsecutiveQuickAddsKeepLatestRowAboveToastAsEarlierRowExpandsAndYieldToManualScroll()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("后续分类");
        var laterId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        for (int i = 0; i < 15; i++)
            await vm.AddAsync(new Todo($"seed-{i}", $"先前待办 {i}", 1000 + i));
        for (int i = 0; i < 15; i++)
            await vm.AddAsync(new Todo($"later-{i}", $"后续待办 {i}", 2000 + i) { List = laterId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 580 };
        window.Show();
        try
        {
            Pump(window);
            view.Notify("已添加待办");
            Pump(window);

            var scroller = view.FindControl<ScrollViewer>("Scroller")!;
            var toast = view.FindControl<Border>("ToastBar")!;
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            var seed = RowOf(view, vm.OpenGroups.First().Items.Last().Id);
            double firstRevealHeight = Math.Round(seed.Bounds.Height * TodoEnterAnimationCoordinator.Evaluate(45).ExpandProgress);
            double futureBottom = seed.TranslatePoint(default, scroller)!.Value.Y + 2 * seed.Bounds.Height + 2 + firstRevealHeight;
            double toastTop = toast.TranslatePoint(default, scroller)!.Value.Y;
            scroller.Offset = new Vector(0, futureBottom - toastTop + 25);
            Pump(window);
            double before = scroller.Offset.Y;
            Assert.True(before > 0);

            // 1. Add first row, advance 45ms, then add second row.
            quickInput.Focus();
            quickInput.Text = "连续录入第一条";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);
            Assert.True(quickInput.IsFocused);

            clock.Advance(TimeSpan.FromMilliseconds(45));
            view.StepEnterAnimation();
            Pump(window);

            quickInput.Text = "连续录入第二条";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            Assert.Equal(2, view.ActiveEnterAnimationCount);
            Assert.Equal(before, scroller.Offset.Y, precision: 2);
            Assert.True(quickInput.IsFocused);

            var latest = RowOf(view, vm.Open.Single(t => t.Text == "连续录入第二条").Id);
            var latestHost = Assert.IsType<EnterClipDecorator>(latest.GetVisualParent());
            double projectedBottom = latestHost.TranslatePoint(default, scroller)!.Value.Y + latestHost.NaturalHeight;
            Assert.InRange(toastTop - projectedBottom, 15, 35);

            // Advance across expansion frames until both rows finish expanding (45ms + 280ms = 325ms).
            foreach (int stepMs in new[] { 70, 70, 70, 70 })
            {
                clock.Advance(TimeSpan.FromMilliseconds(stepMs));
                view.StepEnterAnimation();
                Pump(window);

                double currentBottom = latest.TranslatePoint(default, scroller)!.Value.Y + latest.Bounds.Height;
                Assert.True(currentBottom <= toastTop,
                    $"Expected latest row bottom ({currentBottom}) <= ToastBar top ({toastTop}) during expansion.");
                Assert.True(quickInput.IsFocused);
            }

            double finalBottom = latest.TranslatePoint(default, scroller)!.Value.Y + latest.Bounds.Height;
            Assert.True(finalBottom <= toastTop,
                $"Latest row ends at {finalBottom}, ToastBar starts at {toastTop}, offset {before} -> {scroller.Offset.Y}.");
            Assert.True(scroller.Offset.Y > before,
                $"Expected viewport to scroll down once earlier row pushed latest row past ToastBar, offset stayed {scroller.Offset.Y}.");
            Assert.True(quickInput.IsFocused);

            // Wait for animations to finish cleanly.
            clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.TotalDurationMs));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);

            // 2. Verify manual user scroll immediately yields auto-scroll during consecutive expansion.
            view.Notify("已添加待办");
            Pump(window);
            var anchor = RowOf(view, vm.OpenGroups.First().Items.Last().Id);
            double nextFutureBottom = anchor.TranslatePoint(default, scroller)!.Value.Y + 2 * anchor.Bounds.Height + 2 + firstRevealHeight;
            scroller.Offset = new Vector(0, scroller.Offset.Y + nextFutureBottom - toastTop + 25);
            Pump(window);

            quickInput.Focus();
            quickInput.Text = "让权测试第一条";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            clock.Advance(TimeSpan.FromMilliseconds(45));
            view.StepEnterAnimation();
            Pump(window);

            quickInput.Text = "让权测试第二条";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            // User scrolls manually away while rows are still expanding.
            double manualOffset = 120.0;
            scroller.Offset = new Vector(0, manualOffset);
            Pump(window);

            clock.Advance(TimeSpan.FromMilliseconds(280));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(manualOffset, scroller.Offset.Y, precision: 2);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupedModeAutoExpandsCollapsedTargetCategoryAndAnimatesNewTodo()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("产品研发");
        var devId = vm.CurrentList;
        await vm.CreateListAsync("团队协作");
        var teamId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("def-1", "收件箱基线", 1000));
        await vm.AddAsync(new Todo("dev-1", "研发基线", 1100) { List = devId });
        await vm.AddAsync(new Todo("team-1", "协作基线", 1200) { List = teamId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            Assert.True(vm.IsGroupedByCategory);

            // Collapse both default and dev groups.
            var defaultKey = TodoGroupSection.CategoryGroupKey("default");
            var devKey = TodoGroupSection.CategoryGroupKey(devId);
            vm.ToggleGroupCollapsed(defaultKey);
            vm.ToggleGroupCollapsed(devKey);
            Pump(window);
            Assert.True(vm.IsGroupCollapsed(defaultKey));
            Assert.True(vm.IsGroupCollapsed(devKey));

            // 1. Quick-add (lands in default group) MUST auto-expand default group and animate!
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "唤醒折叠默认组的新待办";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            Assert.False(vm.IsGroupCollapsed(defaultKey));
            Assert.True(vm.IsGroupCollapsed(devKey)); // unrelated collapsed group stays collapsed
            var addedDefault = vm.Store.Todos.Single(t => t.Text == "唤醒折叠默认组的新待办");
            Assert.Equal(1, view.ActiveEnterAnimationCount);
            Assert.True(view.IsEnterAnimationActive(addedDefault.Id));
            Assert.NotNull(EnterHostOf(RowOf(view, addedDefault.Id)));

            // 2. Full-form Edit(null) targeting collapsed "产品研发" group MUST auto-expand it while keeping default row animating!
            clock.Advance(TimeSpan.FromMilliseconds(140));
            view.StepEnterAnimation();
            Pump(window);

            Click(window, view.FindControl<Button>("AddButton")!);
            var editor = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Editor");
            editor.Text = "唤醒折叠研发组的新待办";
            var listCombo = view.GetVisualDescendants().OfType<ComboBox>()
                .First(c => c.ItemsSource is string[] arr && arr.Contains("产品研发"));
            listCombo.SelectedIndex = Array.IndexOf((string[])listCombo.ItemsSource!, "产品研发");
            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await view.DrainAsync();
            Pump(window);

            Assert.False(vm.IsGroupCollapsed(devKey));
            var addedDev = vm.Store.Todos.Single(t => t.Text == "唤醒折叠研发组的新待办");
            Assert.Equal(2, view.ActiveEnterAnimationCount);
            Assert.True(view.IsEnterAnimationActive(addedDefault.Id));
            Assert.True(view.IsEnterAnimationActive(addedDev.Id));
            var devRow = RowOf(view, addedDev.Id);
            Assert.NotNull(EnterHostOf(devRow));

            // Advance to completion -> both settle cleanly inside grouped mode.
            clock.Advance(TimeSpan.FromMilliseconds(TodoEnterAnimationCoordinator.TotalDurationMs));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
            Assert.Null(devRow.RenderTransform);
            Assert.Equal(1.0, devRow.Opacity, precision: 3);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CompletingEnteringRowByCheckboxOrRightSlashRestoresFullHeightBeforeSliceCapture()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("ref-measure", "第一行基线参考\n第二行正文用于对照满高度", 1000));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            double referenceFullHeight = RowOf(view, "ref-measure").Bounds.Height;
            Assert.True(referenceFullHeight > 50.0, $"Expected multi-line reference height > 50, got {referenceFullHeight}");

            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;

            // 1. Complete entering row mid-reveal (t = 70ms) via CHECKBOX click.
            quickInput.Focus();
            quickInput.Text = "入场中勾选斜切\n第二行正文验证捕获前还原满高度";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var todo1 = vm.Store.Todos.Single(t => t.Text.StartsWith("入场中勾选斜切", StringComparison.Ordinal));
            clock.Advance(TimeSpan.FromMilliseconds(70));
            view.StepEnterAnimation();
            Pump(window);

            var row1 = RowOf(view, todo1.Id);
            var host1 = EnterHostOf(row1)!;
            double clippedHeight1 = host1.Bounds.Height;
            Assert.True(clippedHeight1 > 16.0 && clippedHeight1 < referenceFullHeight - 12.0,
                $"Expected mid-reveal clipped height < natural height: clipped={clippedHeight1}, ref={referenceFullHeight}");
            Assert.True(row1.Opacity < 0.75);
            var glowBefore1 = Assert.IsAssignableFrom<ISolidColorBrush>(row1.Background);
            Assert.True(glowBefore1.Opacity > 0.05);

            var check1 = row1.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, check1);
            await view.DrainAsync();
            Pump(window);

            Assert.True(vm.Store.Todos.Single(t => t.Id == todo1.Id).Done);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
            Assert.Equal(1, view.ActiveSliceCount);

            var slice1 = Assert.Single(view.ActiveSlices);
            Assert.Equal(todo1.Id, slice1.TodoId);
            Assert.True(slice1.Bounds.Height >= referenceFullHeight - 2.0,
                $"Expected slice captured full natural height (~{referenceFullHeight}), got {slice1.Bounds.Height} (clipped was {clippedHeight1})");
            Assert.Null(row1.RenderTransform);
            Assert.Equal(1.0, row1.Opacity, precision: 3);
            Assert.True(double.IsNaN(host1.Height));
            Assert.NotSame(glowBefore1, row1.Background);
            Assert.True(row1.Background == null || Equals(row1.Background, Brushes.Transparent));

            clock.Advance(TimeSpan.FromMilliseconds(SliceAnimationEngine.TotalDurationMs + 20));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);

            // 2. Complete entering row mid-reveal (t = 100ms) via RIGHT-DRAG SLASH.
            quickInput.Focus();
            quickInput.Text = "入场中右键横划斜切\n第二行正文验证右键划斩捕获满高度";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var todo2 = vm.Store.Todos.Single(t => t.Text.StartsWith("入场中右键横划斜切", StringComparison.Ordinal));
            clock.Advance(TimeSpan.FromMilliseconds(100));
            view.StepEnterAnimation();
            Pump(window);

            var row2 = RowOf(view, todo2.Id);
            var host2 = EnterHostOf(row2)!;
            double clippedHeight2 = host2.Bounds.Height;
            Assert.True(clippedHeight2 > 18.0 && clippedHeight2 < referenceFullHeight - 6.0,
                $"Expected mid-reveal clipped height < natural height: clipped={clippedHeight2}, ref={referenceFullHeight}");

            var slashLeft = host2.TranslatePoint(new Point(40, clippedHeight2 * 0.5), window)!.Value;
            var slashRight = host2.TranslatePoint(new Point(260, clippedHeight2 * 0.5), window)!.Value;
            window.MouseDown(slashLeft, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(slashRight, RawInputModifiers.RightMouseButton);
            window.MouseUp(slashRight, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);

            Assert.True(vm.Store.Todos.Single(t => t.Id == todo2.Id).Done);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
            Assert.Equal(1, view.ActiveSliceCount);

            var slice2 = Assert.Single(view.ActiveSlices);
            Assert.Equal(todo2.Id, slice2.TodoId);
            Assert.True(slice2.Bounds.Height >= referenceFullHeight - 2.0,
                $"Expected right-slash slice captured full natural height (~{referenceFullHeight}), got {slice2.Bounds.Height}");

            clock.Advance(TimeSpan.FromMilliseconds(SliceAnimationEngine.TotalDurationMs + 20));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ExpiringSliceCleanupDoesNotOverwriteOpacityOfDifferentEnteringRow()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("seed", "待完成旧项", 1000));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var check = RowOf(view, "seed").GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, check);
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(1, view.ActiveSliceCount);

            clock.Advance(TimeSpan.FromMilliseconds(340));
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "正在淡入的新待办";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var enteringId = vm.Open.Single().Id;
            var entering = RowOf(view, enteringId);

            // Advance 101ms: old slice expires (441ms > 440ms), new row is mid-fade-in at 101ms.
            clock.Advance(TimeSpan.FromMilliseconds(101));
            view.StepEnterAnimation();
            double inv = 1.0 - (101.0 / 280.0);
            double expectedOpacity = 1.0 - inv * inv * inv;
            Assert.Equal(expectedOpacity, entering.Opacity, precision: 4);

            view.StepSliceAnimations();

            Assert.Equal(0, view.ActiveSliceCount);
            Assert.True(view.IsEnterAnimationActive(enteringId));
            Assert.Equal(expectedOpacity, entering.Opacity, precision: 4);

            // Entering row finishes normally at 680ms.
            clock.Advance(TimeSpan.FromMilliseconds(579));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
            Assert.Equal(1.0, entering.Opacity, precision: 4);
            Assert.Null(entering.RenderTransform);
        }
        finally { window.Close(); }
    }

    private sealed class SteppingBoundaryClock : TimeProvider
    {
        private long currentTicks;
        private long? nextReadTicks;
        public int TimestampReads { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);

        public override long GetTimestamp()
        {
            TimestampReads++;
            long value = currentTicks;
            if (nextReadTicks is { } next)
            {
                currentTicks = next;
                nextReadTicks = null;
            }
            return value;
        }

        public void ResetReadCount() => TimestampReads = 0;

        public void ArmCrossEndOnSecondRead()
        {
            currentTicks = TimeSpan.FromMilliseconds(679.99).Ticks;
            nextReadTicks = TimeSpan.FromMilliseconds(680.0).Ticks;
            TimestampReads = 0;
        }
    }

    [AvaloniaFact]
    public async Task SingleTickClockBoundaryAt680MsReadsClockOnceAndNeverStrandsTransform()
    {
        var clock = new SteppingBoundaryClock();
        var vm = new MainViewModel(paths, clock);
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "单帧统一取时边界校验";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var row = RowOf(view, vm.Open.Single().Id);
            Assert.NotNull(row.RenderTransform);

            // First read returns 679.99ms; a second read within the same tick would cross 680ms.
            clock.ArmCrossEndOnSecondRead();
            view.StepEnterAnimation();

            Assert.Equal(1, clock.TimestampReads);
            Assert.Equal(1, view.ActiveEnterAnimationCount);
            Assert.True(view.IsEnterTimerRunning);
            Assert.NotNull(row.RenderTransform);

            // Next tick reads 680ms once and cleanly removes binding, transform, and stops timer.
            clock.ResetReadCount();
            view.StepEnterAnimation();
            int readsOnSecondTick = clock.TimestampReads;
            Pump(window);

            Assert.Equal(1, readsOnSecondTick);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
            Assert.Null(row.RenderTransform);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RevealReaching280MsImmediatelyReleasesClipAndAutoHeightEvenAfter278MsSample()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = "278ms到280ms收尾释放圆角裁剪";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);

            var host = Assert.IsType<EnterClipDecorator>(RowOf(view, vm.Open.Single().Id).GetVisualParent());

            clock.Advance(TimeSpan.FromMilliseconds(278));
            view.StepEnterAnimation();
            Pump(window);
            Assert.NotNull(host.Clip);

            clock.Advance(TimeSpan.FromMilliseconds(2));
            view.StepEnterAnimation();
            Pump(window);
            Assert.Null(host.Clip);
            Assert.True(double.IsNaN(host.Height));
            Assert.Equal(1.0, host.ExpandProgress);

            // Relayout during remaining glow phase and after 680ms must keep clip cleared.
            window.Width += 30;
            Pump(window);
            Assert.Null(host.Clip);

            clock.Advance(TimeSpan.FromMilliseconds(400));
            view.StepEnterAnimation();
            Pump(window);
            Assert.False(view.IsEnterTimerRunning);
            Assert.Null(host.Clip);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ViewCategorySortGroupingCollapseThemeDrawerAndDetachAllCancelEnterAnimationAndStopTimer()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("产品研发");
        var devId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);
        await vm.AddAsync(new Todo("dev-seed", "研发已有项", 1000) { List = devId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();

        async Task TriggerEnterAsync(string label)
        {
            var quickInput = view.FindControl<TextBox>("QuickAddInput")!;
            quickInput.Focus();
            quickInput.Text = label;
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(1, view.ActiveEnterAnimationCount);
            Assert.True(view.IsEnterTimerRunning);
        }

        void AssertStopped()
        {
            Pump(window);
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
        }

        try
        {
            Pump(window);

            // 1. Switch SmartView
            await TriggerEnterAsync("生命周期-切视图");
            vm.SelectSmartView(SmartView.NeedsYou);
            AssertStopped();
            vm.SelectSmartView(SmartView.All);
            Pump(window);

            // 2. Switch Category
            await TriggerEnterAsync("生命周期-切分类");
            vm.SelectList(devId);
            AssertStopped();
            vm.SelectSmartView(SmartView.All);
            Pump(window);

            // 3. Change Sort
            await TriggerEnterAsync("生命周期-切排序");
            vm.Query = vm.Query with { Sort = TodoSort.Newest };
            AssertStopped();

            // 4. Toggle GroupByCategory
            await TriggerEnterAsync("生命周期-切分组");
            await vm.ToggleGroupByCategoryAsync();
            AssertStopped();
            await vm.ToggleGroupByCategoryAsync();
            Pump(window);

            // 5. Manually collapse the group containing the entering row
            await TriggerEnterAsync("生命周期-折叠组");
            vm.ToggleGroupCollapsed(TodoGroupSection.CategoryGroupKey("default"));
            AssertStopped();
            vm.ExpandGroup(TodoGroupSection.CategoryGroupKey("default"));
            Pump(window);

            // 6. Switch theme
            await TriggerEnterAsync("生命周期-切主题");
            await view.ToggleThemeAsync();
            AssertStopped();

            // 7. Switch to Drawer mode
            await TriggerEnterAsync("生命周期-切抽屉");
            drawer.ShowDrawer();
            AssertStopped();
            drawer.ShowDesktop();
            Pump(window);

            // 8. Visual tree detach (window close) cancels and stops timer
            await TriggerEnterAsync("生命周期-卸载");
            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);

            // 9. Explicit Detach() is safe and idempotent
            view.Detach();
            Assert.Equal(0, view.ActiveEnterAnimationCount);
            Assert.False(view.IsEnterTimerRunning);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CaptureEnterKeyframesExportsThreeDistinctPngsWithoutModifyingSourceStore()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("用于验证入场动效关键帧导出的隔离待办");
        var originalStore = await File.ReadAllTextAsync(paths.StoreFile);
        var outDir = Path.Combine(paths.Directory, "enter-keyframes");

        Capture.RenderEnterKeyframes(vm, outDir);

        Assert.Equal(Capture.EnterKeyframeFiles.Count, Directory.GetFiles(outDir, "*.png").Length);
        var hashes = Capture.EnterKeyframeFiles
            .Select(name => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(outDir, name)))))
            .ToList();
        Assert.Equal(Capture.EnterKeyframeFiles.Count, hashes.Distinct().Count());
        Assert.Equal(originalStore, await File.ReadAllTextAsync(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));

        var parsed = LaunchOptions.Parse(["--data-dir", paths.Directory, "--capture-dir", outDir, "--capture-enter-keyframes"]);
        Assert.True(parsed.CaptureEnterKeyframes);
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--capture-enter-keyframes", "--data-dir", paths.Directory]));
    }
}
