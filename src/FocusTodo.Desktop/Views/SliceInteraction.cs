using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Core;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private SliceAnimationCoordinator? sliceCoordinator;
    private RightClickSlashRecognizer? slashRecognizer;
    private DispatcherTimer? sliceTimer;
    private readonly Dictionary<string, Border> activeSlotSpacers = new(StringComparer.Ordinal);
    private readonly HashSet<string> completingIds = new(StringComparer.Ordinal);
    private IPointer? rightSlashPointer;

    public IMotionPreference MotionPreference { get; set; } = new WindowsMotionPreference();
    public SliceSoundController SoundPlayer { get; set; } = SliceSoundController.Silent;
    internal bool OwnsSoundPlayer { get; set; }

    public int ActiveSliceCount => sliceCoordinator?.ActiveSlices.Count ?? 0;

    private void SetupSliceEffects()
    {
        sliceCoordinator = new SliceAnimationCoordinator(vm.Clock);
        slashRecognizer = new RightClickSlashRecognizer(vm.Clock);
        SliceOverlay.Bind(sliceCoordinator, slashRecognizer);

        sliceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(8) };
        sliceTimer.Tick += (_, _) => StepSliceAnimations();

        Scroller.ScrollChanged += (_, _) =>
        {
            SliceOverlay.ScrollOffsetY = Scroller.Offset.Y;
            if (ActiveSliceCount > 0) SliceOverlay.InvalidateVisual();
        };

        ListHostGrid.AddHandler(PointerPressedEvent, OnRightSlashPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        ListHostGrid.AddHandler(PointerMovedEvent, OnRightSlashMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        ListHostGrid.AddHandler(PointerReleasedEvent, OnRightSlashReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        ListHostGrid.AddHandler(PointerCaptureLostEvent, (_, e) =>
        {
            if (e.Source == ListHostGrid) CancelRightSlash();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public void StepSliceAnimations()
    {
        if (sliceCoordinator == null || slashRecognizer == null) return;

        bool anyRemoved = sliceCoordinator.Tick();
        slashRecognizer.PruneTrail();

        SliceOverlay.ScrollOffsetY = Scroller.Offset.Y;

        // Update live slot collapse spacers smoothly without re-rendering Cards
        var liveIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slice in sliceCoordinator.ActiveSlices)
        {
            liveIds.Add(slice.TodoId);
            if (activeSlotSpacers.TryGetValue(slice.TodoId, out var spacer))
            {
                spacer.Height = Math.Max(0, slice.CurrentState.SlotHeight);
                spacer.IsVisible = slice.CurrentState.SlotHeight > 0.5;
            }
        }

        if (activeSlotSpacers.Count > 0)
        {
            foreach (var finishedId in activeSlotSpacers.Keys.Where(id => !liveIds.Contains(id)).ToArray())
            {
                var spacer = activeSlotSpacers[finishedId];
                Cards.Children.Remove(spacer);
                activeSlotSpacers.Remove(finishedId);
            }
        }

        UpdateComboBadgeVisual();
        SliceOverlay.InvalidateVisual();

        // If the final open item finished dissolving and list is now completely empty, show empty state cleanly.
        if (anyRemoved && sliceCoordinator.ActiveSlices.Count == 0 && !vm.ArchivedOnly &&
            vm.ActiveSmartView != SmartView.TodayDone && !vm.Open.Any() && !vm.Completed.Any())
        {
            Render();
        }

        if (!sliceCoordinator.HasActiveEffects && !slashRecognizer.HasActiveOrFadingTrail)
            sliceTimer?.Stop();
    }

    private void UpdateComboBadgeVisual()
    {
        if (sliceCoordinator == null) return;
        bool visible = sliceCoordinator.ComboVisible;
        string text = visible ? $"连斩 ×{sliceCoordinator.ComboCount}" : "";
        double opacity = visible ? sliceCoordinator.ComboOpacity : 0.0;

        bool drawerMode = IsDrawerMode;
        ComboBadge.IsVisible = visible && !drawerMode;
        ComboBadge.Opacity = opacity;
        if (visible && !drawerMode) ComboBadgeText.Text = text;

        DrawerComboBadge.IsVisible = visible && drawerMode;
        DrawerComboBadge.Opacity = opacity;
        if (visible && drawerMode) DrawerComboBadgeText.Text = text;
    }

    private void EnsureSliceTimerRunning()
    {
        if (sliceTimer != null && !sliceTimer.IsEnabled)
            sliceTimer.Start();
    }

    internal void CancelAllSliceEffects()
    {
        CancelRightSlash();
        sliceTimer?.Stop();
        sliceCoordinator?.CancelAll();
        foreach (var spacer in activeSlotSpacers.Values)
            Cards.Children.Remove(spacer);
        activeSlotSpacers.Clear();
        UpdateComboBadgeVisual();
        SliceOverlay.InvalidateVisual();
    }

    private void DisposeSliceEffects()
    {
        CancelAllSliceEffects();
        sliceCoordinator?.Dispose();
        if (OwnsSoundPlayer)
        {
            SoundPlayer.Dispose();
            SoundPlayer = SliceSoundController.Silent;
            OwnsSoundPlayer = false;
        }
    }

    private Task OnTodoCheckboxClickedAsync(Border card, Todo item)
    {
        if (item.Done)
            return Run(() => vm.ToggleDoneAsync(item));
        return CompleteTodoWithSliceAsync(card, item, slashHit: null);
    }

    private async Task CompleteTodoWithSliceAsync(Border card, Todo item, SlashHit? slashHit)
    {
        if (item.Done) return;
        if (!completingIds.Add(item.Id)) return;

        try
        {
            // Sound is independently gated by CompleteSliceSoundEnabled (even when animation is off / reduced motion).
            SoundPlayer.PlayIfEnabled(vm.Settings.CompleteSliceSoundEnabled);

            bool shouldAnimate = sliceCoordinator != null &&
                                 vm.Settings.CompleteSliceAnimationEnabled &&
                                 !MotionPreference.PrefersReducedMotion;
            if (shouldAnimate)
                TryCaptureAndLaunchSlice(card, item, slashHit);

            // Persist store.json immediately — never wait for the slice animation to finish.
            await Run(() => vm.ToggleDoneAsync(item));
        }
        finally
        {
            completingIds.Remove(item.Id);
        }
    }

    private void TryCaptureAndLaunchSlice(Border card, Todo item, SlashHit? slashHit)
    {
        if (sliceCoordinator == null) return;
        var size = card.Bounds.Size;
        if (size.Width < 2 || size.Height < 2) return;

        var origin = card.TranslatePoint(new Point(0, 0), SliceOverlay);
        if (origin is not { } topLeft) return;

        // Show the satisfied cobalt check mark inside the captured slice snapshot.
        var checkBox = card.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => c.Name == "Complete");
        if (checkBox != null)
        {
            if (checkBox.IsChecked != true) checkBox.IsChecked = true;
            checkBox.ApplyTemplate();
            checkBox.UpdateLayout();
        }
        card.UpdateLayout();

        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (!double.IsFinite(scale) || scale <= 0) scale = 1.0;
        double captureScale = Math.Max(scale, 1.5);

        var pixelSize = PixelSize.FromSize(new Size(Math.Ceiling(size.Width), Math.Ceiling(size.Height)), captureScale);
        if (pixelSize.Width <= 0 || pixelSize.Height <= 0) return;

        RenderTargetBitmap? bitmap = null;
        card.Classes.Add("slice-capture");
        try
        {
            card.UpdateLayout();
            bitmap = new RenderTargetBitmap(pixelSize, new Vector(96.0 * captureScale, 96.0 * captureScale));
            bitmap.Render(card);
        }
        catch
        {
            bitmap?.Dispose();
            return;
        }
        finally
        {
            card.Classes.Remove("slice-capture");
        }

        var cut = slashHit is { } hit
            ? SliceAnimationEngine.CreateGestureCut(
                size.Width, size.Height, hit.LocalAnchor, hit.Dx, hit.Dy,
                sparkSeed: sliceCoordinator.NextSequenceIndex() * 31 + 7)
            : SliceAnimationEngine.CreateCenterCut(
                size.Width, size.Height, sliceCoordinator.NextSequenceIndex());

        var openIds = vm.Open.Select(t => t.Id).ToList();
        int idx = openIds.IndexOf(item.Id);
        var followingIds = idx >= 0 && idx + 1 < openIds.Count
            ? openIds.GetRange(idx + 1, openIds.Count - idx - 1)
            : new List<string>();
        bool hasBottomHairline = idx >= 0 && idx + 1 < openIds.Count;

        var asset = new SliceVisualAsset(
            bitmap,
            SliceVisualAsset.BuildPolygonGeometry(cut.UpperClip),
            SliceVisualAsset.BuildPolygonGeometry(cut.LowerClip),
            hasBottomHairline,
            hairlineLeftInset: IsDrawerMode ? 30 : 38,
            hairlineRightInset: IsDrawerMode ? 6 : 10);

        bool started = sliceCoordinator.TryStartSlice(
            todoId: item.Id,
            bounds: new SliceRect(topLeft.X, topLeft.Y, size.Width, size.Height),
            followingOpenIds: followingIds,
            initialScrollOffsetY: Scroller.Offset.Y,
            cut: cut,
            resource: asset,
            animationEnabled: vm.Settings.CompleteSliceAnimationEnabled,
            prefersReducedMotion: MotionPreference.PrefersReducedMotion);

        if (started)
        {
            SliceOverlay.ScrollOffsetY = Scroller.Offset.Y;
            UpdateComboBadgeVisual();
            SliceOverlay.InvalidateVisual();
            EnsureSliceTimerRunning();
        }
    }

    private Border CreateSlotSpacer(ActiveSlice slice)
    {
        var spacer = new Border
        {
            Height = Math.Max(0, slice.CurrentState.SlotHeight),
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
            Tag = slice.TodoId
        };
        activeSlotSpacers[slice.TodoId] = spacer;
        return spacer;
    }

    private void RenderOpenWithActiveSliceSpacers(IReadOnlyList<Todo> openItems)
    {
        activeSlotSpacers.Clear();

        var openIdSet = new HashSet<string>(openItems.Select(t => t.Id), StringComparer.Ordinal);
        Dictionary<string, List<ActiveSlice>>? beforeMap = null;
        List<ActiveSlice>? tailSpacers = null;

        if (sliceCoordinator != null && sliceCoordinator.ActiveSlices.Count > 0)
        {
            foreach (var slice in sliceCoordinator.ActiveSlices)
            {
                // Skip spacer while the todo is still in Open (awaiting disk write); the card itself holds space invisibly.
                if (openIdSet.Contains(slice.TodoId) || slice.CurrentState.SlotHeight <= 0.5) continue;
                string? anchor = null;
                foreach (var nextId in slice.FollowingOpenIds)
                {
                    if (openIdSet.Contains(nextId))
                    {
                        anchor = nextId;
                        break;
                    }
                }
                if (anchor != null)
                {
                    beforeMap ??= new(StringComparer.Ordinal);
                    if (!beforeMap.TryGetValue(anchor, out var list))
                        beforeMap[anchor] = list = [];
                    list.Add(slice);
                }
                else
                {
                    tailSpacers ??= [];
                    tailSpacers.Add(slice);
                }
            }
        }

        bool hasPreviousRow = false;
        for (int i = 0; i < openItems.Count; i++)
        {
            var todo = openItems[i];
            if (beforeMap != null && beforeMap.TryGetValue(todo.Id, out var leadingSpacers))
            {
                foreach (var slice in leadingSpacers)
                    Cards.Children.Add(CreateSlotSpacer(slice));
            }
            var card = Card(todo);
            if (sliceCoordinator?.HasActiveSlice(todo.Id) == true)
            {
                card.Opacity = 0;
                card.IsHitTestVisible = false;
            }
            AddHairlineRow(card, hasPreviousRow);
            hasPreviousRow = true;
        }

        if (tailSpacers != null)
        {
            foreach (var slice in tailSpacers)
                Cards.Children.Add(CreateSlotSpacer(slice));
        }
    }

    private void OnRightSlashPressed(object? sender, PointerPressedEventArgs e)
    {
        if (slashRecognizer == null || Overlay.IsVisible) return;
        if (!e.GetCurrentPoint(ListHostGrid).Properties.IsRightButtonPressed) return;
        if (e.Source is TextBox) return;

        ClearCardDrag();
        var pos = e.GetPosition(SliceOverlay);
        slashRecognizer.Begin(new SlicePoint(pos.X, pos.Y));
        rightSlashPointer = e.Pointer;
        e.Pointer.Capture(ListHostGrid);
        e.Handled = true;
    }

    private void OnRightSlashMoved(object? sender, PointerEventArgs e)
    {
        if (slashRecognizer == null || !slashRecognizer.IsTracking) return;
        if (!e.GetCurrentPoint(ListHostGrid).Properties.IsRightButtonPressed)
        {
            EndRightSlash(e.Pointer);
            return;
        }

        var pos = e.GetPosition(SliceOverlay);
        var targets = CollectOpenSlashTargets(out var cardById);
        var hits = slashRecognizer.Move(new SlicePoint(pos.X, pos.Y), targets);

        if (slashRecognizer.HasVisibleTrail)
        {
            SliceOverlay.InvalidateVisual();
            EnsureSliceTimerRunning();
        }

        if (hits.Count > 0)
        {
            foreach (var hit in hits)
            {
                if (cardById.TryGetValue(hit.TodoId, out var pair))
                    _ = CompleteTodoWithSliceAsync(pair.Card, pair.Todo, hit);
            }
        }
        e.Handled = true;
    }

    private void OnRightSlashReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (slashRecognizer == null || !slashRecognizer.IsTracking) return;
        EndRightSlash(e.Pointer);
        e.Handled = true;
    }

    private void EndRightSlash(IPointer? pointer)
    {
        var activePtr = pointer ?? rightSlashPointer;
        rightSlashPointer = null;
        if (activePtr != null && ReferenceEquals(activePtr.Captured, ListHostGrid))
            activePtr.Capture(null);

        if (slashRecognizer == null) return;
        slashRecognizer.End();
        if (slashRecognizer.HasActiveOrFadingTrail)
            EnsureSliceTimerRunning();
        SliceOverlay.InvalidateVisual();
    }

    private void CancelRightSlash()
    {
        var activePtr = rightSlashPointer;
        rightSlashPointer = null;
        if (activePtr != null && ReferenceEquals(activePtr.Captured, ListHostGrid))
            activePtr.Capture(null);
        slashRecognizer?.Cancel();
        SliceOverlay.InvalidateVisual();
    }

    private List<SlashRowTarget> CollectOpenSlashTargets(out Dictionary<string, (Border Card, Todo Todo)> cardById)
    {
        var targets = new List<SlashRowTarget>();
        cardById = new Dictionary<string, (Border Card, Todo Todo)>(StringComparer.Ordinal);
        if (vm.ArchivedOnly || vm.ActiveSmartView == SmartView.TodayDone)
            return targets;

        foreach (var child in Cards.Children)
        {
            if (child is not Border card || card.Tag is not Todo todo) continue;
            if (card.Bounds.Width < 2 || card.Bounds.Height < 2) continue;
            var pt = card.TranslatePoint(new Point(0, 0), SliceOverlay);
            if (pt is not { } origin) continue;

            bool alreadyCompleting = todo.Done || completingIds.Contains(todo.Id);
            targets.Add(new SlashRowTarget(
                todo.Id,
                new SliceRect(origin.X, origin.Y, card.Bounds.Width, card.Bounds.Height),
                IsDone: alreadyCompleting));
            if (!alreadyCompleting)
                cardById[todo.Id] = (card, todo);
        }
        return targets;
    }
}
