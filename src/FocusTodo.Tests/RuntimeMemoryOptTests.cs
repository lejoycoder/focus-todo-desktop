using System.Text.Json;
using Avalonia.Headless.XUnit;
using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class RuntimeMemoryOptTests
{
    [Fact]
    public void SyncSchedulerPollsEveryTwentySecondsWhileVisibleAndSlowsToSixtyWhenHiddenWithReminders()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        bool visible = true;
        bool reminders = true;
        int syncs = 0;

        using var scheduler = new OrcaSyncScheduler(clock, () => visible, () => reminders, () =>
        {
            syncs++;
            return Task.CompletedTask;
        });

        scheduler.Start();
        Assert.Equal(1, syncs);

        clock.Advance(TimeSpan.FromSeconds(19));
        Assert.Equal(1, syncs);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, syncs);

        // Enter tray/collapsed hidden state with reminders enabled -> slows to 60s.
        visible = false;
        scheduler.NotifyStateChanged();
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(2, syncs);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(3, syncs);

        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(4, syncs);
    }

    [Fact]
    public void SyncSchedulerPausesWhileHiddenWithoutRemindersAndResumesWhenToggledOrWoken()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        bool visible = true;
        bool reminders = false;
        int syncs = 0;

        using var scheduler = new OrcaSyncScheduler(clock, () => visible, () => reminders, () =>
        {
            syncs++;
            return Task.CompletedTask;
        });

        scheduler.Start();
        Assert.Equal(1, syncs);

        // Hide while reminders are OFF -> completely paused.
        visible = false;
        scheduler.NotifyStateChanged();
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(1, syncs);

        // Turn reminders ON while still hidden -> starts 60s background polling.
        reminders = true;
        scheduler.NotifyStateChanged();
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(1, syncs);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, syncs);

        // Turn reminders OFF again -> pauses again.
        reminders = false;
        scheduler.NotifyStateChanged();
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(2, syncs);

        // Wake window -> triggers immediate sync and restores 20s polling.
        visible = true;
        scheduler.NotifyStateChanged();
        Assert.Equal(3, syncs);

        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(4, syncs);
    }

    [Fact]
    public void SyncSchedulerDeduplicatesConcurrentAndWakeActivationSyncs()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        bool visible = false;
        bool reminders = false;
        int syncs = 0;
        TaskCompletionSource? pending = null;

        using var scheduler = new OrcaSyncScheduler(clock, () => visible, () => reminders, () =>
        {
            syncs++;
            pending = new TaskCompletionSource();
            return pending.Task;
        });

        scheduler.Start();
        Assert.Equal(0, syncs);

        // Wake up from hidden -> starts sync #1.
        visible = true;
        scheduler.NotifyStateChanged();
        Assert.Equal(1, syncs);

        // Immediate Window.Activated while sync #1 is in flight -> ignored.
        scheduler.NotifyActivated();
        Assert.Equal(1, syncs);

        // Complete sync #1 quickly, then duplicate Window.Activated within dedupe window -> ignored.
        pending!.SetResult();
        clock.Advance(TimeSpan.FromMilliseconds(500));
        scheduler.NotifyActivated();
        Assert.Equal(1, syncs);

        // After dedupe window passes, explicit window activation runs sync #2.
        clock.Advance(OrcaSyncScheduler.ActivationDedupeWindow);
        scheduler.NotifyActivated();
        Assert.Equal(2, syncs);

        // Overlapping 20s timer tick while sync #2 is still in flight -> ignored (no reentrancy).
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(2, syncs);

        // Once sync #2 finishes, the next 20s timer tick triggers sync #3.
        pending!.SetResult();
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(3, syncs);
        pending!.SetResult();
    }

    [Fact]
    public void DesktopRuntimeConfigContainsGcMemoryConservationProperties()
    {
        var path = Path.ChangeExtension(typeof(Program).Assembly.Location, ".runtimeconfig.json");
        Assert.True(File.Exists(path), $"Expected runtimeconfig at {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var props = doc.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");
        Assert.True(props.TryGetProperty("System.GC.DynamicAdaptationMode", out var datas), "Missing System.GC.DynamicAdaptationMode");
        Assert.Equal(1, datas.GetInt32());
        Assert.True(props.TryGetProperty("System.GC.ConserveMemory", out var conserve), "Missing System.GC.ConserveMemory");
        Assert.Equal(9, conserve.GetInt32());
    }

    [Fact]
    public void DesktopSkiaOptionsCapsGpuResourceCacheAtSixteenMegabytes()
    {
        var options = Program.CreateDesktopSkiaOptions();
        Assert.Equal(16 * 1024 * 1024, options.MaxGpuResourceSizeBytes);
    }

    [Fact]
    public void HiddenMemoryTrimmerDebouncesEightSecondsCancelsOnShowSwallowsErrorsAndPreventsReentrancy()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        int trims = 0;
        bool shouldThrow = false;

        using var trimmer = new HiddenMemoryTrimmer(
            clock,
            trimAction: () =>
            {
                trims++;
                if (shouldThrow) throw new InvalidOperationException("simulated platform error");
            },
            scheduleBackground: action => action());

        // Hidden for 7.999s -> not yet trimmed; at 8.000s -> trimmed once.
        trimmer.NotifyHidden();
        clock.Advance(TimeSpan.FromMilliseconds(7999));
        Assert.Equal(0, trims);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, trims);

        // Staying hidden longer does not repeat without another show/hide cycle.
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, trims);

        // Hide then restore before 8s -> cancels pending trim.
        trimmer.NotifyVisible();
        trimmer.NotifyHidden();
        clock.Advance(TimeSpan.FromSeconds(5));
        trimmer.NotifyVisible();
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1, trims);

        // Platform exception inside trim action is swallowed safely and does not break future trims.
        shouldThrow = true;
        trimmer.NotifyHidden();
        clock.Advance(HiddenMemoryTrimmer.DefaultDebounceDelay);
        Assert.Equal(2, trims);

        shouldThrow = false;
        trimmer.NotifyVisible();
        trimmer.NotifyHidden();
        clock.Advance(HiddenMemoryTrimmer.DefaultDebounceDelay);
        Assert.Equal(3, trims);

        // Non-reentrancy: if background trim is still executing, a new trigger does not run concurrently.
        var queued = new Queue<Action>();
        int concurrent = 0;
        int peakConcurrent = 0;
        using var reentrantTrimmer = new HiddenMemoryTrimmer(
            clock,
            trimAction: () =>
            {
                int active = Interlocked.Increment(ref concurrent);
                peakConcurrent = Math.Max(peakConcurrent, active);
                try { /* simulated work */ }
                finally { Interlocked.Decrement(ref concurrent); }
            },
            scheduleBackground: queued.Enqueue);

        reentrantTrimmer.NotifyHidden();
        clock.Advance(HiddenMemoryTrimmer.DefaultDebounceDelay);
        Assert.Single(queued);

        // While first work item is queued/in-flight, toggling visible->hidden + 8s cannot overlap it.
        reentrantTrimmer.NotifyVisible();
        reentrantTrimmer.NotifyHidden();
        clock.Advance(HiddenMemoryTrimmer.DefaultDebounceDelay);
        Assert.Single(queued);

        // Note: work item checks hidden state before executing; execute it now.
        queued.Dequeue()();
        Assert.Equal(1, peakConcurrent);
    }

    [AvaloniaFact]
    public async Task DrawerShellSchedulesHiddenMemoryTrimOnTrayHideAndDrawerCollapseAndCancelsOnRestore()
    {
        var temp = Directory.CreateTempSubdirectory("focus-trim-shell-");
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
            var vm = new MainViewModel(new StorePaths(temp.FullName), clock);
            int trims = 0;
            using var trimmer = new HiddenMemoryTrimmer(clock, () => trims++, scheduleBackground: a => a());
            using var drawer = new DrawerStateMachine(clock);
            var shell = new DrawerShell(
                vm,
                drawer,
                clock,
                new FocusTodo.Desktop.Platform.FixedMotionPreference(false),
                trimmer);
            try
            {
                shell.Start("desktop");
                Assert.Equal(0, trims);

                // Hide to tray -> cancel before 8s by restoring.
                drawer.HideToTray();
                clock.Advance(TimeSpan.FromSeconds(7));
                Assert.Equal(0, trims);
                shell.RestoreAndActivate();
                clock.Advance(TimeSpan.FromSeconds(10));
                Assert.Equal(0, trims);

                // Hide to tray for full 8s -> triggers trim once.
                drawer.HideToTray();
                clock.Advance(HiddenMemoryTrimmer.DefaultDebounceDelay);
                Assert.Equal(1, trims);

                // Switch to drawer mode, collapse with 200ms slide animation -> trim starts after hide completes.
                drawer.ShowDrawer();
                drawer.ToggleVisibility();
                clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
                shell.StepSlideAnimation();
                clock.Advance(TimeSpan.FromSeconds(7));
                Assert.Equal(1, trims);
                clock.Advance(TimeSpan.FromSeconds(1));
                Assert.Equal(2, trims);
            }
            finally
            {
                shell.Dispose();
                await Task.WhenAll(shell.FlushAsync(), shell.View.DrainAsync());
            }
        }
        finally { temp.Delete(true); }
    }

    [AvaloniaFact]
    public async Task DrawerShellVisibilitySnapshotIsSafeToReadFromBackgroundTimerThread()
    {
        var temp = Directory.CreateTempSubdirectory("focus-vis-thread-");
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
            var vm = new MainViewModel(new StorePaths(temp.FullName), clock);
            using var drawer = new DrawerStateMachine(clock);
            var shell = new DrawerShell(vm, drawer, clock,
                new FocusTodo.Desktop.Platform.FixedMotionPreference(false));
            try
            {
                shell.Start("desktop");
                Assert.True(await Task.Run(() => shell.IsEffectivelyVisible));

                int syncs = 0;
                using var scheduler = new OrcaSyncScheduler(
                    clock,
                    () => shell.IsEffectivelyVisible,
                    () => vm.Settings.DueReminders,
                    () => { syncs++; return Task.CompletedTask; });
                shell.VisibilityChanged += _ => scheduler.NotifyStateChanged();
                scheduler.Start();
                Assert.Equal(1, syncs);

                shell.Main.WindowState = Avalonia.Controls.WindowState.Minimized;
                Assert.False(await Task.Run(() => shell.IsEffectivelyVisible));
                // Minimized with reminders enabled -> 60s cadence (no tick at 20s).
                clock.Advance(TimeSpan.FromSeconds(20));
                Assert.Equal(1, syncs);
                clock.Advance(TimeSpan.FromSeconds(40));
                Assert.Equal(2, syncs);

                shell.Main.WindowState = Avalonia.Controls.WindowState.Normal;
                Assert.True(await Task.Run(() => shell.IsEffectivelyVisible));
                // Restoring triggers immediate wake sync.
                Assert.Equal(3, syncs);

                drawer.HideToTray();
                Assert.False(await Task.Run(() => shell.IsEffectivelyVisible));

                shell.RestoreAndActivate();
                Assert.True(await Task.Run(() => shell.IsEffectivelyVisible));
                Assert.Equal(4, syncs);
            }
            finally
            {
                shell.Dispose();
                await Task.WhenAll(shell.FlushAsync(), shell.View.DrainAsync());
            }
        }
        finally { temp.Delete(true); }
    }
}
