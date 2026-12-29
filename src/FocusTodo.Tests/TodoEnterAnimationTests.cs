using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class TodoEnterAnimationTests
{
    [Fact]
    public void KeyframesFollowMonotonicRevealAndSoftCobaltGlowDecayUntilAutoCleanup()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var coordinator = new TodoEnterAnimationCoordinator(clock);

        Assert.False(coordinator.HasActive);
        Assert.Equal(0, coordinator.ActiveCount);
        Assert.False(coordinator.TrySample("missing", out var missingFrame));
        Assert.True(missingFrame.IsCompleted);

        coordinator.Start("todo-1");
        Assert.True(coordinator.HasActive);
        Assert.Equal(1, coordinator.ActiveCount);
        Assert.True(coordinator.IsActive("todo-1"));

        // t = 0ms: collapsed height, -8 DIP vertical offset, 0 opacity, 0 glow
        Assert.True(coordinator.TrySample("todo-1", out var f0));
        Assert.False(f0.IsCompleted);
        Assert.Equal(0.0, f0.ExpandProgress, precision: 4);
        Assert.Equal(-8.0, f0.OffsetY, precision: 4);
        Assert.Equal(0.0, f0.Opacity, precision: 4);
        Assert.Equal(0.0, f0.GlowOpacity, precision: 4);

        // Monotonic reveal between 0ms and 140ms (cubic ease-out: at 140ms/280ms => 1 - 0.5^3 = 0.875)
        clock.Advance(TimeSpan.FromMilliseconds(70));
        Assert.True(coordinator.TrySample("todo-1", out var f70));
        Assert.InRange(f70.ExpandProgress, 0.5, 0.65);
        Assert.InRange(f70.OffsetY, -4.0, -2.5);
        Assert.InRange(f70.Opacity, 0.5, 0.65);
        Assert.True(f70.GlowOpacity > 0.5);

        // Peak glow before mid-reveal decay
        clock.Advance(TimeSpan.FromMilliseconds(50)); // t = 120ms
        Assert.True(coordinator.TrySample("todo-1", out var f120));
        Assert.Equal(1.0, f120.GlowOpacity, precision: 4);

        // t = 140ms: half of reveal window, cubic ease-out cleanly past 0.5, glow near peak
        clock.Advance(TimeSpan.FromMilliseconds(20)); // t = 140ms
        Assert.True(coordinator.TrySample("todo-1", out var f140));
        Assert.False(f140.IsCompleted);
        Assert.Equal(0.875, f140.ExpandProgress, precision: 4);
        Assert.Equal(-1.0, f140.OffsetY, precision: 4);
        Assert.Equal(0.875, f140.Opacity, precision: 4);
        Assert.InRange(f140.GlowOpacity, 0.85, 1.0);
        Assert.True(f140.ExpandProgress > f70.ExpandProgress);
        Assert.True(f140.OffsetY > f70.OffsetY);
        Assert.True(f140.Opacity > f70.Opacity);

        // t = 280ms: reveal fully settled (expand=1, offset=0, opacity=1), cobalt glow still clearly visible
        clock.Advance(TimeSpan.FromMilliseconds(140)); // t = 280ms
        Assert.True(coordinator.TrySample("todo-1", out var f280));
        Assert.False(f280.IsCompleted);
        Assert.Equal(1.0, f280.ExpandProgress, precision: 4);
        Assert.Equal(0.0, f280.OffsetY, precision: 4);
        Assert.Equal(1.0, f280.Opacity, precision: 4);
        Assert.InRange(f280.GlowOpacity, 0.4, 0.9);
        Assert.True(f280.GlowOpacity < f140.GlowOpacity);

        // Monotonic glow decay from 280ms -> 320ms -> 500ms -> 679ms
        clock.Advance(TimeSpan.FromMilliseconds(40)); // t = 320ms
        Assert.True(coordinator.TrySample("todo-1", out var f320));
        Assert.Equal(1.0, f320.ExpandProgress, precision: 4);
        Assert.Equal(0.0, f320.OffsetY, precision: 4);
        Assert.Equal(1.0, f320.Opacity, precision: 4);
        Assert.True(f320.GlowOpacity < f280.GlowOpacity && f320.GlowOpacity > 0.3);

        clock.Advance(TimeSpan.FromMilliseconds(180)); // t = 500ms
        Assert.True(coordinator.TrySample("todo-1", out var f500));
        Assert.True(f500.GlowOpacity < f320.GlowOpacity && f500.GlowOpacity > 0.05);

        clock.Advance(TimeSpan.FromMilliseconds(179)); // t = 679ms
        Assert.True(coordinator.TrySample("todo-1", out var f679));
        Assert.False(f679.IsCompleted);
        Assert.True(f679.GlowOpacity > 0.0 && f679.GlowOpacity < f500.GlowOpacity);
        Assert.True(coordinator.Step());
        Assert.True(coordinator.HasActive);

        // t = 680ms: fully completed and automatically removed from active map
        clock.Advance(TimeSpan.FromMilliseconds(1)); // t = 680ms
        Assert.False(coordinator.TrySample("todo-1", out var f680));
        Assert.True(f680.IsCompleted);
        Assert.Equal(1.0, f680.ExpandProgress, precision: 4);
        Assert.Equal(0.0, f680.OffsetY, precision: 4);
        Assert.Equal(1.0, f680.Opacity, precision: 4);
        Assert.Equal(0.0, f680.GlowOpacity, precision: 4);
        Assert.False(coordinator.HasActive);
        Assert.Equal(0, coordinator.ActiveCount);
        Assert.False(coordinator.Step());
    }

    [Fact]
    public void ConcurrentEntriesTrackIndependentlyAndCleanUpOneByOneViaStep()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var coordinator = new TodoEnterAnimationCoordinator(clock);

        coordinator.Start("first");
        clock.Advance(TimeSpan.FromMilliseconds(140));
        coordinator.Start("second");

        Assert.Equal(2, coordinator.ActiveCount);
        Assert.True(coordinator.TrySample("first", out var firstAt140));
        Assert.True(coordinator.TrySample("second", out var secondAt0));
        Assert.Equal(0.875, firstAt140.ExpandProgress, precision: 4);
        Assert.Equal(0.0, secondAt0.ExpandProgress, precision: 4);

        // At t = 680ms: "first" expires, "second" is at 540ms (still active)
        clock.Advance(TimeSpan.FromMilliseconds(540));
        Assert.True(coordinator.Step());
        Assert.True(coordinator.HasActive);
        Assert.Equal(1, coordinator.ActiveCount);
        Assert.False(coordinator.IsActive("first"));
        Assert.True(coordinator.IsActive("second"));
        Assert.True(coordinator.TrySample("second", out var secondAt540));
        Assert.Equal(1.0, secondAt540.ExpandProgress, precision: 4);
        Assert.True(secondAt540.GlowOpacity > 0.0);

        // At t = 820ms: "second" reaches 680ms and cleans up via Step()
        clock.Advance(TimeSpan.FromMilliseconds(140));
        Assert.False(coordinator.Step());
        Assert.False(coordinator.HasActive);
        Assert.Equal(0, coordinator.ActiveCount);
    }

    [Fact]
    public void CancelAndCancelAllConvergeImmediately()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));
        var coordinator = new TodoEnterAnimationCoordinator(clock);

        coordinator.Start("a");
        coordinator.Start("b");
        coordinator.Start("c");
        Assert.Equal(3, coordinator.ActiveCount);

        Assert.True(coordinator.Cancel("b"));
        Assert.False(coordinator.Cancel("b"));
        Assert.False(coordinator.IsActive("b"));
        Assert.False(coordinator.TrySample("b", out var cancelledFrame));
        Assert.True(cancelledFrame.IsCompleted);
        Assert.Equal(2, coordinator.ActiveCount);
        Assert.True(coordinator.HasActive);

        coordinator.CancelAll();
        Assert.False(coordinator.HasActive);
        Assert.Equal(0, coordinator.ActiveCount);
        Assert.False(coordinator.IsActive("a"));
        Assert.False(coordinator.IsActive("c"));
        Assert.False(coordinator.Step());
    }

    private sealed class CountingBoundaryClock : TimeProvider
    {
        private long ticks;
        private long? nextTicks;
        public int Reads { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);

        public override long GetTimestamp()
        {
            Reads++;
            long value = ticks;
            if (nextTicks is { } next)
            {
                ticks = next;
                nextTicks = null;
            }
            return value;
        }

        public void SetCross680OnSecondRead()
        {
            ticks = TimeSpan.FromMilliseconds(679.99).Ticks;
            nextTicks = TimeSpan.FromMilliseconds(680.0).Ticks;
            Reads = 0;
        }
    }

    [Fact]
    public void SharedTimestampKeepsSampleAndStepConsistentAcross680MsBoundary()
    {
        var clock = new CountingBoundaryClock();
        var coordinator = new TodoEnterAnimationCoordinator(clock);

        coordinator.Start("first");
        coordinator.Start("second");

        clock.SetCross680OnSecondRead();
        long tick1 = coordinator.CaptureTimestamp();
        Assert.True(coordinator.TrySample("first", tick1, out var frame1));
        Assert.False(frame1.IsCompleted);
        Assert.True(coordinator.TrySample("second", tick1, out var frame2));
        Assert.False(frame2.IsCompleted);
        Assert.True(coordinator.Step(tick1));
        Assert.Equal(1, clock.Reads);
        Assert.Equal(2, coordinator.ActiveCount);

        long tick2 = coordinator.CaptureTimestamp();
        Assert.False(coordinator.TrySample("first", tick2, out var done1));
        Assert.True(done1.IsCompleted);
        Assert.False(coordinator.TrySample("second", tick2, out var done2));
        Assert.True(done2.IsCompleted);
        Assert.False(coordinator.Step(tick2));
        Assert.Equal(2, clock.Reads);
        Assert.Equal(0, coordinator.ActiveCount);
    }
}
