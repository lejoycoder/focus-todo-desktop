using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class RightClickSlashTests
{
    private static readonly SlashRowTarget[] ThreeOpenRows =
    [
        new("r1", new SliceRect(28, 10, 700, 60), IsDone: false),
        new("r2", new SliceRect(28, 70, 700, 60), IsDone: false),
        new("r3", new SliceRect(28, 130, 700, 60), IsDone: false)
    ];

    [Fact]
    public void ShortRightClickOrSmallJitterDoesNotTriggerOrShowTrail()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);

        recognizer.Begin(new SlicePoint(120, 40));
        var hits1 = recognizer.Move(new SlicePoint(124, 42), ThreeOpenRows);
        Assert.Empty(hits1);
        Assert.False(recognizer.HasVisibleTrail);

        // Move 35px inside row (< 42px in-row threshold, did not cross row) -> shows trail, still no trigger.
        clock.Advance(TimeSpan.FromMilliseconds(20));
        var hits2 = recognizer.Move(new SlicePoint(155, 42), ThreeOpenRows);
        Assert.Empty(hits2);
        Assert.True(recognizer.HasVisibleTrail);

        recognizer.End();
        Assert.False(recognizer.IsTracking);
    }

    [Fact]
    public void HorizontalSwipeInsideSingleOpenRowTriggersAtThresholdAndNeverDoubleTriggers()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);

        recognizer.Begin(new SlicePoint(100, 40));
        Assert.Empty(recognizer.Move(new SlicePoint(130, 42), ThreeOpenRows)); // 30px < 42px

        clock.Advance(TimeSpan.FromMilliseconds(16));
        var hits = recognizer.Move(new SlicePoint(150, 44), ThreeOpenRows); // total ~50px >= 42px
        var hit = Assert.Single(hits);
        Assert.Equal("r1", hit.TodoId);
        Assert.Equal(1, hit.SlashDirection);
        Assert.InRange(hit.Dx, 45, 55);

        // Dragging back and forth across the same row must never trigger it a second time.
        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.Empty(recognizer.Move(new SlicePoint(80, 40), ThreeOpenRows));
        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.Empty(recognizer.Move(new SlicePoint(260, 40), ThreeOpenRows));
    }

    [Fact]
    public void FirstCrossedRowLocksUntilReleaseEvenWhenRowsMove()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);

        // Single huge pointer jump from above r1 diagonally down-right past r3.
        recognizer.Begin(new SlicePoint(120, 0));
        clock.Advance(TimeSpan.FromMilliseconds(16));
        var hits = recognizer.Move(new SlicePoint(560, 200), ThreeOpenRows);

        Assert.Equal("r1", Assert.Single(hits).TodoId);
        var trail = recognizer.GetTrailSnapshot();
        Assert.Empty(recognizer.Move(new(120, 0), ThreeOpenRows));
        Assert.Equal(trail, recognizer.GetTrailSnapshot());
        recognizer.End();
        recognizer.Begin(new(560, 200));
        Assert.Equal("r3", Assert.Single(recognizer.Move(new(120, 0), ThreeOpenRows)).TodoId);
        Assert.Empty(recognizer.Move(new(560, 0), [new("new", new(0, 0, 700, 60), false)]));
    }

    [Fact]
    public void DiagonalFullCrossTriggersAtLower24PxThresholdOnCompactRow()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);
        SlashRowTarget[] compact = [new("compact", new SliceRect(20, 100, 500, 28), IsDone: false)];

        // Crosses from top edge (y=100) to bottom edge (y=128) diagonally (~30px >= 24px, < 42px).
        recognizer.Begin(new SlicePoint(190, 90));
        clock.Advance(TimeSpan.FromMilliseconds(16));
        var hits = recognizer.Move(new SlicePoint(210, 138), compact);

        var hit = Assert.Single(hits);
        Assert.Equal("compact", hit.TodoId);
    }

    [Fact]
    public void ShallowDipIntoSameEdgeAndBackOutDoesNotCountAsFullCross()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);

        // Enters top edge of r1 by 10px, moves horizontally 15px, exits top edge -> ~28px total, NOT full cross and < 42px.
        recognizer.Begin(new SlicePoint(100, 0));
        Assert.Empty(recognizer.Move(new SlicePoint(108, 20), ThreeOpenRows));
        Assert.Empty(recognizer.Move(new SlicePoint(120, 0), ThreeOpenRows));
    }

    [Fact]
    public void CompletedRowsAreIgnoredAndTrailFadesCleanlyAfterRelease()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);
        SlashRowTarget[] mixed =
        [
            new("open1", new SliceRect(28, 10, 700, 60), IsDone: false),
            new("done1", new SliceRect(28, 70, 700, 60), IsDone: true),
            new("open2", new SliceRect(28, 130, 700, 60), IsDone: false)
        ];

        recognizer.Begin(new SlicePoint(600, 0));
        clock.Advance(TimeSpan.FromMilliseconds(16));
        var hits = recognizer.Move(new SlicePoint(100, 200), mixed);

        Assert.Equal("open1", Assert.Single(hits).TodoId);
        Assert.All(hits, h => Assert.Equal(-1, h.SlashDirection));

        recognizer.End();
        Assert.True(recognizer.HasVisibleTrail);

        // Trail dissipates cleanly after TrailFadeDurationMs
        clock.Advance(TimeSpan.FromMilliseconds(RightClickSlashRecognizer.TrailFadeDurationMs + 20));
        recognizer.PruneTrail();
        Assert.False(recognizer.HasVisibleTrail);
        Assert.Empty(recognizer.GetTrailSnapshot());
    }

    [Fact]
    public void CancelClearsActiveTrackingAndTrailImmediately()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);

        recognizer.Begin(new SlicePoint(100, 40));
        recognizer.Move(new SlicePoint(200, 40), ThreeOpenRows);
        Assert.True(recognizer.IsTracking);
        Assert.True(recognizer.HasVisibleTrail);

        recognizer.Cancel();
        Assert.False(recognizer.IsTracking);
        Assert.False(recognizer.HasVisibleTrail);
        Assert.Empty(recognizer.GetTrailSnapshot());
    }

    [Fact]
    public void HoldingRightButtonPastTrailFadeAndResumingDragDoesNotThrowAndResumesTrailAndHits()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);

        recognizer.Begin(new SlicePoint(100, 40));
        Assert.Empty(recognizer.Move(new SlicePoint(120, 40), ThreeOpenRows));
        Assert.True(recognizer.HasVisibleTrail);

        // Pause longer than TrailFadeDurationMs and prune so the trail empties while right button stays held.
        clock.Advance(TimeSpan.FromMilliseconds(RightClickSlashRecognizer.TrailFadeDurationMs + 20));
        recognizer.PruneTrail();
        Assert.True(recognizer.IsTracking);
        Assert.False(recognizer.HasVisibleTrail);

        // Resuming drag must not throw ArgumentOutOfRangeException and must cleanly rebuild the trail.
        var hitsAfterPrune = recognizer.Move(new SlicePoint(136, 40), ThreeOpenRows);
        Assert.Empty(hitsAfterPrune);
        Assert.True(recognizer.HasVisibleTrail);
        var resumedSnapshot = recognizer.GetTrailSnapshot();
        Assert.Equal(2, resumedSnapshot.Count);
        Assert.Equal(new SlicePoint(120, 40), resumedSnapshot[0].Point);
        Assert.Equal(new SlicePoint(136, 40), resumedSnapshot[1].Point);

        // Pause again without explicit PruneTrail call, then swipe far enough to complete r1.
        clock.Advance(TimeSpan.FromMilliseconds(RightClickSlashRecognizer.TrailFadeDurationMs + 20));
        var hits = recognizer.Move(new SlicePoint(165, 40), ThreeOpenRows);
        var hit = Assert.Single(hits);
        Assert.Equal("r1", hit.TodoId);
        Assert.True(recognizer.HasVisibleTrail);

        // After a hit even a long pause cannot reactivate the trail.
        clock.Advance(TimeSpan.FromMilliseconds(RightClickSlashRecognizer.TrailFadeDurationMs + 20));
        recognizer.PruneTrail();
        Assert.Empty(recognizer.Move(new SlicePoint(166, 40), ThreeOpenRows));
        Assert.Empty(recognizer.Move(new SlicePoint(167, 40), ThreeOpenRows));
        Assert.False(recognizer.HasVisibleTrail);
    }

    [Fact]
    public void ViewportBoundsClipsGesturePathAndComputesAnchorFromFullRowOrigin()
    {
        var clock = new FakeTimeProvider();
        var recognizer = new RightClickSlashRecognizer(clock);
        var viewport = new SliceRect(0, 0, 800, 300);

        // Row 1 is completely above viewport; Row 2 is partially scrolled above top edge (full Y=[-20,40], visible Y=[0,40]).
        SlashRowTarget[] targets =
        [
            new("offscreen", new SliceRect(28, -80, 700, 50), IsDone: false),
            new("partial", Bounds: new SliceRect(28, 0, 700, 40), IsDone: false, RowBounds: new SliceRect(28, -20, 700, 60))
        ];

        // Swiping completely outside the viewport across offscreen row must never trigger.
        recognizer.Begin(new SlicePoint(100, 10));
        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.Empty(recognizer.Move(new SlicePoint(100, -55), targets, viewport));
        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.Empty(recognizer.Move(new SlicePoint(260, -55), targets, viewport));

        // Swiping horizontally through the visible part of partial row at Y=15 -> localAnchor.Y = 15 - (-20) = 35.
        recognizer.Begin(new SlicePoint(100, 15));
        clock.Advance(TimeSpan.FromMilliseconds(16));
        var hits = recognizer.Move(new SlicePoint(200, 15), targets, viewport);
        var hit = Assert.Single(hits);
        Assert.Equal("partial", hit.TodoId);
        Assert.Equal(35.0, hit.LocalAnchor.Y, precision: 2);
    }
}
