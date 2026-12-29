using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private const double CardDragThreshold = 8;
    private (Border Card, Todo Source, Point Start, bool Dragging, IPointer? Pointer)? cardDrag;
    private Control? cardDragTarget;
    private WindowBase? cardDragWindow;

    private IEnumerable<object> CardOptions(Todo item)
    {
        yield return MenuOption("编辑", () => Edit(item), AppIconKind.Pencil);
        yield return MenuOption(item.BotItem == null ? "绑定 Item" : "换绑 Item",
            () => _ = Run(() => PickAsync(item, false)), AppIconKind.LinkHorizontal);
        if (item.BotItem != null)
            yield return MenuOption("解绑 Item", () => _ = Run(() => BindAsync(item, false, null)), AppIconKind.LinkOff);
        yield return MenuOption(item.BotChat == null ? "绑定对话" : "换绑对话",
            () => _ = Run(() => PickAsync(item, true)), AppIconKind.MessageSquare);
        if (item.BotChat != null)
            yield return MenuOption("解绑对话", () => _ = Run(() => BindAsync(item, true, null)), AppIconKind.LinkOff);

        yield return new Separator();

        var priorityMenu = new MenuItem { Header = "优先级", Icon = Icons.Create(AppIconKind.Flag, 14) };
        var currentPriority = item.Priority ?? "none";
        foreach (var opt in PriorityChoiceOptions)
        {
            var nextValue = opt.Value == "none" ? null : opt.Value;
            bool isCurrent = string.Equals(currentPriority, opt.Value, StringComparison.Ordinal);
            var choice = MenuOption(opt.Label, () => _ = Run(() => vm.UpdateAsync(item, item with { Priority = nextValue })));
            choice.Icon = BuildPriorityDot(opt, 8);
            BindResource(choice, TemplatedControl.ForegroundProperty, opt.InkKey);
            choice.FontWeight = isCurrent ? FontWeight.SemiBold : (opt.HollowDot ? FontWeight.Normal : FontWeight.Medium);
            priorityMenu.Items.Add(choice);
        }
        yield return priorityMenu;

        var move = new MenuItem { Header = "移至分类", Icon = Icons.Create(AppIconKind.Folder, 14) };
        foreach (var list in vm.Store.Lists)
        {
            var choice = MenuOption(list.Title, () => _ = Run(() => vm.MoveAsync(item, list.Id)));
            choice.Icon = Icons.Create(CategoryIconKind(list.Id), 13.5, Paint(CategoryToneFor(list.Id).InkKey));
            move.Items.Add(choice);
        }
        yield return move;

        var colors = new MenuItem { Header = "卡色", Icon = Icons.Create(AppIconKind.Palette, 14) };
        colors.Items.Add(MenuOption("清除颜色", () => _ = Run(() => vm.UpdateAsync(item, item with { Color = null })), AppIconKind.X));
        foreach (var (color, hex) in ColorsByName)
        {
            var choice = MenuOption(color, () => _ = Run(() => vm.UpdateAsync(item, item with { Color = color })));
            choice.Icon = new Border { Background = Brush.Parse(hex), Width = 12, Height = 12, CornerRadius = new(6) };
            colors.Items.Add(choice);
        }
        yield return colors;

        if (item.ArchivedAt == null)
            yield return MenuOption("归档", () => _ = Run(() => vm.ArchiveAsync([item])), AppIconKind.Archive);
        else
            yield return MenuOption("移出归档", () => _ = Run(() => vm.UnarchiveAsync(item)), AppIconKind.ArchiveArrowUp);

        yield return new Separator();

        var del = MenuOption("删除",
            () => Confirm("删除待办", $"确认删除「{CleanTitle(item.Text.Split('\n')[0])}」？", () => vm.DeleteAsync([item])),
            AppIconKind.Trash);
        del.Classes.Add("danger");
        yield return del;
    }

    private static bool IsCardInteractiveChild(Visual? source, Visual card)
    {
        for (var current = source; current != null && current != card; current = current.GetVisualParent())
        {
            if (current is Button or CheckBox or TextBox) return true;
        }
        return false;
    }

    private void SetupCardDrag()
    {
        AddHandler(PointerMovedEvent, OnCardDragMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnCardDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, e) =>
        {
            if (e.Source == this) ClearCardDrag();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnCardDragWindowDeactivated(object? sender, EventArgs e)
    {
        ClearCardDrag();
        CancelRightSlash();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DetachCardDragWindow();
        if (TopLevel.GetTopLevel(this) is WindowBase win)
        {
            cardDragWindow = win;
            win.Deactivated += OnCardDragWindowDeactivated;
        }
        ResumeToastAfterAttach();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        PauseToastForDetach();
        DetachCardDragWindow();
        ClearCardDrag();
        CancelAllSliceEffects();
        base.OnDetachedFromVisualTree(e);
    }

    private void DetachCardDragWindow()
    {
        if (cardDragWindow == null) return;
        cardDragWindow.Deactivated -= OnCardDragWindowDeactivated;
        cardDragWindow = null;
    }

    private void HighlightCardDragTarget(Control? next)
    {
        if (cardDragTarget == next) return;
        if (cardDragTarget != null) cardDragTarget.Opacity = 1;
        cardDragTarget = next;
        if (next != null) next.Opacity = 0.65;
    }

    private void ClearCardDrag()
    {
        var pointer = cardDrag?.Pointer;
        cardDrag = null;
        if (pointer != null && ReferenceEquals(pointer.Captured, this))
            pointer.Capture(null);
        HighlightCardDragTarget(null);
    }

    private void OnCardDragMoved(object? sender, PointerEventArgs e)
    {
        if (cardDrag is not { } drag) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ClearCardDrag();
            return;
        }
        var pos = e.GetPosition(this);
        if (!drag.Dragging)
        {
            if (((Vector)(pos - drag.Start)).Length < CardDragThreshold) return;
            drag = drag with { Dragging = true, Pointer = e.Pointer };
            cardDrag = drag;
            e.Pointer.Capture(this);
            if (cardDrag is null) return;
        }
        var hit = this.InputHitTest(pos) as Visual;
        var nav = hit?.FindAncestorOfType<Button>(true);
        Control? target = null;
        if (nav?.Tag is string targetListId)
        {
            if (!string.Equals(drag.Source.List ?? "default", targetListId, StringComparison.Ordinal))
                target = nav;
        }
        else if (nav?.Tag is CategoryGroupHeaderTag headerTag)
        {
            var resolution = CategoryGroupProjection.ResolveDropOnCategoryHeader(
                drag.Source, headerTag.Kind, headerTag.ListId);
            if (resolution.Kind == CardDropActionKind.MoveToCategory)
                target = nav;
        }
        else if (hit?.GetSelfAndVisualAncestors().OfType<Border>()
            .FirstOrDefault(b => b.Tag is Todo && b != drag.Card) is { Tag: Todo targetTodo } targetCard)
        {
            var resolution = CategoryGroupProjection.ResolveDropOnCard(
                drag.Source, targetTodo, vm.IsGroupedByCategory, vm.PinNeedsYouInGroups);
            if (resolution.Kind != CardDropActionKind.None)
                target = targetCard;
        }
        HighlightCardDragTarget(target);
    }

    private void OnCardDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (cardDrag is not { } drag) return;
        var drop = cardDragTarget?.Tag;
        var wasDragging = drag.Dragging;
        ClearCardDrag();
        if (!wasDragging) return;
        e.Handled = true;

        if (drop is string list)
        {
            if (!string.Equals(drag.Source.List ?? "default", list, StringComparison.Ordinal))
                _ = Run(() => vm.MoveAsync(drag.Source, list));
        }
        else if (drop is CategoryGroupHeaderTag headerTag)
        {
            var resolution = CategoryGroupProjection.ResolveDropOnCategoryHeader(
                drag.Source, headerTag.Kind, headerTag.ListId);
            if (resolution.Kind == CardDropActionKind.MoveToCategory && resolution.TargetListId != null)
                _ = Run(() => vm.MoveAsync(drag.Source, resolution.TargetListId));
        }
        else if (drop is Todo todo && todo.Id != drag.Source.Id)
        {
            var resolution = CategoryGroupProjection.ResolveDropOnCard(
                drag.Source, todo, vm.IsGroupedByCategory, vm.PinNeedsYouInGroups);
            if (resolution.Kind == CardDropActionKind.MoveToCategory && resolution.TargetListId != null)
                _ = Run(() => vm.MoveAsync(drag.Source, resolution.TargetListId));
            else if (resolution.Kind == CardDropActionKind.Reorder)
                _ = Run(() => vm.ReorderAsync(drag.Source, todo));
        }
    }

    private void EnableCardInteractions(Border card, Todo source)
    {
        card.DoubleTapped += (_, e) =>
        {
            if (IsCardInteractiveChild(e.Source as Visual, card)) return;
            ClearCardDrag();
            e.Handled = true;
            Edit(source);
        };
        card.PointerPressed += (_, e) =>
        {
            if (e.ClickCount != 1 ||
                !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed ||
                IsCardInteractiveChild(e.Source as Visual, card)) return;
            ClearCardDrag();
            cardDrag = (card, source, e.GetPosition(this), false, null);
        };
    }
}
