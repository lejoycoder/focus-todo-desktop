using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using FocusTodo.Core;
using Lucide.Avalonia;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private IEnumerable<object> CardOptions(Todo item)
    {
        yield return MenuOption("编辑", () => Edit(item), LucideIconKind.Pencil);
        yield return MenuOption(item.BotItem == null ? "绑定 Item" : "换绑 Item",
            () => _ = Run(() => PickAsync(item, false)), LucideIconKind.LinkHorizontal);
        if (item.BotItem != null)
            yield return MenuOption("解绑 Item", () => _ = Run(() => BindAsync(item, false, null)), LucideIconKind.LinkOff);
        yield return MenuOption(item.BotChat == null ? "绑定对话" : "换绑对话",
            () => _ = Run(() => PickAsync(item, true)), LucideIconKind.MessageSquare);
        if (item.BotChat != null)
            yield return MenuOption("解绑对话", () => _ = Run(() => BindAsync(item, true, null)), LucideIconKind.LinkOff);

        yield return new Separator();

        var move = new MenuItem { Header = "移至分类", Icon = Icons.Create(LucideIconKind.Folder, 14) };
        foreach (var list in vm.Store.Lists)
        {
            var choice = MenuOption(list.Title, () => _ = Run(() => vm.MoveAsync(item, list.Id)));
            choice.Icon = new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 8, Height = 8, Fill = Paint(CategoryColorKey(list.Id))
            };
            move.Items.Add(choice);
        }
        yield return move;

        var colors = new MenuItem { Header = "卡色", Icon = Icons.Create(LucideIconKind.Palette, 14) };
        colors.Items.Add(MenuOption("清除颜色", () => _ = Run(() => vm.UpdateAsync(item, item with { Color = null })), LucideIconKind.X));
        foreach (var (color, hex) in ColorsByName)
        {
            var choice = MenuOption(color, () => _ = Run(() => vm.UpdateAsync(item, item with { Color = color })));
            choice.Icon = new Border { Background = Brush.Parse(hex), Width = 12, Height = 12, CornerRadius = new(6) };
            colors.Items.Add(choice);
        }
        yield return colors;

        if (item.ArchivedAt == null)
            yield return MenuOption("归档", () => _ = Run(() => vm.ArchiveAsync([item])), LucideIconKind.Archive);
        else
            yield return MenuOption("移出归档", () => _ = Run(() => vm.UnarchiveAsync(item)), LucideIconKind.ArchiveArrowUp);

        yield return new Separator();

        var del = MenuOption("删除",
            () => Confirm("删除待办", $"确认删除「{CleanTitle(item.Text.Split('\n')[0])}」？", () => vm.DeleteAsync([item])),
            LucideIconKind.Trash, Paint("RedInk"));
        del.Foreground = Paint("RedInk");
        yield return del;
    }

    private void EnableDrag(Border card, Todo source, Button expand)
    {
        Point? start = null;
        Control? target = null;
        void Highlight(Control? next)
        {
            if (target == next) return;
            if (target != null) target.Opacity = 1;
            target = next;
            if (next != null) next.Opacity = 0.65;
        }

        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed ||
                (e.Source as Visual)?.FindAncestorOfType<Button>(true) != null ||
                (e.Source as Visual)?.FindAncestorOfType<CheckBox>(true) != null) return;
            start = e.GetPosition(this);
            e.Pointer.Capture(card);
        };
        card.PointerMoved += (_, e) =>
        {
            if (start == null || ((Vector)(e.GetPosition(this) - start.Value)).Length < 6) return;
            var hit = this.InputHitTest(e.GetPosition(this)) as Visual;
            var nav = hit?.FindAncestorOfType<Button>(true);
            if (nav?.Tag is string) Highlight(nav);
            else Highlight(hit?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Tag is Todo));
        };
        card.PointerReleased += (_, e) =>
        {
            if (start == null) return;
            var drop = target?.Tag;
            bool click = ((Vector)(e.GetPosition(this) - start.Value)).Length < 6;
            e.Pointer.Capture(null);
            if (click && expand.IsVisible) vm.ToggleExpanded(source);
            else if (drop is string list) _ = Run(() => vm.MoveAsync(source, list));
            else if (drop is Todo todo) _ = Run(() => vm.ReorderAsync(source, todo));
        };
        card.PointerCaptureLost += (_, _) => { start = null; Highlight(null); };
    }
}
