using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
            await Task.Delay(30);
            Assert.Equal(1, soundBackend.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RightDragSlashCompletesMultipleOpenRowsShowsComboAndIgnoresShortClickOrDoneRows()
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

            // 3. Single continuous diagonal right-drag slicing across r1 and r2 -> combo x2!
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
            Assert.True(persisted.Todos.Single(t => t.Id == "r2").Done);
            Assert.False(persisted.Todos.Single(t => t.Id == "r3").Done);
            Assert.Equal(2, view.ActiveSliceCount);
            Assert.True(view.FindControl<Border>("ComboBadge")!.IsVisible);
            Assert.Equal("连斩 ×2", view.FindControl<TextBlock>("ComboBadgeText")!.Text);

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
            if (expectedSoundCount > 0)
                await soundBackend.Played.Task.WaitAsync(TimeSpan.FromSeconds(2));
            else
                await Task.Delay(30);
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
}
