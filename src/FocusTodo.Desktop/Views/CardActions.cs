using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public interface ITextClipboard
{
    Task SetTextAsync(string text);
}

internal sealed class WindowClipboard(Control owner) : ITextClipboard
{
    public Task SetTextAsync(string text) =>
        (TopLevel.GetTopLevel(owner)?.Clipboard ?? throw new InvalidOperationException("无法访问剪贴板"))
            .SetTextAsync(text);
}

public partial class MainView
{
    public ITextClipboard TextClipboard { get; init; }

    private Task CopyTodoAsync(Todo item) => Run(async () =>
    {
        await TextClipboard.SetTextAsync(item.Text);
        Notify("已复制");
    });

    private const double CardDragThreshold = 8;
    private (Todo Source, Point Start, bool Dragging, IPointer? Pointer)? cardDrag;
    private Control? cardDragTarget;
    private WindowBase? cardDragWindow;

    private IEnumerable<object> CardOptions(Todo item)
    {
        yield return MenuOption("复制", () => _ = CopyTodoAsync(item), AppIconKind.Copy);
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

    private static bool IsCardInteractiveChild(Visual? source, Visual card, bool excludeMetadata = false)
    {
        for (var current = source; current != null && current != card; current = current.GetVisualParent())
        {
            if (current is Button or CheckBox or TextBox) return true;
            if (excludeMetadata && current is Control control && control.Classes.Contains("todo-metadata")) return true;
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
        CancelAllEnterEffects();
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
        HighlightCardDragTarget(ResolveCardDrop(drag.Source, pos)?.Target);
    }

    private (Control Target, CardDropResolution Action)? ResolveCardDrop(Todo source, Point position)
    {
        var target = (this.InputHitTest(position) as Visual)?.GetSelfAndVisualAncestors()
            .OfType<Control>()
            .FirstOrDefault(control => control is Button { Tag: string or CategoryGroupHeaderTag } or Border { Tag: Todo });
        var action = target?.Tag switch
        {
            string listId => CategoryGroupProjection.ResolveDropOnCategoryHeader(source, TodoGroupKind.Category, listId),
            CategoryGroupHeaderTag header => CategoryGroupProjection.ResolveDropOnCategoryHeader(source, header.Kind, header.ListId),
            Todo todo => CategoryGroupProjection.ResolveDropOnCard(source, todo, vm.IsGroupedByCategory, vm.PinNeedsYouInGroups),
            _ => default
        };
        return target != null && action.Kind != CardDropActionKind.None ? (target, action) : null;
    }

    private void OnCardDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (cardDrag is not { } drag) return;
        ClearCardDrag();
        if (!drag.Dragging) return;
        e.Handled = true;

        if (ResolveCardDrop(drag.Source, e.GetPosition(this)) is not { } drop) return;
        if (drop.Action is { Kind: CardDropActionKind.MoveToCategory, TargetListId: { } listId })
            _ = Run(() => vm.MoveAsync(drag.Source, listId));
        else if (drop.Action.Kind == CardDropActionKind.Reorder && drop.Target.Tag is Todo todo)
            _ = Run(() => vm.ReorderAsync(drag.Source, todo));
    }

    private void EnableCardInteractions(Border card, Todo source)
    {
        card.DoubleTapped += (_, e) =>
        {
            if (IsCardInteractiveChild(e.Source as Visual, card, excludeMetadata: true)) return;
            ClearCardDrag();
            e.Handled = true;
            _ = CopyTodoAsync(source);
        };
        card.PointerPressed += (_, e) =>
        {
            if (e.ClickCount != 1 ||
                !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed ||
                IsCardInteractiveChild(e.Source as Visual, card)) return;
            ClearCardDrag();
            cardDrag = (source, e.GetPosition(this), false, null);
        };
    }
}
