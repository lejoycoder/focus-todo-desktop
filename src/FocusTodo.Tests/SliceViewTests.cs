using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Desktop;
using FocusTodo.Desktop.Platform;
using FocusTodo.Desktop.Views;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class SliceViewTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-slice-ui-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);

    private sealed class CountingSoundBackend : ISliceSoundBackend
    {
        private int count;
        public int Count => Volatile.Read(ref count);
        public TaskCompletionSource Played { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetSignal() => Played = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool TryPlay(ReadOnlyMemory<byte> wavBuffer)
        {
            Interlocked.Increment(ref count);
            Played.TrySetResult();
            return true;
        }

        public void Dispose() { }
    }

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

    [AvaloniaFact]
    public async Task CheckboxCompletionPersistsStoreImmediatelyWhileSlicePlaysAndReopenSkipsEffects()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "第一条待办", 1000));
        await vm.AddAsync(new Todo("t2", "第二条待办", 2000));

        var soundBackend = new CountingSoundBackend();
        using var soundController = new SliceSoundController(soundBackend, ownsBackend: false);
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();

        var view = new MainView(vm, drawer)
        {
            MotionPreference = new FixedMotionPreference(false),
            SoundPlayer = soundController
        };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var firstCheck = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "Complete");

            Click(window, firstCheck);
            await view.DrainAsync();
            Pump(window);

            // Store persisted immediately on disk even while animation is mid-flight!
            var persisted = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.True(persisted.Todos.Single(t => t.Id == "t1").Done);
            Assert.Equal(1, view.ActiveSliceCount);
            await soundBackend.Played.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, soundBackend.Count);

            // Advance past total slice duration -> slice automatically reclaimed.
            clock.Advance(TimeSpan.FromMilliseconds(SliceAnimationEngine.TotalDurationMs + 20));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);

            // Reopening a completed todo must NOT trigger slice animation or sound.
            vm.ShowCompleted = true;
            Pump(window);
            var doneCard = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == "t1");
            var doneCheck = doneCard.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");

            Click(window, doneCheck);
            await view.DrainAsync();
            Pump(window);

            var reopened = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.False(reopened.Todos.Single(t => t.Id == "t1").Done);
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.True(soundController.WaitUntilIdle(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, soundBackend.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RightDragCompletesOnlyFirstRowAndUndoRestoresItDuringAnimation()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("r1", "斩断第一行", 1000));
        await vm.AddAsync(new Todo("r2", "斩断第二行", 2000));
        await vm.AddAsync(new Todo("r3", "保留第三行", 3000));
        await vm.AddAsync(new Todo("done1", "已完成不误触", 4000) { Done = true, DoneAt = 5000 });
        vm.ShowCompleted = true;

        var soundBackend = new CountingSoundBackend();
        using var soundController = new SliceSoundController(soundBackend, ownsBackend: false);
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();

        var view = new MainView(vm, drawer)
        {
            MotionPreference = new FixedMotionPreference(false),
            SoundPlayer = soundController
        };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            Border RowOf(string id) => view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == id);

            var r1 = RowOf("r1");
            var r2 = RowOf("r2");
            var r3 = RowOf("r3");
            var doneRow = RowOf("done1");

            // 1. Short right-click on r3 (< 42px) must NOT complete it.
            var r3Center = r3.TranslatePoint(new Point(r3.Bounds.Width * 0.5, r3.Bounds.Height * 0.5), window)!.Value;
            window.MouseDown(r3Center, MouseButton.Right);
            window.MouseMove(new Point(r3Center.X + 6, r3Center.Y + 2), RawInputModifiers.RightMouseButton);
            window.MouseUp(new Point(r3Center.X + 6, r3Center.Y + 2), MouseButton.Right);
            await view.DrainAsync();
            Pump(window);
            var more = r3.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Assert.True(more.Flyout!.IsOpen);
            more.Flyout.Hide();
            Pump(window);
            Assert.False(vm.Store.Todos.Single(t => t.Id == "r3").Done);
            Assert.Equal(0, view.ActiveSliceCount);

            // 2. Right-drag across already-completed row must NOT trigger anything.
            var doneLeft = doneRow.TranslatePoint(new Point(40, doneRow.Bounds.Height * 0.5), window)!.Value;
            var doneRight = doneRow.TranslatePoint(new Point(240, doneRow.Bounds.Height * 0.5), window)!.Value;
            window.MouseDown(doneLeft, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(doneRight, RawInputModifiers.RightMouseButton);
            window.MouseUp(doneRight, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);

            // 3. Single continuous diagonal right-drag slicing across r1 and r2
            var startPt = r1.TranslatePoint(new Point(80, 4), window)!.Value;
            var midPt = r1.TranslatePoint(new Point(220, r1.Bounds.Height - 4), window)!.Value;
            var endPt = r2.TranslatePoint(new Point(360, r2.Bounds.Height - 4), window)!.Value;

            window.MouseDown(startPt, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(midPt, RawInputModifiers.RightMouseButton);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(endPt, RawInputModifiers.RightMouseButton);
            window.MouseUp(endPt, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);

            var persisted = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.True(persisted.Todos.Single(t => t.Id == "r1").Done);
            Assert.False(persisted.Todos.Single(t => t.Id == "r2").Done);
            Assert.False(persisted.Todos.Single(t => t.Id == "r3").Done);
            Assert.Equal(1, view.ActiveSliceCount);
            await soundBackend.Played.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, soundBackend.Count);
            var undo = view.FindControl<Button>("Undo")!;
            Assert.True(undo.IsEffectivelyVisible);
            Click(window, undo);
            await view.DrainAsync();
            Pump(window);
            Assert.False((await new FocusTodoStoreRepository(paths).ReadAsync()).Todos.Single(t => t.Id == "r1").Done);
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.True(RowOf("r1").IsHitTestVisible);

            // External file refresh completing r3 must NEVER trigger slice effects.
            clock.Advance(TimeSpan.FromMilliseconds(SliceAnimationEngine.TotalDurationMs + 50));
            view.StepSliceAnimations();
            Assert.Equal(0, view.ActiveSliceCount);
            var repo = new FocusTodoStoreRepository(paths);
            var snap = await repo.ReadAsync();
            await repo.SaveAsync(snap, snap with
            {
                Todos = snap.Todos.Select(t => t.Id == "r3" ? t.WithDone(true, 9999) : t).ToList()
            });
            await vm.RefreshAsync();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, true, false, 0, 1)]  // Anim off, Sound on, No reduced motion
    [InlineData(true, false, false, 1, 0)]  // Anim on, Sound off, No reduced motion
    [InlineData(true, true, true, 0, 1)]    // System reduced motion skips visual slice, keeps independent sound
    public async Task SettingsAndSystemReducedMotionIndependentlyGateAnimationAndSound(
        bool animEnabled,
        bool soundEnabled,
        bool prefersReducedMotion,
        int expectedActiveSlices,
        int expectedSoundCount)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.SaveSettingsAsync(vm.Settings with
        {
            CompleteSliceAnimationEnabled = animEnabled,
            CompleteSliceSoundEnabled = soundEnabled
        });
        await vm.AddAsync(new Todo("t1", "门控测试", 1000));

        var soundBackend = new CountingSoundBackend();
        using var soundController = new SliceSoundController(soundBackend, ownsBackend: false);
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();

        var view = new MainView(vm, drawer)
        {
            MotionPreference = new FixedMotionPreference(prefersReducedMotion),
            SoundPlayer = soundController
        };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var check = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, check);
            await view.DrainAsync();
            Pump(window);

            Assert.True(vm.Store.Todos.Single().Done);
            Assert.Equal(expectedActiveSlices, view.ActiveSliceCount);
            Assert.True(soundController.WaitUntilIdle(TimeSpan.FromSeconds(2)));
            Assert.Equal(expectedSoundCount, soundBackend.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SettingsDialogPersistsSliceAnimationAndSoundTogglesWithoutTouchingStore()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        using var drawer = new DrawerStateMachine(TimeProvider.System);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer);
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            view.ShowSettings();
            Pump(window);

            T Named<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
            var animSwitch = Named<ToggleSwitch>("CompleteSliceAnimation");
            var soundSwitch = Named<ToggleSwitch>("CompleteSliceSound");
            Assert.True(animSwitch.IsChecked);
            Assert.True(soundSwitch.IsChecked);

            animSwitch.IsChecked = false;
            soundSwitch.IsChecked = false;
            Pump(window);

            Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "保存")));
            await view.DrainAsync();

            var saved = await new DesktopSettingsStore(paths).ReadAsync();
            Assert.False(saved.CompleteSliceAnimationEnabled);
            Assert.False(saved.CompleteSliceSoundEnabled);
            Assert.False(File.Exists(paths.StoreFile));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ViewSwitchAndDrawerSwitchSafelyCancelActiveSlices()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "视图切换清理测试", 1000));
        await vm.AddAsync(new Todo("t2", "抽屉切换清理测试", 2000));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var firstCheck = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "Complete");
            Click(window, firstCheck);
            await view.DrainAsync();
            Assert.Equal(1, view.ActiveSliceCount);

            // Switching SmartView cancels active slices safely.
            vm.SelectSmartView(SmartView.NeedsYou);
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);

            // Switch back, trigger second slice, then switch to Drawer mode -> cancels safely.
            vm.SelectSmartView(SmartView.All);
            Pump(window);
            var nextCheck = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "Complete");
            Click(window, nextCheck);
            await view.DrainAsync();
            Assert.Equal(1, view.ActiveSliceCount);

            drawer.ShowDrawer();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LeftClickActionsAndTodayDoneViewAreUnaffectedByRightSlashHandler()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("open1", "左键交互保持完好", 1000));
        await vm.AddAsync(new Todo("doneToday", "今天已完成项", 2000)
            .WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);

            // Left-drag across open row must NOT trigger slice completion.
            var openRow = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "open1");
            var leftPt = openRow.TranslatePoint(new Point(40, openRow.Bounds.Height * 0.5), window)!.Value;
            var rightPt = openRow.TranslatePoint(new Point(220, openRow.Bounds.Height * 0.5), window)!.Value;
            window.MouseDown(leftPt, MouseButton.Left);
            window.MouseMove(rightPt, RawInputModifiers.LeftMouseButton);
            window.MouseUp(rightPt, MouseButton.Left);
            await view.DrainAsync();
            Assert.False(vm.Store.Todos.Single(t => t.Id == "open1").Done);
            Assert.Equal(0, view.ActiveSliceCount);

            // Inline More button still opens flyout cleanly.
            var more = openRow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "More");
            Click(window, more);
            Assert.True(more.Flyout!.IsOpen);
            more.Flyout.Hide();
            Pump(window);

            // Switching to TodayDone view and right-dragging over completed items must NOT trigger slices.
            vm.SelectSmartView(SmartView.TodayDone);
            Pump(window);
            var todayRow = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "doneToday");
            var tLeft = todayRow.TranslatePoint(new Point(40, todayRow.Bounds.Height * 0.5), window)!.Value;
            var tRight = todayRow.TranslatePoint(new Point(240, todayRow.Bounds.Height * 0.5), window)!.Value;
            window.MouseDown(tLeft, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(tRight, RawInputModifiers.RightMouseButton);
            window.MouseUp(tRight, MouseButton.Right);
            await view.DrainAsync();
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.True(vm.Store.Todos.Single(t => t.Id == "doneToday").Done);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CaptureSliceKeyframesExportsAllNineDistinctPngsWithoutModifyingSourceStore()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("用于验证离屏关键帧导出的源待办");
        var originalStore = await File.ReadAllTextAsync(paths.StoreFile);
        var outDir = Path.Combine(paths.Directory, "slice-keyframes");

        Capture.RenderSliceKeyframes(vm, outDir);

        Assert.Equal(Capture.SliceKeyframeFiles.Count, Directory.GetFiles(outDir, "*.png").Length);
        var hashes = Capture.SliceKeyframeFiles
            .Select(name => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(outDir, name)))))
            .ToList();
        Assert.Equal(Capture.SliceKeyframeFiles.Count, hashes.Distinct().Count());
        Assert.Equal(originalStore, await File.ReadAllTextAsync(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));
    }

    [AvaloniaFact]
    public async Task RightDragOutsideScrollViewportDoesNotCompleteClippedHiddenRows()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        for (int i = 0; i < 16; i++)
            await vm.AddAsync(new Todo($"s{i}", $"滚动视口裁剪待办 {i}", 1000 + i * 100));

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 580 };
        window.Show();
        try
        {
            Pump(window);
            var scroller = view.FindControl<ScrollViewer>("Scroller")!;
            var overlay = view.FindControl<SliceOverlayControl>("SliceOverlay")!;
            Assert.True(scroller.ScrollBarMaximum.Y >= 150, $"Expected scrollable list, maxY={scroller.ScrollBarMaximum.Y}");

            scroller.Offset = new Vector(0, 140);
            Pump(window);

            List<(Border Card, Todo Todo, Point Origin)> SnapshotRows() =>
                view.FindControl<StackPanel>("Cards")!
                    .GetVisualDescendants().OfType<Border>()
                    .Where(b => b.Tag is Todo)
                    .Select(b => (Card: b, Todo: (Todo)b.Tag!, Origin: b.TranslatePoint(new Point(0, 0), overlay)!.Value))
                    .ToList();

            var rows = SnapshotRows();
            var hiddenAbove = rows.First(r => r.Origin.Y + r.Card.Bounds.Height <= -2);
            var visible = rows.First(r => r.Origin.Y >= 20 && r.Origin.Y + r.Card.Bounds.Height <= overlay.Bounds.Height - 20);

            // 1. Start inside a visible row, drag up out of the list viewport into the toolbar directly over hiddenAbove,
            // swipe horizontally across hiddenAbove's off-viewport coordinates, and release.
            var startWin = visible.Card.TranslatePoint(new Point(40, visible.Card.Bounds.Height * 0.5), window)!.Value;
            var aboveLeftWin = hiddenAbove.Card.TranslatePoint(new Point(40, hiddenAbove.Card.Bounds.Height * 0.5), window)!.Value;
            var aboveRightWin = hiddenAbove.Card.TranslatePoint(new Point(320, hiddenAbove.Card.Bounds.Height * 0.5), window)!.Value;

            window.MouseDown(startWin, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(aboveLeftWin, RawInputModifiers.RightMouseButton);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(aboveRightWin, RawInputModifiers.RightMouseButton);
            window.MouseUp(aboveRightWin, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);

            // 2. Also drag below the viewport over a row scrolled completely below the viewport.
            rows = SnapshotRows();
            var hiddenBelow = rows.First(r => r.Origin.Y >= overlay.Bounds.Height + 2);
            var visibleBottom = rows.Last(r => r.Origin.Y >= 20 && r.Origin.Y + r.Card.Bounds.Height <= overlay.Bounds.Height - 20);
            var startBelowWin = visibleBottom.Card.TranslatePoint(new Point(40, visibleBottom.Card.Bounds.Height * 0.5), window)!.Value;
            var belowLeftWin = hiddenBelow.Card.TranslatePoint(new Point(40, hiddenBelow.Card.Bounds.Height * 0.5), window)!.Value;
            var belowRightWin = hiddenBelow.Card.TranslatePoint(new Point(320, hiddenBelow.Card.Bounds.Height * 0.5), window)!.Value;

            window.MouseDown(startBelowWin, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(belowLeftWin, RawInputModifiers.RightMouseButton);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(belowRightWin, RawInputModifiers.RightMouseButton);
            window.MouseUp(belowRightWin, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);

            var persisted = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.False(persisted.Todos.Single(t => t.Id == hiddenAbove.Todo.Id).Done);
            Assert.False(persisted.Todos.Single(t => t.Id == hiddenBelow.Todo.Id).Done);

            // 3. Position a row partially clipped at the top edge: swiping over its clipped top must not hit,
            // while swiping over its visible bottom portion completes it.
            rows = SnapshotRows();
            var targetRow = rows.First(r => !r.Todo.Done && r.Origin.Y > 40);
            scroller.Offset = new Vector(0, scroller.Offset.Y + targetRow.Origin.Y + targetRow.Card.Bounds.Height * 0.45);
            Pump(window);

            var partial = SnapshotRows().Single(r => r.Todo.Id == targetRow.Todo.Id);
            Assert.True(partial.Origin.Y < -4 && partial.Origin.Y + partial.Card.Bounds.Height > 12);

            double visibleY = (-partial.Origin.Y) + (partial.Origin.Y + partial.Card.Bounds.Height) * 0.5;
            var startInViewport = partial.Card.TranslatePoint(new Point(10, visibleY), window)!.Value;
            var clippedLeft = partial.Card.TranslatePoint(new Point(60, 4), window)!.Value;
            var clippedRight = partial.Card.TranslatePoint(new Point(240, 4), window)!.Value;
            window.MouseDown(startInViewport, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(clippedLeft, RawInputModifiers.RightMouseButton);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(clippedRight, RawInputModifiers.RightMouseButton);
            window.MouseUp(clippedRight, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);
            persisted = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.False(persisted.Todos.Single(t => t.Id == partial.Todo.Id).Done);

            var partLeft = partial.Card.TranslatePoint(new Point(60, visibleY), window)!.Value;
            var partRight = partial.Card.TranslatePoint(new Point(240, visibleY), window)!.Value;
            window.MouseDown(partLeft, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(partRight, RawInputModifiers.RightMouseButton);
            window.MouseUp(partRight, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);
            persisted = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.True(persisted.Todos.Single(t => t.Id == partial.Todo.Id).Done);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ReopeningTodoMidSliceAnimationCancelsStaleSliceAndKeepsRowVisibleAndClickable()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("t1", "动画期间重开待办一", 1000));
        await vm.AddAsync(new Todo("t2", "并发切片待办二", 2000));
        vm.ShowCompleted = true;

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            Border RowOf(string id) => view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == id);
            CheckBox CheckOf(string id) => RowOf(id)
                .GetVisualDescendants().OfType<CheckBox>()
                .Single(c => c.Name == "Complete");

            // 1. Complete t1 and t2 concurrently so both have live slices.
            Click(window, CheckOf("t1"));
            await view.DrainAsync();
            Pump(window);
            clock.Advance(TimeSpan.FromMilliseconds(40));
            Click(window, CheckOf("t2"));
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(2, view.ActiveSliceCount);

            // 2. At 100ms (mid-animation), reopen t1 from the expanded completed section.
            clock.Advance(TimeSpan.FromMilliseconds(60));
            view.StepSliceAnimations();
            Pump(window);
            Click(window, CheckOf("t1"));
            await view.DrainAsync();
            Pump(window);

            Assert.False(vm.Store.Todos.Single(t => t.Id == "t1").Done);
            Assert.Equal(1, view.ActiveSliceCount); // t1 cancelled; t2 still animating
            var reopenedRow = RowOf("t1");
            Assert.Equal(1.0, reopenedRow.Opacity, precision: 3);
            Assert.True(reopenedRow.IsHitTestVisible);

            // 3. Advance past 550ms until t2 finishes: t1 must stay visible and clickable.
            clock.Advance(TimeSpan.FromMilliseconds(500));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
            reopenedRow = RowOf("t1");
            Assert.Equal(1.0, reopenedRow.Opacity, precision: 3);
            Assert.True(reopenedRow.IsHitTestVisible);

            // Clicking t1 again works immediately (and starts a fresh slice).
            Click(window, CheckOf("t1"));
            await view.DrainAsync();
            Pump(window);
            Assert.True(vm.Store.Todos.Single(t => t.Id == "t1").Done);
            Assert.Equal(1, view.ActiveSliceCount);

            // 4. External file refresh reopening t1 mid-slice also cancels its stale slice and restores visibility.
            clock.Advance(TimeSpan.FromMilliseconds(100));
            view.StepSliceAnimations();
            var repo = new FocusTodoStoreRepository(paths);
            var snap = await repo.ReadAsync();
            await repo.SaveAsync(snap, snap with
            {
                Todos = snap.Todos.Select(t => t.Id == "t1" ? t.WithDone(false, 9999) : t).ToList()
            });
            await vm.RefreshAsync();
            Pump(window);

            Assert.Equal(0, view.ActiveSliceCount);
            var externallyReopened = RowOf("t1");
            Assert.Equal(1.0, externallyReopened.Opacity, precision: 3);
            Assert.True(externallyReopened.IsHitTestVisible);
        }
        finally { window.Close(); }
    }

    private static byte[] RenderOverlayPngBytes(SliceOverlayControl overlay)
    {
        var px = PixelSize.FromSize(overlay.Bounds.Size, 1.0);
        using var bmp = new RenderTargetBitmap(px, new Vector(96, 96));
        bmp.Render(overlay);
        using var ms = new MemoryStream();
        bmp.Save(ms);
        return ms.ToArray();
    }

    [AvaloniaTheory]
    [InlineData(false, false, false)] // CompleteSliceAnimationEnabled = false
    [InlineData(true, true, false)]   // PrefersReducedMotion = true
    [InlineData(true, false, true)]   // Control case: both enabled -> trail visibly renders
    public async Task RightDragSlashTrailObeysAnimationGateWhileKeepingGestureCompletionAndSound(
        bool animationEnabled,
        bool prefersReducedMotion,
        bool expectVisualEffects)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.SaveSettingsAsync(vm.Settings with
        {
            CompleteSliceAnimationEnabled = animationEnabled,
            CompleteSliceSoundEnabled = true
        });
        await vm.AddAsync(new Todo("g1", "刃光门控测试待办", 1000));

        var soundBackend = new CountingSoundBackend();
        using var soundController = new SliceSoundController(soundBackend, ownsBackend: false);
        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();

        var view = new MainView(vm, drawer)
        {
            MotionPreference = new FixedMotionPreference(prefersReducedMotion),
            SoundPlayer = soundController
        };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var overlay = view.FindControl<SliceOverlayControl>("SliceOverlay")!;
            var row = view.FindControl<StackPanel>("Cards")!
                .GetVisualDescendants().OfType<Border>()
                .Single(b => b.Tag is Todo t && t.Id == "g1");

            var baselineOverlay = RenderOverlayPngBytes(overlay);

            // 1. Move 24 DIP horizontally with right button held (>= 8px trail activation, < 42px completion).
            var p0 = row.TranslatePoint(new Point(80, row.Bounds.Height * 0.5), window)!.Value;
            var pMid = row.TranslatePoint(new Point(104, row.Bounds.Height * 0.5), window)!.Value;
            var pEnd = row.TranslatePoint(new Point(220, row.Bounds.Height * 0.5), window)!.Value;

            window.MouseDown(p0, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(pMid, RawInputModifiers.RightMouseButton);
            Pump(window);

            var midDragOverlay = RenderOverlayPngBytes(overlay);
            if (expectVisualEffects)
                Assert.False(baselineOverlay.AsSpan().SequenceEqual(midDragOverlay));
            else
                Assert.True(baselineOverlay.AsSpan().SequenceEqual(midDragOverlay), "Expected zero overlay pixel change when trail is gated off.");

            // 2. Continue drag past completion threshold, release, and step into fade window.
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(pEnd, RawInputModifiers.RightMouseButton);
            window.MouseUp(pEnd, MouseButton.Right);
            await view.DrainAsync();
            clock.Advance(TimeSpan.FromMilliseconds(40));
            view.StepSliceAnimations();
            Pump(window);

            var afterReleaseOverlay = RenderOverlayPngBytes(overlay);
            if (!expectVisualEffects)
                Assert.True(baselineOverlay.AsSpan().SequenceEqual(afterReleaseOverlay), "Expected zero overlay pixel change during fade when trail is gated off.");

            // Gesture completion and independent sound must still work regardless of visual animation gate.
            var persisted = await new FocusTodoStoreRepository(paths).ReadAsync();
            Assert.True(persisted.Todos.Single(t => t.Id == "g1").Done);
            Assert.Equal(expectVisualEffects ? 1 : 0, view.ActiveSliceCount);
            Assert.True(soundController.WaitUntilIdle(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, soundBackend.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupedModeSliceAnimationAnchorsSpacersInsideGroupAndCollapsesLastItemCleanly()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("产品研发");
        var devId = vm.CurrentList;
        await vm.CreateListAsync("团队协作");
        var teamId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("def-1", "默认组第一条", 1000));
        await vm.AddAsync(new Todo("def-2", "默认组第二条", 2000));
        await vm.AddAsync(new Todo("dev-only", "研发组唯一一条", 3000) { List = devId });
        await vm.AddAsync(new Todo("team-1", "协作组第一条", 4000) { List = teamId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var cards = view.FindControl<StackPanel>("Cards")!;
            int IndexOfCard(string id) => cards.Children.IndexOf(
                cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == id));
            int IndexOfSpacer(string id) => cards.Children.IndexOf(
                cards.Children.OfType<Border>().Single(b => b.Tag as string == id));
            int IndexOfHeader(string title) => cards.Children.IndexOf(
                cards.Children.OfType<Button>().Single(b => b.Name == "GroupHeader" &&
                    b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title)));

            // 1. Checkbox-complete def-1 (first of 2 items in default group):
            // spacer must stay strictly inside default group (after Focus Todo header, before def-2 & 产品研发 header).
            var def1Check = cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "def-1")
                .GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, def1Check);
            await view.DrainAsync();
            Pump(window);

            Assert.Equal(1, view.ActiveSliceCount);
            int defHeaderIdx = IndexOfHeader("Focus Todo");
            int def1SpacerIdx = IndexOfSpacer("def-1");
            int def2Idx = IndexOfCard("def-2");
            int devHeaderIdx = IndexOfHeader("产品研发");
            Assert.True(defHeaderIdx < def1SpacerIdx && def1SpacerIdx < def2Idx && def2Idx < devHeaderIdx,
                $"Expected def-1 spacer inside default group: header={defHeaderIdx}, spacer={def1SpacerIdx}, def2={def2Idx}, devHeader={devHeaderIdx}");

            // Mid-collapse shrinks spacer smoothly; end removes it completely.
            var initialHeight = cards.Children.OfType<Border>().Single(b => b.Tag as string == "def-1").Height;
            clock.Advance(TimeSpan.FromMilliseconds(310));
            view.StepSliceAnimations();
            var midHeight = cards.Children.OfType<Border>().Single(b => b.Tag as string == "def-1").Height;
            Assert.True(midHeight > 0 && midHeight < initialHeight, $"Expected shrinking spacer: initial={initialHeight}, mid={midHeight}");

            clock.Advance(TimeSpan.FromMilliseconds(200));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.DoesNotContain(cards.Children.OfType<Border>(), b => b.Tag is string);

            // 2. Right-drag slash dev-only (the LAST and ONLY item in 产品研发):
            // spacer must sit between def-2 and 团队协作 header (never jump inside 团队协作!), then vanish with zero ghost slot.
            var devCard = cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "dev-only");
            var leftPt = devCard.TranslatePoint(new Point(40, devCard.Bounds.Height * 0.5), window)!.Value;
            var rightPt = devCard.TranslatePoint(new Point(240, devCard.Bounds.Height * 0.5), window)!.Value;
            window.MouseDown(leftPt, MouseButton.Right);
            clock.Advance(TimeSpan.FromMilliseconds(16));
            window.MouseMove(rightPt, RawInputModifiers.RightMouseButton);
            window.MouseUp(rightPt, MouseButton.Right);
            await view.DrainAsync();
            Pump(window);

            Assert.Equal(1, view.ActiveSliceCount);
            Assert.True(vm.Store.Todos.Single(t => t.Id == "dev-only").Done);
            int def2AfterIdx = IndexOfCard("def-2");
            int devSpacerIdx = IndexOfSpacer("dev-only");
            int teamHeaderIdx = IndexOfHeader("团队协作");
            int teamCardIdx = IndexOfCard("team-1");
            Assert.True(def2AfterIdx < devSpacerIdx && devSpacerIdx < teamHeaderIdx && teamHeaderIdx < teamCardIdx,
                $"Expected dev-only spacer before team header: def2={def2AfterIdx}, spacer={devSpacerIdx}, teamHeader={teamHeaderIdx}, teamCard={teamCardIdx}");

            clock.Advance(TimeSpan.FromMilliseconds(SliceAnimationEngine.TotalDurationMs + 30));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.DoesNotContain(cards.Children.OfType<Border>(), b => b.Tag is string);

            // 3. Complete last item in the last group (team-1) -> collapses cleanly without crash or ghost spacer.
            var teamCheck = cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == "team-1")
                .GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, teamCheck);
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(1, view.ActiveSliceCount);
            Assert.True(IndexOfSpacer("team-1") > IndexOfCard("def-2"));

            clock.Advance(TimeSpan.FromMilliseconds(SliceAnimationEngine.TotalDurationMs + 30));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.DoesNotContain(cards.Children.OfType<Border>(), b => b.Tag is string);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ActiveSliceSlotStaysInOriginalGroupWhenFollowingCardMovesAcrossGroups()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("研发");
        var devId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("a", "默认 A", 1000));
        await vm.AddAsync(new Todo("b", "默认 B", 2000));
        await vm.AddAsync(new Todo("c", "默认 C", 3000));
        await vm.AddAsync(new Todo("dev-1", "研发一", 4000) { List = devId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var cards = view.FindControl<StackPanel>("Cards")!;
            Border CardOf(string id) =>
                cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == id);
            Button HeaderOf(string title) =>
                cards.Children.OfType<Button>().Single(b => b.Name == "GroupHeader" &&
                    b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title));
            double TopY(Control control) => control.TranslatePoint(new Point(0, 0), window)!.Value.Y;
            double SlotY() => TopY(cards.Children.OfType<Border>().Single(b => b.Tag as string == "a"));

            Click(window, CardOf("a").GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete"));
            await view.DrainAsync();
            Pump(window);
            Assert.True(SlotY() < TopY(CardOf("b")));

            var card = CardOf("b");
            var header = HeaderOf("研发");
            var start = card.TranslatePoint(new Point(120, card.Bounds.Height / 2), window)!.Value;
            var end = header.TranslatePoint(new Point(120, header.Bounds.Height / 2), window)!.Value;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            await view.DrainAsync();
            Pump(window);

            Assert.Equal(devId, vm.Store.Todos.Single(t => t.Id == "b").List);
            Assert.Equal(1, view.ActiveSliceCount);
            Assert.True(TopY(HeaderOf("Focus Todo")) < SlotY() && SlotY() < TopY(HeaderOf("研发")),
                "The active slot must stay in the default group after B moves to 研发.");
            Assert.True(TopY(CardOf("c")) < TopY(HeaderOf("研发")));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SlicingLastItemInGroupPreservesSlotAndNextHeaderPositionAtStartThenCollapsesMonotonically()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("研发");
        var devId = vm.CurrentList;
        await vm.CreateListAsync("运营");
        var opsId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("def-only", "默认分类唯一待办", 1000));
        await vm.AddAsync(new Todo("dev-only", "研发分类唯一待办", 2000) { List = devId });
        await vm.AddAsync(new Todo("ops-1", "运营分类待办", 3000) { List = opsId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var cards = view.FindControl<StackPanel>("Cards")!;

            Border CardOf(string id) =>
                cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == id);
            Border SpacerOf(string id) =>
                cards.Children.OfType<Border>().Single(b => b.Tag as string == id);
            Button HeaderOf(string title) =>
                cards.Children.OfType<Button>().Single(b => b.Name == "GroupHeader" &&
                    b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title));
            double TopY(Control control) =>
                control.TranslatePoint(new Point(0, 0), window)!.Value.Y;

            // Case 1: Slice the ONLY item in the FIRST group (Focus Todo) while frozen at t=0.
            var beforeDefCardY = TopY(CardOf("def-only"));
            var beforeDevHeaderY = TopY(HeaderOf("研发"));

            var defCheck = CardOf("def-only")
                .GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, defCheck);
            await view.DrainAsync();
            Pump(window);

            Assert.Equal(1, view.ActiveSliceCount);
            var defSpacer = SpacerOf("def-only");
            var t0SlotY = TopY(defSpacer);
            var t0DevHeaderY = TopY(HeaderOf("研发"));
            Assert.True(Math.Abs(t0SlotY - beforeDefCardY) <= 1.0,
                $"Slot Y jumped at t=0: before={beforeDefCardY}, t0={t0SlotY}");
            Assert.True(Math.Abs(t0DevHeaderY - beforeDevHeaderY) <= 1.0,
                $"Next group header Y jumped at t=0: before={beforeDevHeaderY}, t0={t0DevHeaderY}");

            // Advance through collapse window: next group header Y and slot height must shrink monotonically.
            var h0 = defSpacer.Bounds.Height;
            clock.Advance(TimeSpan.FromMilliseconds(250));
            view.StepSliceAnimations();
            Pump(window);
            var y250 = TopY(HeaderOf("研发"));
            var h250 = SpacerOf("def-only").Bounds.Height;

            clock.Advance(TimeSpan.FromMilliseconds(45)); // t = 295ms
            view.StepSliceAnimations();
            Pump(window);
            var y295 = TopY(HeaderOf("研发"));
            var h295 = SpacerOf("def-only").Bounds.Height;

            clock.Advance(TimeSpan.FromMilliseconds(45)); // t = 340ms
            view.StepSliceAnimations();
            Pump(window);
            var y340 = TopY(HeaderOf("研发"));
            var h340 = SpacerOf("def-only").Bounds.Height;

            Assert.True(t0DevHeaderY > y250 && y250 > y295 && y295 > y340,
                $"Expected next header Y to collapse monotonically: t0={t0DevHeaderY}, 250={y250}, 295={y295}, 340={y340}");
            Assert.True(h0 > h250 && h250 > h295 && h295 > h340 && h340 > 0,
                $"Expected slot height to collapse monotonically: h0={h0}, 250={h250}, 295={h295}, 340={h340}");

            // Complete animation -> emptied group header and slot are completely removed without ghost controls.
            clock.Advance(TimeSpan.FromMilliseconds(150)); // t = 490ms
            view.StepSliceAnimations();
            Pump(window);

            Assert.Equal(0, view.ActiveSliceCount);
            Assert.DoesNotContain(cards.Children.OfType<Border>(), b => b.Tag is string);
            Assert.DoesNotContain(
                cards.GetVisualDescendants().OfType<TextBlock>(),
                tb => tb.Text == "Focus Todo");

            var settledDevHeaderY = TopY(HeaderOf("研发"));
            Assert.True(y340 > settledDevHeaderY,
                $"Expected settled header Y below 340ms Y: 340={y340}, settled={settledDevHeaderY}");

            // Case 2: Add a fresh item back to Focus Todo so 研发 is a MIDDLE group, then slice 研发's only item.
            await vm.AddAsync(new Todo("def-2", "默认分类新待办", 4000));
            Pump(window);

            var beforeDevCardY = TopY(CardOf("dev-only"));
            var beforeOpsY2 = TopY(HeaderOf("运营"));
            var devCheck = CardOf("dev-only")
                .GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            Click(window, devCheck);
            await view.DrainAsync();
            Pump(window);

            Assert.Equal(1, view.ActiveSliceCount);
            var t0DevSlotY = TopY(SpacerOf("dev-only"));
            var t0OpsHeaderY = TopY(HeaderOf("运营"));
            Assert.True(Math.Abs(t0DevSlotY - beforeDevCardY) <= 1.0,
                $"Middle group slot Y jumped at t=0: before={beforeDevCardY}, t0={t0DevSlotY}");
            Assert.True(Math.Abs(t0OpsHeaderY - beforeOpsY2) <= 1.0,
                $"Following group header Y jumped at t=0: before={beforeOpsY2}, t0={t0OpsHeaderY}");

            clock.Advance(TimeSpan.FromMilliseconds(SliceAnimationEngine.TotalDurationMs + 30));
            view.StepSliceAnimations();
            Pump(window);
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.DoesNotContain(cards.Children.OfType<Border>(), b => b.Tag is string);
            Assert.DoesNotContain(
                cards.GetVisualDescendants().OfType<TextBlock>(),
                tb => tb.Text == "研发");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverlappingGroupSlicesPreservePositionsAtSecondCutAndSettleWithoutGaps(bool useRightSlash)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("研发");
        var devId = vm.CurrentList;
        await vm.CreateListAsync("运营");
        var opsId = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("def-only", "默认分类唯一待办", 1000));
        await vm.AddAsync(new Todo("dev-only", "研发分类唯一待办", 2000) { List = devId });
        await vm.AddAsync(new Todo("ops-only", "运营分类唯一待办", 3000) { List = opsId });

        using var drawer = new DrawerStateMachine(clock);
        drawer.ShowDesktop();
        var view = new MainView(vm, drawer) { MotionPreference = new FixedMotionPreference(false) };
        var window = new Window { Content = view, Width = 1140, Height = 740 };
        window.Show();
        try
        {
            Pump(window);
            var cards = view.FindControl<StackPanel>("Cards")!;
            Border CardOf(string id) => cards.Children.OfType<Border>().Single(b => b.Tag is Todo t && t.Id == id);
            Border SlotOf(string id) => cards.Children.OfType<Border>().Single(b => b.Tag as string == id);
            Button HeaderOf(string title) => cards.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Classes.Contains("group-header") && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title));
            double TopY(Control control) => control.TranslatePoint(new Point(0, 0), window)!.Value.Y;
            Point SlashPoint(Border card, double x) => card.TranslatePoint(new Point(x, card.Bounds.Height / 2), window)!.Value;
            CheckBox CompleteCheck(Border card) => card.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "Complete");
            void Advance(int ms)
            {
                clock.Advance(TimeSpan.FromMilliseconds(ms));
                view.StepSliceAnimations();
                Pump(window);
            }

            var firstGroupY = TopY(HeaderOf("Focus Todo"));
            var defCard = CardOf("def-only");
            if (useRightSlash)
            {
                window.MouseDown(SlashPoint(defCard, 40), MouseButton.Right);
                var firstEnd = SlashPoint(defCard, 260);
                window.MouseMove(firstEnd, RawInputModifiers.RightMouseButton);
                window.MouseUp(firstEnd, MouseButton.Right);
            }
            else
            {
                Click(window, CompleteCheck(defCard));
            }
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(1, view.ActiveSliceCount);

            Advance(100);
            var devCard = CardOf("dev-only");
            var beforeDevHeader = TopY(HeaderOf("研发"));
            var beforeDevSlot = TopY(devCard);
            var beforeOpsHeader = TopY(HeaderOf("运营"));

            if (useRightSlash)
            {
                window.MouseDown(SlashPoint(devCard, 40), MouseButton.Right);
                var end = SlashPoint(devCard, 480);
                window.MouseMove(end, RawInputModifiers.RightMouseButton);
                window.MouseUp(end, MouseButton.Right);
            }
            else
            {
                Click(window, CompleteCheck(devCard));
            }
            await view.DrainAsync();
            Pump(window);
            Assert.Equal(2, view.ActiveSliceCount);

            var devHeaderY = TopY(HeaderOf("研发"));
            var devSlotY = TopY(SlotOf("dev-only"));
            var opsHeaderY = TopY(HeaderOf("运营"));
            Assert.True(Math.Abs(devHeaderY - beforeDevHeader) <= 1 && Math.Abs(devSlotY - beforeDevSlot) <= 1 &&
                Math.Abs(opsHeaderY - beforeOpsHeader) <= 1,
                $"Second cut Y positions: dev header {beforeDevHeader} -> {devHeaderY}, " +
                $"dev slot {beforeDevSlot} -> {devSlotY}, ops header {beforeOpsHeader} -> {opsHeaderY}");

            var defSlotHeight = SlotOf("def-only").Bounds.Height;
            var devSlotHeight = SlotOf("dev-only").Bounds.Height;
            Advance(150); // First cut at 250 ms, second at 150 ms.
            var firstCollapseY = TopY(HeaderOf("运营"));
            var defCollapsingHeight = SlotOf("def-only").Bounds.Height;
            Assert.True(firstCollapseY < opsHeaderY);
            Assert.InRange(defCollapsingHeight, 1, defSlotHeight - 1);
            Assert.Equal(devSlotHeight, SlotOf("dev-only").Bounds.Height);

            Advance(100); // Both cuts are collapsing.
            var bothCollapseY = TopY(HeaderOf("运营"));
            var devCollapsingHeight = SlotOf("dev-only").Bounds.Height;
            Assert.True(bothCollapseY < firstCollapseY);
            Assert.InRange(SlotOf("def-only").Bounds.Height, 1, defCollapsingHeight - 1);
            Assert.InRange(devCollapsingHeight, 1, devSlotHeight - 1);

            Advance(100); // First cut has finished, second is still collapsing.
            var secondCollapseY = TopY(HeaderOf("运营"));
            Assert.True(secondCollapseY < bothCollapseY);
            Assert.InRange(SlotOf("dev-only").Bounds.Height, 1, devCollapsingHeight - 1);
            Assert.Equal(1, view.ActiveSliceCount);
            Assert.DoesNotContain(cards.Children, child => child.Tag as string == "def-only");
            Assert.DoesNotContain(cards.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Focus Todo");

            Advance(100);
            Assert.Equal(0, view.ActiveSliceCount);
            Assert.Collection(cards.Children,
                child => Assert.Same(HeaderOf("运营"), child),
                child => Assert.Same(CardOf("ops-only"), child),
                child => Assert.Contains(child.GetVisualDescendants().OfType<Button>(), b => b.Name == "CompletedHeader"));
            var settledY = TopY(HeaderOf("运营"));
            Assert.True(settledY < secondCollapseY);
            Assert.InRange(settledY, firstGroupY - 1, firstGroupY + 1);
        }
        finally { window.Close(); }
    }
}
