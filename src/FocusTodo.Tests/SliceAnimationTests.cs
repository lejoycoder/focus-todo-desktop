using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class SliceAnimationTests
{
    private static double PolygonArea(IReadOnlyList<SlicePoint> poly)
    {
        double sum = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(sum) * 0.5;
    }

    private sealed class DisposableTracker : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    [Fact]
    public void AutoCenterCutPartitionsRowRectangleExactlyWithRestrainedAngle()
    {
        var cut = SliceAnimationEngine.CreateCenterCut(width: 700, height: 64, sequenceIndex: 0);

        Assert.Equal(350, cut.Anchor.X, precision: 3);
        Assert.Equal(32, cut.Anchor.Y, precision: 3);
        Assert.InRange(Math.Abs(cut.AngleDegrees), 4.0, 14.0);
        Assert.True(cut.SlashDirection is 1 or -1);

        // Upper + lower clip polygons must partition the full row area exactly.
        Assert.True(cut.UpperClip.Count >= 3);
        Assert.True(cut.LowerClip.Count >= 3);
        double totalArea = PolygonArea(cut.UpperClip) + PolygonArea(cut.LowerClip);
        Assert.Equal(700 * 64, totalArea, precision: 2);

        // Cut seam endpoints must lie on the rectangle boundary.
        static bool OnBorder(SlicePoint p, double w, double h) =>
            Math.Abs(p.X) < 1e-3 || Math.Abs(p.X - w) < 1e-3 ||
            Math.Abs(p.Y) < 1e-3 || Math.Abs(p.Y - h) < 1e-3;
        Assert.True(OnBorder(cut.CutStart, 700, 64));
        Assert.True(OnBorder(cut.CutEnd, 700, 64));
    }

    [Theory]
    [InlineData(0, 100, 28.0, 1)]
    [InlineData(0, -100, -28.0, 1)]
    [InlineData(20, 120, 28.0, 1)]
    [InlineData(-20, 120, -28.0, -1)]
    [InlineData(200, -40, -11.3099, 1)]
    [InlineData(-200, 40, -11.3099, -1)]
    public void GestureCutClampsSteepSlopesToPreventVerticalChops(
        double dx, double dy, double expectedAngleDeg, int expectedDirection)
    {
        var cut = SliceAnimationEngine.CreateGestureCut(
            width: 680,
            height: 60,
            localAnchor: new SlicePoint(320, 30),
            dx: dx,
            dy: dy);

        Assert.Equal(expectedAngleDeg, cut.AngleDegrees, precision: 2);
        Assert.Equal(expectedDirection, cut.SlashDirection);
        Assert.InRange(cut.AngleDegrees, -SliceAnimationEngine.MaxCutAngleDegrees, SliceAnimationEngine.MaxCutAngleDegrees);

        // Even at extreme clamped angles, both halves must stay valid and cover exact row area.
        double upperArea = PolygonArea(cut.UpperClip);
        double lowerArea = PolygonArea(cut.LowerClip);
        Assert.True(upperArea > 0);
        Assert.True(lowerArea > 0);
        Assert.Equal(680 * 60, upperArea + lowerArea, precision: 2);
    }

    [Fact]
    public void TimelineFollowsSlashHitStopAndSplitCurvesMonotonically()
    {
        var cut = SliceAnimationEngine.CreateCenterCut(width: 700, height: 64, sequenceIndex: 0);

        // Phase 1: Slash (0..90ms)
        var slashMid = SliceAnimationEngine.Evaluate(cut, elapsedMs: 45);
        Assert.Equal(SlicePhase.Slash, slashMid.Phase);
        Assert.InRange(slashMid.BladeProgress, 0.4, 0.99);
        Assert.True(slashMid.BladeOpacity > 0.5);
        Assert.Equal(0, slashMid.UpperOffsetX, precision: 3);
        Assert.Equal(0, slashMid.UpperOffsetY, precision: 3);
        Assert.Equal(0, slashMid.LowerOffsetX, precision: 3);
        Assert.Equal(0, slashMid.LowerOffsetY, precision: 3);
        Assert.Equal(1.0, slashMid.UpperOpacity, precision: 3);
        Assert.Equal(1.0, slashMid.LowerOpacity, precision: 3);
        Assert.Equal(64.0, slashMid.SlotHeight, precision: 2);

        // Phase 2: Hit-stop (90..138ms)
        var hitStop = SliceAnimationEngine.Evaluate(cut, elapsedMs: 112);
        Assert.Equal(SlicePhase.HitStop, hitStop.Phase);
        Assert.True(hitStop.SeamFlashOpacity > 0.5);
        Assert.NotEmpty(hitStop.Sparks);
        Assert.Equal(0, hitStop.UpperOffsetX, precision: 3);
        Assert.Equal(0, hitStop.LowerOffsetY, precision: 3);
        Assert.Equal(1.0, hitStop.UpperOpacity, precision: 3);
        Assert.Equal(1.0, hitStop.LowerOpacity, precision: 3);
        Assert.Equal(64.0, hitStop.SlotHeight, precision: 2);

        // Phase 3: Split & slide (138..440ms)
        var splitEarly = SliceAnimationEngine.Evaluate(cut, elapsedMs: 245);
        var splitLate = SliceAnimationEngine.Evaluate(cut, elapsedMs: 355);
        Assert.Equal(SlicePhase.Split, splitEarly.Phase);
        Assert.Equal(SlicePhase.Split, splitLate.Phase);

        // Halves shear in opposite X directions and counter-rotate; lower drops under gravity.
        Assert.True(splitEarly.UpperOffsetX * splitEarly.LowerOffsetX < 0);
        Assert.True(splitEarly.UpperRotationDeg * splitEarly.LowerRotationDeg < 0);
        Assert.True(splitEarly.UpperOffsetY < 0);
        Assert.True(splitEarly.LowerOffsetY > 0);
        Assert.True(splitLate.LowerOffsetY > splitEarly.LowerOffsetY);

        // Opacity and slot height fade/collapse monotonically.
        Assert.InRange(splitEarly.UpperOpacity, 0.5, 1.0);
        Assert.InRange(splitLate.UpperOpacity, 0.01, splitEarly.UpperOpacity);
        Assert.InRange(splitLate.LowerOpacity, 0.0, splitEarly.LowerOpacity);
        Assert.InRange(splitEarly.SlotHeight, 1.0, 63.0);
        Assert.True(splitLate.SlotHeight < splitEarly.SlotHeight);

        // Phase 4: Completed (>= 440ms)
        var done = SliceAnimationEngine.Evaluate(cut, elapsedMs: SliceAnimationEngine.TotalDurationMs);
        Assert.Equal(SlicePhase.Completed, done.Phase);
        Assert.Equal(0, done.UpperOpacity, precision: 3);
        Assert.Equal(0, done.LowerOpacity, precision: 3);
        Assert.Equal(0, done.SlotHeight, precision: 3);
    }

    [Fact]
    public void CoordinatorRunsConcurrentSlicesReclaimsResourcesAndTracksComboWindow()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
        using var coordinator = new SliceAnimationCoordinator(clock);

        var res1 = new DisposableTracker();
        var res2 = new DisposableTracker();
        var res3 = new DisposableTracker();

        // 1st slice at t=0ms
        Assert.True(coordinator.TryStartSlice(
            todoId: "t1",
            bounds: new SliceRect(28, 100, 700, 64),
            followingOpenIds: ["t2", "t3"],
            initialScrollOffsetY: 0,
            cut: SliceAnimationEngine.CreateCenterCut(700, 64, 0),
            resource: res1,
            animationEnabled: true,
            prefersReducedMotion: false));
        Assert.Single(coordinator.ActiveSlices);
        Assert.Equal(1, coordinator.ComboCount);
        Assert.False(coordinator.ComboVisible);

        // 2nd slice at t=100ms -> concurrent with 1st, combo reaches x2
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(coordinator.TryStartSlice(
            todoId: "t2",
            bounds: new SliceRect(28, 164, 700, 64),
            followingOpenIds: ["t3"],
            initialScrollOffsetY: 0,
            cut: SliceAnimationEngine.CreateCenterCut(700, 64, 1),
            resource: res2,
            animationEnabled: true,
            prefersReducedMotion: false));
        Assert.Equal(2, coordinator.ActiveSlices.Count);
        Assert.Equal(2, coordinator.ComboCount);
        Assert.True(coordinator.ComboVisible);
        Assert.Equal(1.0, coordinator.ComboOpacity, precision: 3);

        // 3rd slice at t=220ms -> all 3 running concurrently, combo x3
        clock.Advance(TimeSpan.FromMilliseconds(120));
        Assert.True(coordinator.TryStartSlice(
            todoId: "t3",
            bounds: new SliceRect(28, 228, 700, 64),
            followingOpenIds: [],
            initialScrollOffsetY: 0,
            cut: SliceAnimationEngine.CreateCenterCut(700, 64, 2),
            resource: res3,
            animationEnabled: true,
            prefersReducedMotion: false));
        Assert.Equal(3, coordinator.ActiveSlices.Count);
        Assert.Equal(3, coordinator.ComboCount);

        // Advance to t=450ms -> slice 1 finished & disposed, slices 2 & 3 still active
        clock.Advance(TimeSpan.FromMilliseconds(230));
        coordinator.Tick();
        Assert.Equal(2, coordinator.ActiveSlices.Count);
        Assert.Equal(1, res1.DisposeCount);
        Assert.Equal(0, res2.DisposeCount);
        Assert.Equal(0, res3.DisposeCount);

        // Advance to t=700ms -> all slices finished & disposed, combo still visible (only 480ms since t3)
        clock.Advance(TimeSpan.FromMilliseconds(250));
        coordinator.Tick();
        Assert.Empty(coordinator.ActiveSlices);
        Assert.Equal(1, res1.DisposeCount);
        Assert.Equal(1, res2.DisposeCount);
        Assert.Equal(1, res3.DisposeCount);
        Assert.True(coordinator.ComboVisible);

        // Advance to t=1570ms (1350ms after t3) -> combo fading out
        clock.Advance(TimeSpan.FromMilliseconds(870));
        coordinator.Tick();
        Assert.True(coordinator.ComboVisible);
        Assert.InRange(coordinator.ComboOpacity, 0.05, 0.95);

        // Advance past 1500ms window from t3 -> combo hidden and reset
        clock.Advance(TimeSpan.FromMilliseconds(200));
        coordinator.Tick();
        Assert.False(coordinator.ComboVisible);
        Assert.Equal(0, coordinator.ComboCount);
        Assert.False(coordinator.HasActiveEffects);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void DisabledSettingOrReducedMotionSkipsVisualAnimationAndDisposesResourceImmediately(
        bool animationEnabled, bool prefersReducedMotion)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
        using var coordinator = new SliceAnimationCoordinator(clock);
        var res = new DisposableTracker();

        bool started = coordinator.TryStartSlice(
            todoId: "t1",
            bounds: new SliceRect(0, 0, 600, 56),
            followingOpenIds: [],
            initialScrollOffsetY: 0,
            cut: SliceAnimationEngine.CreateCenterCut(600, 56, 0),
            resource: res,
            animationEnabled: animationEnabled,
            prefersReducedMotion: prefersReducedMotion);

        Assert.False(started);
        Assert.Empty(coordinator.ActiveSlices);
        Assert.False(coordinator.ComboVisible);
        Assert.Equal(1, res.DisposeCount);
    }

    [Fact]
    public void CancelAllImmediatelyDisposesAllActiveResourcesAndClearsCombo()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
        using var coordinator = new SliceAnimationCoordinator(clock);
        var res1 = new DisposableTracker();
        var res2 = new DisposableTracker();

        coordinator.TryStartSlice("a", new SliceRect(0, 0, 600, 56), [], 0,
            SliceAnimationEngine.CreateCenterCut(600, 56, 0), res1, true, false);
        coordinator.TryStartSlice("b", new SliceRect(0, 56, 600, 56), [], 0,
            SliceAnimationEngine.CreateCenterCut(600, 56, 1), res2, true, false);
        Assert.Equal(2, coordinator.ActiveSlices.Count);
        Assert.True(coordinator.ComboVisible);

        coordinator.CancelAll();
        Assert.Empty(coordinator.ActiveSlices);
        Assert.False(coordinator.ComboVisible);
        Assert.Equal(0, coordinator.ComboCount);
        Assert.Equal(1, res1.DisposeCount);
        Assert.Equal(1, res2.DisposeCount);
    }

    [Fact]
    public void CancelSliceByIdDisposesOnlyMatchingSliceAndKeepsOtherActiveSlicesIntact()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
        using var coordinator = new SliceAnimationCoordinator(clock);
        var resA = new DisposableTracker();
        var resB = new DisposableTracker();

        coordinator.TryStartSlice("a", new SliceRect(0, 0, 600, 56), ["b"], 0,
            SliceAnimationEngine.CreateCenterCut(600, 56, 0), resA, true, false);
        coordinator.TryStartSlice("b", new SliceRect(0, 56, 600, 56), [], 0,
            SliceAnimationEngine.CreateCenterCut(600, 56, 1), resB, true, false);
        Assert.Equal(2, coordinator.ActiveSlices.Count);
        Assert.True(coordinator.ComboVisible);

        Assert.True(coordinator.CancelSlice("a"));
        Assert.False(coordinator.CancelSlice("missing"));
        Assert.False(coordinator.HasActiveSlice("a"));
        Assert.True(coordinator.HasActiveSlice("b"));
        Assert.Single(coordinator.ActiveSlices);
        Assert.Equal(1, resA.DisposeCount);
        Assert.Equal(0, resB.DisposeCount);
        Assert.False(coordinator.ComboVisible);
        Assert.Equal(1, coordinator.ComboCount);
    }
}
