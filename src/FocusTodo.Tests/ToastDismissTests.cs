using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class ToastDismissTests
{
    [Theory]
    [InlineData(ToastKind.Normal, 3000)]
    [InlineData(ToastKind.Undo, 5000)]
    [InlineData(ToastKind.Error, 4000)]
    public void AutoDismissesExactlyAtKindDuration(ToastKind kind, int expectedMs)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        int dismissed = 0;
        var controller = new ToastDismissController(clock, () => dismissed++);

        Assert.False(controller.IsActive);
        Assert.False(controller.IsHovered);
        Assert.Equal(TimeSpan.Zero, controller.Remaining);

        controller.Show(kind);
        Assert.True(controller.IsActive);
        Assert.Equal(kind, controller.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), controller.Remaining);

        clock.Advance(TimeSpan.FromMilliseconds(expectedMs - 1));
        Assert.False(controller.Tick());
        Assert.True(controller.IsActive);
        Assert.Equal(TimeSpan.FromMilliseconds(1), controller.Remaining);
        Assert.Equal(0, dismissed);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(controller.Tick());
        Assert.False(controller.IsActive);
        Assert.False(controller.IsHovered);
        Assert.Equal(TimeSpan.Zero, controller.Remaining);
        Assert.Equal(1, dismissed);

        // Subsequent ticks after dismiss are no-ops.
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(controller.Tick());
        Assert.Equal(1, dismissed);
    }

    [Fact]
    public void HoverFreezesRemainingTimeAndResumesPreciselyAfterPointerExit()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        int dismissed = 0;
        var controller = new ToastDismissController(clock, () => dismissed++);

        controller.Show(ToastKind.Normal);
        clock.Advance(TimeSpan.FromMilliseconds(1200));
        controller.OnPointerEntered();

        Assert.True(controller.IsActive);
        Assert.True(controller.IsHovered);
        Assert.Equal(TimeSpan.FromMilliseconds(1800), controller.Remaining);

        // Waiting 10s while hovered must not dismiss or decrease remaining time.
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(controller.Tick());
        Assert.True(controller.IsActive);
        Assert.True(controller.IsHovered);
        Assert.Equal(TimeSpan.FromMilliseconds(1800), controller.Remaining);
        Assert.Equal(0, dismissed);

        // Redundant enter calls keep frozen time intact.
        controller.OnPointerEntered();
        Assert.Equal(TimeSpan.FromMilliseconds(1800), controller.Remaining);

        // Exiting resumes countdown from frozen 1800ms.
        controller.OnPointerExited();
        Assert.False(controller.IsHovered);
        Assert.Equal(TimeSpan.FromMilliseconds(1800), controller.Remaining);

        clock.Advance(TimeSpan.FromMilliseconds(1799));
        Assert.False(controller.Tick());
        Assert.True(controller.IsActive);
        Assert.Equal(TimeSpan.FromMilliseconds(1), controller.Remaining);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(controller.Tick());
        Assert.False(controller.IsActive);
        Assert.Equal(1, dismissed);
    }

    [Fact]
    public void OverwritingToastResetsFullDurationAndPreservesHoverPauseUntilExit()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        int dismissed = 0;
        var controller = new ToastDismissController(clock, () => dismissed++);

        // Non-hovered overwrite: Normal 3s -> after 2500ms overwrite with Error 4s -> full 4000ms.
        controller.Show(ToastKind.Normal);
        clock.Advance(TimeSpan.FromMilliseconds(2500));
        controller.Show(ToastKind.Error);
        Assert.Equal(ToastKind.Error, controller.Kind);
        Assert.False(controller.IsHovered);
        Assert.Equal(TimeSpan.FromMilliseconds(4000), controller.Remaining);

        clock.Advance(TimeSpan.FromMilliseconds(1500));
        Assert.False(controller.Tick());
        Assert.Equal(TimeSpan.FromMilliseconds(2500), controller.Remaining);

        // Hover, then overwrite with Undo 5s -> resets to full 5000ms AND stays paused.
        controller.OnPointerEntered();
        Assert.True(controller.IsHovered);
        controller.Show(ToastKind.Undo);
        Assert.True(controller.IsActive);
        Assert.True(controller.IsHovered);
        Assert.Equal(ToastKind.Undo, controller.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(5000), controller.Remaining);

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(controller.Tick());
        Assert.True(controller.IsActive);
        Assert.Equal(TimeSpan.FromMilliseconds(5000), controller.Remaining);

        // Pointer leaves -> full 5000ms countdown begins now.
        controller.OnPointerExited();
        Assert.False(controller.IsHovered);
        clock.Advance(TimeSpan.FromMilliseconds(4999));
        Assert.False(controller.Tick());
        Assert.True(controller.IsActive);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(controller.Tick());
        Assert.False(controller.IsActive);
        Assert.Equal(1, dismissed);
    }

    [Fact]
    public void ManualDismissResetsActiveAndHoverStateSoNextToastStartsCleanly()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));
        int dismissed = 0;
        var controller = new ToastDismissController(clock, () => dismissed++);

        controller.Show(ToastKind.Undo);
        clock.Advance(TimeSpan.FromMilliseconds(1000));
        controller.OnPointerEntered();
        Assert.True(controller.IsHovered);

        controller.Dismiss();
        Assert.False(controller.IsActive);
        Assert.False(controller.IsHovered);
        Assert.Equal(TimeSpan.Zero, controller.Remaining);
        Assert.Equal(0, dismissed);

        // Hover event while hidden must not leak into the next toast.
        controller.OnPointerEntered();
        Assert.False(controller.IsHovered);

        controller.Show(ToastKind.Normal);
        Assert.True(controller.IsActive);
        Assert.False(controller.IsHovered);
        Assert.Equal(TimeSpan.FromMilliseconds(3000), controller.Remaining);

        clock.Advance(TimeSpan.FromMilliseconds(3000));
        Assert.True(controller.Tick());
        Assert.False(controller.IsActive);
        Assert.Equal(1, dismissed);
    }
}
