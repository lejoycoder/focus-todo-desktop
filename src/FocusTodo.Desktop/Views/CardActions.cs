using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private IEnumerable<MenuItem> CardOptions(Todo item)
    {
        yield return Option("编辑", () => Edit(item));
        yield return Option(item.BotItem == null ? "绑定事项" : "换绑事项", () => _ = Run(() => PickAsync(item, false)));
        if (item.BotItem != null)
            yield return Option("解绑事项", () => _ = Run(() => BindAsync(item, false, null)));
        yield return Option(item.BotChat == null ? "绑定对话" : "换绑对话", () => _ = Run(() => PickAsync(item, true)));
        if (item.BotChat != null)
            yield return Option("解绑对话", () => _ = Run(() => BindAsync(item, true, null)));
        var colors = new MenuItem { Header = "卡色" };
        colors.Items.Add(Option("清除颜色", () => _ = Run(() => vm.UpdateAsync(item, item with { Color = null }))));
        foreach (var (color, hex) in ColorsByName)
        {
            var choice = Option(color, () => _ = Run(() => vm.UpdateAsync(item, item with { Color = color })));
            choice.Icon = new Border { Background = Avalonia.Media.Brush.Parse(hex), Width = 12, Height = 12, CornerRadius = new(6) };
            colors.Items.Add(choice);
        }
        yield return colors;
        var move = new MenuItem { Header = "移到分类" };
        foreach (var list in vm.Store.Lists)
            move.Items.Add(Option(list.Title, () => _ = Run(() => vm.MoveAsync(item, list.Id))));
        yield return move;
        if (item.ArchivedAt == null)
            yield return Option("归档", () => _ = Run(() => vm.ArchiveAsync([item])));
        else
            yield return Option("移出归档", () => _ = Run(() => vm.UpdateAsync(item, item with { ArchivedAt = null })));
        yield return Option("删除", () => Confirm("删除待办", item.Text.Split('\n')[0], () => vm.DeleteAsync([item])));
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
            if (next != null) next.Opacity = 0.6;
        }

        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed ||
                (e.Source as Visual)?.FindAncestorOfType<Button>(true) != null) return;
            start = e.GetPosition(this);
            e.Pointer.Capture(card);
        };
        card.PointerMoved += (_, e) =>
        {
            if (start == null || ((Vector)(e.GetPosition(this) - start.Value)).Length < 6) return;
            var hit = this.InputHitTest(e.GetPosition(this)) as Visual;
            var tab = hit?.FindAncestorOfType<Button>(true);
            if (tab?.Tag is string) Highlight(tab);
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
