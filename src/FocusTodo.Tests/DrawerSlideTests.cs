using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class DrawerSlideTests
{
    [Fact]
    public void ExpandAndCollapseFollowMonotonicOffsetAndOpacityCurvesWithDelayedHideCallback()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        int hideCallbacks = 0;
        var controller = new DrawerSlideController(clock, () => hideCallbacks++);
        const double width = 420.0;

        // Initial state is hidden and off right edge.
        var initial = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Hidden, initial.Phase);
        Assert.Equal(0.0, initial.Progress, precision: 4);
        Assert.Equal(width, initial.OffsetX, precision: 3);
        Assert.Equal(0.0, initial.Opacity, precision: 4);
        Assert.False(initial.IsWindowVisible);
        Assert.Equal(0, hideCallbacks);

        // Expand takes ~260ms with monotonic ease-out glide and fade-in.
        controller.BeginExpand();
        var expandStart = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Expanding, expandStart.Phase);
        Assert.Equal(0.0, expandStart.Progress, precision: 4);
        Assert.Equal(width, expandStart.OffsetX, precision: 3);
        Assert.Equal(0.0, expandStart.Opacity, precision: 4);
        Assert.True(expandStart.IsWindowVisible);

        double prevProgress = expandStart.Progress;
        double prevOffset = expandStart.OffsetX;
        double prevOpacity = expandStart.Opacity;
        double[] expandSamplesMs = [26, 65, 130, 195, 240];
        double elapsed = 0;
        foreach (var targetMs in expandSamplesMs)
        {
            clock.Advance(TimeSpan.FromMilliseconds(targetMs - elapsed));
            elapsed = targetMs;
            controller.Tick();
            var frame = controller.Evaluate(width);
            Assert.Equal(DrawerSlidePhase.Expanding, frame.Phase);
            Assert.True(frame.IsWindowVisible);
            Assert.True(frame.Progress > prevProgress, $"Expected progress to rise at {targetMs}ms");
            Assert.True(frame.OffsetX < prevOffset, $"Expected offset to shrink at {targetMs}ms");
            Assert.True(frame.Opacity > prevOpacity, $"Expected opacity to rise at {targetMs}ms");
            prevProgress = frame.Progress;
            prevOffset = frame.OffsetX;
            prevOpacity = frame.Opacity;
        }

        // Ease-out property: at half duration (130ms), progress is well past 0.5 (fast start, gentle landing).
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.ExpandDurationMs - elapsed));
        controller.Tick();
        var expanded = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Expanded, expanded.Phase);
        Assert.Equal(1.0, expanded.Progress, precision: 4);
        Assert.Equal(0.0, expanded.OffsetX, precision: 3);
        Assert.Equal(1.0, expanded.Opacity, precision: 4);
        Assert.True(expanded.IsWindowVisible);
        Assert.False(controller.IsAnimating);
        Assert.Equal(0, hideCallbacks);

        // Collapse takes ~200ms with monotonic slide-out and fade-out; hide callback fires ONLY at completion.
        controller.BeginCollapse();
        var collapseStart = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Collapsing, collapseStart.Phase);
        Assert.Equal(1.0, collapseStart.Progress, precision: 4);
        Assert.Equal(0.0, collapseStart.OffsetX, precision: 3);
        Assert.Equal(1.0, collapseStart.Opacity, precision: 4);
        Assert.True(collapseStart.IsWindowVisible);
        Assert.Equal(0, hideCallbacks);

        prevProgress = collapseStart.Progress;
        prevOffset = collapseStart.OffsetX;
        prevOpacity = collapseStart.Opacity;
        double[] collapseSamplesMs = [30, 80, 100, 140, 180, 199];
        elapsed = 0;
        foreach (var targetMs in collapseSamplesMs)
        {
            clock.Advance(TimeSpan.FromMilliseconds(targetMs - elapsed));
            elapsed = targetMs;
            controller.Tick();
            var frame = controller.Evaluate(width);
            Assert.Equal(DrawerSlidePhase.Collapsing, frame.Phase);
            Assert.True(frame.IsWindowVisible);
            Assert.Equal(0, hideCallbacks);
            Assert.True(frame.Progress < prevProgress, $"Expected progress to fall at {targetMs}ms");
            Assert.True(frame.OffsetX > prevOffset, $"Expected offset to grow at {targetMs}ms");
            Assert.True(frame.Opacity < prevOpacity, $"Expected opacity to fall at {targetMs}ms");
            prevProgress = frame.Progress;
            prevOffset = frame.OffsetX;
            prevOpacity = frame.Opacity;
        }

        // Crossing 200ms finishes collapse and fires the hide callback exactly once.
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs - elapsed));
        controller.Tick();
        var hidden = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Hidden, hidden.Phase);
        Assert.Equal(0.0, hidden.Progress, precision: 4);
        Assert.Equal(width, hidden.OffsetX, precision: 3);
        Assert.Equal(0.0, hidden.Opacity, precision: 4);
        Assert.False(hidden.IsWindowVisible);
        Assert.False(controller.IsAnimating);
        Assert.Equal(1, hideCallbacks);

        // Subsequent ticks stay hidden without firing hide callback again.
        clock.Advance(TimeSpan.FromMilliseconds(100));
        controller.Tick();
        Assert.Equal(1, hideCallbacks);
    }

    [Fact]
    public void ReversingMidCollapseExpandsSmoothlyWithContinuousPositionOpacityAndScaledDuration()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        int hideCallbacks = 0;
        var controller = new DrawerSlideController(clock, () => hideCallbacks++);
        const double width = 420.0;

        controller.SnapTo(visible: true);
        controller.BeginCollapse();

        // Advance halfway through the 200ms collapse (EaseInOutCubic(0.5) == 0.5 -> progress == 0.5).
        clock.Advance(TimeSpan.FromMilliseconds(100));
        controller.Tick();
        var midCollapse = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Collapsing, midCollapse.Phase);
        Assert.Equal(0.5, midCollapse.Progress, precision: 4);
        Assert.Equal(210.0, midCollapse.OffsetX, precision: 3);
        Assert.Equal(0.75, midCollapse.Opacity, precision: 4);

        // Reverse to expand mid-collapse: position & opacity must stay continuous (zero jump).
        controller.BeginExpand();
        var atReversal = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Expanding, atReversal.Phase);
        Assert.Equal(midCollapse.Progress, atReversal.Progress, precision: 6);
        Assert.Equal(midCollapse.OffsetX, atReversal.OffsetX, precision: 6);
        Assert.Equal(midCollapse.Opacity, atReversal.Opacity, precision: 6);
        Assert.True(atReversal.IsWindowVisible);

        // Remaining distance is 0.5 -> proportional expand duration is 260 * 0.5 = 130ms.
        // At +100ms (where the cancelled collapse WOULD have finished!), still expanding and hide callback never fires.
        clock.Advance(TimeSpan.FromMilliseconds(100));
        controller.Tick();
        var almostDone = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Expanding, almostDone.Phase);
        Assert.InRange(almostDone.Progress, 0.95, 0.999);
        Assert.Equal(0, hideCallbacks);

        // At +129ms still just before settled; at +130ms fully settled at Expanded.
        clock.Advance(TimeSpan.FromMilliseconds(29));
        controller.Tick();
        Assert.Equal(DrawerSlidePhase.Expanding, controller.Phase);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        controller.Tick();
        var settled = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Expanded, settled.Phase);
        Assert.Equal(1.0, settled.Progress, precision: 4);
        Assert.Equal(0.0, settled.OffsetX, precision: 3);
        Assert.Equal(1.0, settled.Opacity, precision: 4);
        Assert.Equal(0, hideCallbacks);
    }

    [Fact]
    public void ReversingMidExpandCollapsesSmoothlyWithContinuousPositionOpacityAndScaledDuration()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        int hideCallbacks = 0;
        var controller = new DrawerSlideController(clock, () => hideCallbacks++);
        const double width = 420.0;

        controller.BeginExpand();

        // Advance halfway through the 260ms expand (EaseOutCubic(0.5) == 0.875).
        clock.Advance(TimeSpan.FromMilliseconds(130));
        controller.Tick();
        var midExpand = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Expanding, midExpand.Phase);
        Assert.Equal(0.875, midExpand.Progress, precision: 4);

        // Reverse to collapse: zero discontinuity at the reversal instant.
        controller.BeginCollapse();
        var atReversal = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Collapsing, atReversal.Phase);
        Assert.Equal(midExpand.Progress, atReversal.Progress, precision: 6);
        Assert.Equal(midExpand.OffsetX, atReversal.OffsetX, precision: 6);
        Assert.Equal(midExpand.Opacity, atReversal.Opacity, precision: 6);

        // Proportional collapse duration is 200 * 0.875 = 175ms.
        clock.Advance(TimeSpan.FromMilliseconds(174));
        controller.Tick();
        Assert.Equal(DrawerSlidePhase.Collapsing, controller.Phase);
        Assert.True(controller.IsWindowVisible);
        Assert.Equal(0, hideCallbacks);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        controller.Tick();
        var hidden = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Hidden, hidden.Phase);
        Assert.Equal(0.0, hidden.Progress, precision: 4);
        Assert.Equal(width, hidden.OffsetX, precision: 3);
        Assert.Equal(0.0, hidden.Opacity, precision: 4);
        Assert.False(hidden.IsWindowVisible);
        Assert.Equal(1, hideCallbacks);
    }

    [Fact]
    public void RapidAlternatingTogglesAndRedundantCallsConvergeCleanlyWithoutJumps()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        int hideCallbacks = 0;
        var controller = new DrawerSlideController(clock, () => hideCallbacks++);
        const double width = 400.0;

        // Calling BeginCollapse when already hidden is a no-op.
        controller.BeginCollapse();
        Assert.Equal(DrawerSlidePhase.Hidden, controller.Phase);
        Assert.Equal(0, hideCallbacks);

        // Calling BeginExpand redundantly mid-expand does not reset progress.
        controller.BeginExpand();
        clock.Advance(TimeSpan.FromMilliseconds(65));
        controller.Tick();
        double progressBefore = controller.Progress;
        controller.BeginExpand();
        Assert.Equal(progressBefore, controller.Progress, precision: 6);

        // Rapid back-and-forth reversals (simulating frantic hotkey or edge hover spam).
        for (int i = 0; i < 8; i++)
        {
            double before = controller.Progress;
            if (i % 2 == 0) controller.BeginCollapse();
            else controller.BeginExpand();
            Assert.Equal(before, controller.Progress, precision: 6);
            clock.Advance(TimeSpan.FromMilliseconds(35));
            controller.Tick();
            Assert.InRange(controller.Progress, 0.0, 1.0);
        }

        // End by requesting expand -> must cleanly converge to Expanded with 0 hide callbacks.
        controller.BeginExpand();
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.ExpandDurationMs));
        controller.Tick();
        Assert.Equal(DrawerSlidePhase.Expanded, controller.Phase);
        Assert.Equal(1.0, controller.Progress, precision: 4);
        Assert.Equal(0, hideCallbacks);

        // Now request collapse -> must cleanly converge to Hidden with exactly 1 hide callback.
        controller.BeginCollapse();
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
        controller.Tick();
        Assert.Equal(DrawerSlidePhase.Hidden, controller.Phase);
        Assert.Equal(0.0, controller.Progress, precision: 4);
        Assert.Equal(width, controller.Evaluate(width).OffsetX, precision: 3);
        Assert.Equal(1, hideCallbacks);
    }

    [Fact]
    public void ReducedMotionAndSnapToCompleteImmediatelyWithoutStaleCallbacks()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        int hideCallbacks = 0;
        var controller = new DrawerSlideController(clock, () => hideCallbacks++);
        const double width = 420.0;

        // Reduced motion expand is instant.
        controller.BeginExpand(prefersReducedMotion: true);
        var expanded = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Expanded, expanded.Phase);
        Assert.Equal(1.0, expanded.Progress, precision: 4);
        Assert.Equal(0.0, expanded.OffsetX, precision: 3);
        Assert.Equal(1.0, expanded.Opacity, precision: 4);
        Assert.False(controller.IsAnimating);

        // Reduced motion collapse is instant and fires hide callback immediately.
        controller.BeginCollapse(prefersReducedMotion: true);
        var hidden = controller.Evaluate(width);
        Assert.Equal(DrawerSlidePhase.Hidden, hidden.Phase);
        Assert.Equal(0.0, hidden.Progress, precision: 4);
        Assert.Equal(width, hidden.OffsetX, precision: 3);
        Assert.Equal(0.0, hidden.Opacity, precision: 4);
        Assert.False(controller.IsAnimating);
        Assert.Equal(1, hideCallbacks);

        // Redundant reduced-motion collapse while already hidden does not re-fire hide callback.
        controller.BeginCollapse(prefersReducedMotion: true);
        Assert.Equal(1, hideCallbacks);

        // SnapTo cancels an in-flight collapse without invoking the hide callback.
        controller.SnapTo(visible: true);
        controller.BeginCollapse(prefersReducedMotion: false);
        clock.Advance(TimeSpan.FromMilliseconds(80));
        controller.Tick();
        Assert.Equal(DrawerSlidePhase.Collapsing, controller.Phase);

        controller.SnapTo(visible: true);
        clock.Advance(TimeSpan.FromMilliseconds(300));
        controller.Tick();
        Assert.Equal(DrawerSlidePhase.Expanded, controller.Phase);
        Assert.Equal(1, hideCallbacks);
    }
}
