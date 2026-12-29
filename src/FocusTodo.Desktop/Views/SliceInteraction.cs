using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Core;
using FocusTodo.Desktop.Platform;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private sealed record SliceGroupAnchor(
        TodoGroupSection Section, double HeaderHeight, Thickness HeaderMargin, IReadOnlyList<string> FollowingGroupKeys)
    {
        public string GroupKey => Section.GroupKey;
        public double HeaderExtent => HeaderHeight + HeaderMargin.Top + HeaderMargin.Bottom;
    }

    private sealed record CollapsingGroupHeader(
        Border Header, double HeaderExtent, Border? TrailingGap, double GapExtent,
        Button? FollowingFirstHeader, IReadOnlyList<ActiveSlice> Slices);

    private SliceAnimationCoordinator? sliceCoordinator;
    private RightClickSlashRecognizer? slashRecognizer;
    private DispatcherTimer? sliceTimer;
    private readonly Dictionary<string, Border> activeSlotSpacers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> sliceHiddenCards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SliceGroupAnchor> sliceGroupAnchors = new(StringComparer.Ordinal);
    private readonly List<CollapsingGroupHeader> collapsingGroupHeaders = [];
    private readonly HashSet<string> completingIds = new(StringComparer.Ordinal);
    private IPointer? rightSlashPointer;

    public IMotionPreference MotionPreference { get; set; } = new WindowsMotionPreference();
    public SliceSoundController SoundPlayer { get; set; } = SliceSoundController.Silent;
    internal bool OwnsSoundPlayer { get; set; }

    public int ActiveSliceCount => sliceCoordinator?.ActiveSlices.Count ?? 0;
    internal IReadOnlyList<ActiveSlice> ActiveSlices => sliceCoordinator?.ActiveSlices ?? [];

    private bool ShouldShowSliceVisuals =>
        vm.Settings.CompleteSliceAnimationEnabled && !MotionPreference.PrefersReducedMotion;

    private bool HasVisibleOrFadingTrailWork =>
        ShouldShowSliceVisuals && slashRecognizer?.HasActiveOrFadingTrail == true;

    private void SetupSliceEffects()
    {
        sliceCoordinator = new SliceAnimationCoordinator(vm.Clock);
        slashRecognizer = new RightClickSlashRecognizer(vm.Clock);
        SliceOverlay.Bind(sliceCoordinator, slashRecognizer, () => ShouldShowSliceVisuals);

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

    private static bool TryExtractTodoCard(Control child, out Border card, out Todo todo)
    {
        if (child is Border direct && direct.Tag is Todo directTodo)
        {
            card = direct;
            todo = directTodo;
            return true;
        }
        if (child is EnterClipDecorator { Child: Border wrapped } && wrapped.Tag is Todo wrappedTodo)
        {
            card = wrapped;
            todo = wrappedTodo;
            return true;
        }
        card = null!;
        todo = null!;
        return false;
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
        if (sliceGroupAnchors.Count > 0)
        {
            foreach (var finishedId in sliceGroupAnchors.Keys.Where(id => !liveIds.Contains(id)).ToArray())
                sliceGroupAnchors.Remove(finishedId);
        }
        UpdateCollapsingGroupHeaders();

        if (sliceHiddenCards.Count > 0)
        {
            foreach (var finishedId in sliceHiddenCards.Keys
                .Where(id => !liveIds.Contains(id) && !completingIds.Contains(id))
                .ToArray())
            {
                var card = sliceHiddenCards[finishedId];
                sliceHiddenCards.Remove(finishedId);
                if (!activeEnterRows.ContainsKey(finishedId))
                    card.Opacity = 1.0;
                card.IsHitTestVisible = true;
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

        if (!sliceCoordinator.HasActiveEffects && !HasVisibleOrFadingTrailWork)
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

    private void CancelSliceForTodo(string todoId)
    {
        bool cancelled = sliceCoordinator?.CancelSlice(todoId) == true;
        if (activeSlotSpacers.Remove(todoId, out var spacer))
        {
            Cards.Children.Remove(spacer);
            UpdateCollapsingGroupHeaders();
        }
        sliceGroupAnchors.Remove(todoId);

        if (sliceHiddenCards.Remove(todoId, out var hiddenCard))
        {
            if (!activeEnterRows.ContainsKey(todoId))
                hiddenCard.Opacity = 1.0;
            hiddenCard.IsHitTestVisible = true;
        }

        if (cancelled)
        {
            UpdateComboBadgeVisual();
            SliceOverlay.InvalidateVisual();
            if (sliceCoordinator != null &&
                !sliceCoordinator.HasActiveEffects && !HasVisibleOrFadingTrailWork)
            {
                sliceTimer?.Stop();
            }
        }
    }

    internal void CancelAllSliceEffects()
    {
        CancelRightSlash();
        sliceTimer?.Stop();
        sliceCoordinator?.CancelAll();
        foreach (var spacer in activeSlotSpacers.Values)
            Cards.Children.Remove(spacer);
        activeSlotSpacers.Clear();
        foreach (var (id, hiddenCard) in sliceHiddenCards)
        {
            if (!activeEnterRows.ContainsKey(id))
                hiddenCard.Opacity = 1.0;
            hiddenCard.IsHitTestVisible = true;
        }
        sliceHiddenCards.Clear();
        UpdateCollapsingGroupHeaders();
        sliceGroupAnchors.Clear();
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
        {
            CancelSliceForTodo(item.Id);
            return Run(() => vm.ToggleDoneAsync(item));
        }
        return CompleteTodoWithSliceAsync(card, item, slashHit: null);
    }

    private async Task CompleteTodoWithSliceAsync(Border card, Todo item, SlashHit? slashHit)
    {
        if (item.Done) return;
        if (!completingIds.Add(item.Id)) return;

        try
        {
            // Cancel any in-flight enter animation and restore full natural height/opacity/background before capturing slice bitmap.
            CancelEnterForTodo(item.Id, forceLayout: true);

            // Sound is independently gated by CompleteSliceSoundEnabled (even when animation is off / reduced motion).
            SoundPlayer.PlayIfEnabled(vm.Settings.CompleteSliceSoundEnabled);

            bool shouldAnimate = sliceCoordinator != null && ShouldShowSliceVisuals;
            if (shouldAnimate)
                TryCaptureAndLaunchSlice(card, item, slashHit);

            // Persist store.json immediately — never wait for the slice animation to finish.
            await Run(() => vm.ToggleDoneAsync(item));
        }
        finally
        {
            completingIds.Remove(item.Id);
            if (vm.Store.Todos.Any(t => string.Equals(t.Id, item.Id, StringComparison.Ordinal) && !t.Done))
                CancelSliceForTodo(item.Id);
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

        List<string> followingIds;
        bool hasBottomHairline;
        SliceGroupAnchor? groupAnchor = null;

        if (vm.IsGroupedByCategory)
        {
            var groups = vm.OpenGroups;
            followingIds = [];
            hasBottomHairline = false;
            for (int g = 0; g < groups.Count; g++)
            {
                var section = groups[g];
                int idx = -1;
                for (int i = 0; i < section.Items.Count; i++)
                {
                    if (string.Equals(section.Items[i].Id, item.Id, StringComparison.Ordinal))
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx < 0) continue;

                for (int k = idx + 1; k < section.Items.Count; k++)
                    followingIds.Add(section.Items[k].Id);
                hasBottomHairline = followingIds.Count > 0;

                var nextGroupKeys = new List<string>(Math.Max(0, groups.Count - g - 1));
                for (int ng = g + 1; ng < groups.Count; ng++)
                    nextGroupKeys.Add(groups[ng].GroupKey);
                var header = Cards.Children.OfType<Button>().FirstOrDefault(
                    button => button.Tag is CategoryGroupHeaderTag tag && tag.GroupKey == section.GroupKey);
                groupAnchor = new SliceGroupAnchor(section, header?.Bounds.Height ?? 0, header?.Margin ?? default, nextGroupKeys);
                break;
            }
        }
        else
        {
            var openIds = vm.Open.Select(t => t.Id).ToList();
            int idx = openIds.IndexOf(item.Id);
            followingIds = idx >= 0 && idx + 1 < openIds.Count
                ? openIds.GetRange(idx + 1, openIds.Count - idx - 1)
                : [];
            hasBottomHairline = idx >= 0 && idx + 1 < openIds.Count;
        }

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
            if (groupAnchor != null) sliceGroupAnchors[item.Id] = groupAnchor;
            else sliceGroupAnchors.Remove(item.Id);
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

    private void UpdateCollapsingGroupHeaders()
    {
        for (int i = collapsingGroupHeaders.Count - 1; i >= 0; i--)
        {
            var group = collapsingGroupHeaders[i];
            double? remaining = null;
            foreach (var slice in group.Slices)
            {
                if (activeSlotSpacers.ContainsKey(slice.TodoId))
                    remaining = Math.Max(remaining ?? 0, slice.CurrentState.SlotHeight / slice.Cut.Height);
            }
            if (group.FollowingFirstHeader is { } followingHeader)
            {
                var margin = followingHeader.Margin;
                followingHeader.Margin = new Thickness(margin.Left,
                    GroupHeaderTopMargin(true) + group.GapExtent * remaining.GetValueOrDefault(),
                    margin.Right, margin.Bottom);
            }
            if (remaining is not { } ratio)
            {
                Cards.Children.Remove(group.Header);
                if (group.TrailingGap != null) Cards.Children.Remove(group.TrailingGap);
                collapsingGroupHeaders.RemoveAt(i);
                continue;
            }

            group.Header.Height = group.HeaderExtent * ratio;
            group.Header.Opacity = ratio;
            if (group.TrailingGap != null) group.TrailingGap.Height = group.GapExtent * ratio;
        }
    }

    private void AddEmptiedGroupSlices(List<ActiveSlice> slices, double gapExtent, Button? followingFirstHeader = null)
    {
        // Several groups may share the same fallback anchor and empty in a different order than they render.
        var displayOrder = vm.Store.Lists.Select(list => TodoGroupSection.CategoryGroupKey(list.Id))
            .Prepend(TodoGroupSection.NeedsYouGroupKey)
            .Select((key, index) => (key, index))
            .ToDictionary(pair => pair.key, pair => pair.index, StringComparer.Ordinal);
        var groups = slices.GroupBy(slice => sliceGroupAnchors.GetValueOrDefault(slice.TodoId)?.GroupKey)
            .OrderBy(group => group.Key is { } key ? displayOrder.GetValueOrDefault(key, int.MaxValue) : int.MaxValue)
            .ToArray();
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var groupSlices = group.ToArray();
            if (group.Key == null)
            {
                foreach (var slice in groupSlices)
                    Cards.Children.Add(CreateSlotSpacer(slice));
                continue;
            }

            var anchor = sliceGroupAnchors[groupSlices[^1].TodoId];
            var header = BuildGroupSectionHeader(anchor.Section, collapsed: false, isFirst: false, IsDrawerMode,
                interactive: false);
            header.Height = anchor.HeaderHeight;
            header.Margin = anchor.HeaderMargin;
            header.VerticalAlignment = VerticalAlignment.Top;
            var host = new Border
            {
                ClipToBounds = true,
                IsHitTestVisible = false,
                Child = header
            };
            Cards.Children.Add(host);
            foreach (var slice in groupSlices)
                Cards.Children.Add(CreateSlotSpacer(slice));

            // Keep the live header's extra spacing in its margin so a subsequent cut can capture it.
            // The latest slice keeps that margin collapsing until the last leading group is gone.
            var compensatedHeader = groupSlices[^1] == slices[^1] ? followingFirstHeader : null;
            var gap = followingFirstHeader == null && gapExtent > 0 && i == groups.Length - 1
                ? new Border { IsHitTestVisible = false } : null;
            if (gap != null) Cards.Children.Add(gap);
            collapsingGroupHeaders.Add(new(host, anchor.HeaderExtent, gap, gapExtent, compensatedHeader, groupSlices));
        }
    }

    private void RenderOpenWithActiveSliceSpacers(IReadOnlyList<Todo> openItems)
    {
        activeSlotSpacers.Clear();
        sliceHiddenCards.Clear();
        collapsingGroupHeaders.Clear();

        var openIdSet = new HashSet<string>(openItems.Select(t => t.Id), StringComparer.Ordinal);
        BeginEnterRenderPass(openIdSet);
        if (sliceCoordinator != null && sliceCoordinator.ActiveSlices.Count > 0)
        {
            var reopenedIds = sliceCoordinator.ActiveSlices
                .Select(s => s.TodoId)
                .Where(id => openIdSet.Contains(id) && !completingIds.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (reopenedIds.Count > 0)
            {
                foreach (var id in reopenedIds)
                {
                    sliceCoordinator.CancelSlice(id);
                    sliceGroupAnchors.Remove(id);
                }
                UpdateComboBadgeVisual();
                SliceOverlay.InvalidateVisual();
                if (!sliceCoordinator.HasActiveEffects && !HasVisibleOrFadingTrailWork)
                    sliceTimer?.Stop();
            }
        }

        if (vm.IsGroupedByCategory)
        {
            var groups = vm.OpenGroups;
            var presentGroupKeys = new HashSet<string>(groups.Select(g => g.GroupKey), StringComparer.Ordinal);
            Dictionary<string, List<ActiveSlice>>? beforeCardMap = null;
            Dictionary<string, List<ActiveSlice>>? groupTailMap = null;
            Dictionary<string, List<ActiveSlice>>? beforeGroupHeaderMap = null;
            List<ActiveSlice>? overallTailSpacers = null;

            if (sliceCoordinator != null && sliceCoordinator.ActiveSlices.Count > 0)
            {
                var groupKeyByTodoId = groups
                    .SelectMany(group => group.Items.Select(todo => (todo.Id, group.GroupKey)))
                    .ToDictionary(pair => pair.Id, pair => pair.GroupKey, StringComparer.Ordinal);

                foreach (var slice in sliceCoordinator.ActiveSlices)
                {
                    if (openIdSet.Contains(slice.TodoId) || slice.CurrentState.SlotHeight <= 0.5) continue;

                    var anchor = sliceGroupAnchors.GetValueOrDefault(slice.TodoId);
                    string? cardAnchor = null;
                    foreach (var nextId in slice.FollowingOpenIds)
                    {
                        if (anchor != null && groupKeyByTodoId.GetValueOrDefault(nextId) == anchor.GroupKey)
                        {
                            cardAnchor = nextId;
                            break;
                        }
                    }

                    if (cardAnchor != null)
                    {
                        beforeCardMap ??= new(StringComparer.Ordinal);
                        if (!beforeCardMap.TryGetValue(cardAnchor, out var list))
                            beforeCardMap[cardAnchor] = list = [];
                        list.Add(slice);
                        continue;
                    }

                    if (anchor != null)
                    {
                        if (presentGroupKeys.Contains(anchor.GroupKey))
                        {
                            groupTailMap ??= new(StringComparer.Ordinal);
                            if (!groupTailMap.TryGetValue(anchor.GroupKey, out var list))
                                groupTailMap[anchor.GroupKey] = list = [];
                            list.Add(slice);
                            continue;
                        }

                        string? nextGroupAnchor = null;
                        foreach (var nextKey in anchor.FollowingGroupKeys)
                        {
                            if (presentGroupKeys.Contains(nextKey))
                            {
                                nextGroupAnchor = nextKey;
                                break;
                            }
                        }
                        if (nextGroupAnchor != null)
                        {
                            beforeGroupHeaderMap ??= new(StringComparer.Ordinal);
                            if (!beforeGroupHeaderMap.TryGetValue(nextGroupAnchor, out var list))
                                beforeGroupHeaderMap[nextGroupAnchor] = list = [];
                            list.Add(slice);
                            continue;
                        }
                    }

                    overallTailSpacers ??= [];
                    overallTailSpacers.Add(slice);
                }
            }

            for (int g = 0; g < groups.Count; g++)
            {
                var section = groups[g];
                bool collapsed = vm.IsGroupCollapsed(section.GroupKey);
                var header = BuildGroupSectionHeader(section, collapsed, isFirst: g == 0, IsDrawerMode);
                if (beforeGroupHeaderMap != null && beforeGroupHeaderMap.TryGetValue(section.GroupKey, out var leadingGroupSpacers))
                {
                    double gap = g == 0 ? GroupHeaderTopMargin(false) - GroupHeaderTopMargin(true) : 0;
                    AddEmptiedGroupSlices(leadingGroupSpacers, gap, g == 0 ? header : null);
                }

                Cards.Children.Add(header);
                if (collapsed) continue;

                bool showBadge = section.Kind == TodoGroupKind.NeedsYou;
                for (int i = 0; i < section.Items.Count; i++)
                {
                    var todo = section.Items[i];
                    if (beforeCardMap != null && beforeCardMap.TryGetValue(todo.Id, out var leadingCardSpacers))
                    {
                        foreach (var slice in leadingCardSpacers)
                            Cards.Children.Add(CreateSlotSpacer(slice));
                    }
                    var card = Card(todo, showCategoryBadge: showBadge);
                    if (completingIds.Contains(todo.Id) && sliceCoordinator?.HasActiveSlice(todo.Id) == true)
                    {
                        card.Opacity = 0;
                        card.IsHitTestVisible = false;
                        sliceHiddenCards[todo.Id] = card;
                    }
                    AddHairlineRow(WrapEnterRowIfActive(todo, card), i > 0);
                }

                if (groupTailMap != null && groupTailMap.TryGetValue(section.GroupKey, out var tailGroupSpacers))
                {
                    foreach (var slice in tailGroupSpacers)
                        Cards.Children.Add(CreateSlotSpacer(slice));
                }
            }

            if (overallTailSpacers != null)
            {
                double gap = groups.Count == 0 ? CompletedHeaderTopMargin(true) - CompletedHeaderTopMargin(false) : 0;
                AddEmptiedGroupSlices(overallTailSpacers, gap);
            }
            UpdateCollapsingGroupHeaders();
            return;
        }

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
            if (completingIds.Contains(todo.Id) && sliceCoordinator?.HasActiveSlice(todo.Id) == true)
            {
                card.Opacity = 0;
                card.IsHitTestVisible = false;
                sliceHiddenCards[todo.Id] = card;
            }
            AddHairlineRow(WrapEnterRowIfActive(todo, card), hasPreviousRow);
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

        var pos = e.GetPosition(SliceOverlay);
        if (!TryGetListViewportRect(out var viewport) ||
            pos.X < viewport.X || pos.X > viewport.Right ||
            pos.Y < viewport.Y || pos.Y > viewport.Bottom)
            return;

        ClearCardDrag();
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

        if (!TryGetListViewportRect(out var viewport))
        {
            CancelRightSlash();
            return;
        }

        var pos = e.GetPosition(SliceOverlay);
        var targets = CollectOpenSlashTargets(viewport, out var cardById);
        var hits = slashRecognizer.Move(new SlicePoint(pos.X, pos.Y), targets, viewport);

        if (ShouldShowSliceVisuals && slashRecognizer.HasVisibleTrail)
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
        if (ShouldShowSliceVisuals)
        {
            if (slashRecognizer.HasActiveOrFadingTrail)
                EnsureSliceTimerRunning();
            SliceOverlay.InvalidateVisual();
        }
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

    private bool TryGetListViewportRect(out SliceRect viewport)
    {
        viewport = default;
        var overlayBounds = SliceOverlay.Bounds;
        if (overlayBounds.Width < 1 || overlayBounds.Height < 1) return false;

        var scrollerOrigin = Scroller.TranslatePoint(new Point(0, 0), SliceOverlay);
        if (scrollerOrigin is not { } origin) return false;

        double vpWidth = Scroller.Viewport.Width > 0
            ? Math.Min(Scroller.Viewport.Width, Scroller.Bounds.Width)
            : Scroller.Bounds.Width;
        double vpHeight = Scroller.Viewport.Height > 0
            ? Math.Min(Scroller.Viewport.Height, Scroller.Bounds.Height)
            : Scroller.Bounds.Height;
        if (vpWidth < 1 || vpHeight < 1) return false;

        var clipped = new Rect(origin.X, origin.Y, vpWidth, vpHeight)
            .Intersect(new Rect(0, 0, overlayBounds.Width, overlayBounds.Height));
        if (clipped.Width < 1 || clipped.Height < 1) return false;

        viewport = new SliceRect(clipped.X, clipped.Y, clipped.Width, clipped.Height);
        return true;
    }

    private List<SlashRowTarget> CollectOpenSlashTargets(
        SliceRect viewport,
        out Dictionary<string, (Border Card, Todo Todo)> cardById)
    {
        var targets = new List<SlashRowTarget>();
        cardById = new Dictionary<string, (Border Card, Todo Todo)>(StringComparer.Ordinal);
        if (vm.ArchivedOnly || vm.ActiveSmartView == SmartView.TodayDone)
            return targets;

        var viewportRect = new Rect(viewport.X, viewport.Y, viewport.Width, viewport.Height);
        foreach (var child in Cards.Children)
        {
            if (!TryExtractTodoCard(child, out var card, out var todo)) continue;
            var hitControl = child is EnterClipDecorator ? child : card;
            if (hitControl.Bounds.Width < 2 || hitControl.Bounds.Height < 2) continue;
            var pt = hitControl.TranslatePoint(new Point(0, 0), SliceOverlay);
            if (pt is not { } origin) continue;

            var fullRect = new Rect(origin.X, origin.Y, hitControl.Bounds.Width, hitControl.Bounds.Height);
            var visibleRect = fullRect.Intersect(viewportRect);
            if (visibleRect.Width < 1 || visibleRect.Height < 1) continue;

            bool alreadyCompleting = todo.Done || completingIds.Contains(todo.Id);
            targets.Add(new SlashRowTarget(
                todo.Id,
                Bounds: new SliceRect(visibleRect.X, visibleRect.Y, visibleRect.Width, visibleRect.Height),
                IsDone: alreadyCompleting,
                RowBounds: new SliceRect(fullRect.X, fullRect.Y, fullRect.Width, fullRect.Height)));
            if (!alreadyCompleting)
                cardById[todo.Id] = (card, todo);
        }
        return targets;
    }
}
