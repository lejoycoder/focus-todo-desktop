using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private static readonly string[] SortNames = ["优先级", "手动", "到期", "最新", "最旧"];
    private static readonly string[] Priorities = ["urgent", "high", "medium", "low", "none"];
    private static readonly string[] PriorityLabels = ["紧急", "高", "中", "低", "无优先级"];

    private void SetupToolbar()
    {
        drawer.Changed += RenderMode;
        AddList.Click += (_, _) => ListEditor(null);
        Manage.Click += (_, _) => Menu(Manage, ListOptions());
        SizeChanged += (_, e) =>
        {
            Brand.IsVisible = e.NewSize.Width >= 418;
            Brand.Text = e.NewSize.Width > 500 ? "Focus Todo" : "Focus";
        };
        Pin.Click += (_, _) => drawer.TogglePin();
        Wide.Click += (_, _) => drawer.ToggleWide();
        Refresh.Click += async (_, _) => await Run(async () => { await vm.RefreshAsync(); await vm.SyncAsync(); });
        Sort.Click += (_, _) => Menu(Sort, Enum.GetValues<TodoSort>().Select(sort =>
            Option((vm.Query.Sort == sort ? "✓  " : "") + SortNames[(int)sort],
                () => vm.Query = vm.Query with { Sort = sort })));
        NeedsButton.Click += (_, _) =>
        {
            ClearFilters();
            vm.Query = new() { Sort = vm.Query.Sort };
            Scroller.ScrollToHome();
            TabScroll.ScrollToHome();
        };
        SearchButton.Click += (_, _) =>
        {
            Search.IsVisible = !Search.IsVisible;
            if (Search.IsVisible) Search.Focus();
            else Search.Text = "";
        };
        Search.TextChanged += (_, _) => vm.Query = vm.Query with { Search = Search.Text ?? "" };
        Search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Search.Text = ""; Search.IsVisible = false; }
        };
        Reset.Click += (_, _) => ClearFilters();
        Filter.Click += (_, _) => Filters();
        History.Click += (_, _) =>
        {
            vm.ArchivedOnly = false;
            vm.Query = vm.Query with { Completed = vm.Query.Completed == DoneRange.Any ? DoneRange.Today : DoneRange.Any };
        };
        Undo.Click += async (_, _) => await Run(vm.UndoAsync);
        TabScroll.PointerWheelChanged += (_, e) =>
        {
            TabScroll.Offset = new Vector(TabScroll.Offset.X - e.Delta.Y * 70, 0);
            e.Handled = true;
        };
    }

    private void ClearFilters()
    {
        vm.ArchivedOnly = false;
        Search.Text = "";
        vm.Query = new() { List = vm.Query.List, Sort = vm.Query.Sort };
    }

    private void RenderMode()
    {
        Pin.Classes.Set("selected", drawer.State == DrawerState.Pinned);
        Wide.Classes.Set("selected", drawer.State == DrawerState.WideWindow);
        Wide.Content = drawer.State == DrawerState.WideWindow ? "\uE89F" : "\uE8A7";
        ToolTip.SetTip(Wide, drawer.State == DrawerState.WideWindow ? "返回抽屉" : "独立宽窗");
    }

    private void RenderToolbar()
    {
        RenderMode();
        ToolTip.SetTip(Sort, "排序 · " + SortNames[(int)vm.Query.Sort]);
        Tabs.Children.Clear();
        void Tab(string? id, string label)
        {
            var count = vm.Store.Todos.Count(t => !t.Done && t.ArchivedAt == null &&
                (id == null || (t.List ?? "default") == id));
            var button = ActionButton($"{label}  {count}", () =>
            {
                vm.Query = vm.Query with { List = id };
                Scroller.ScrollToHome();
            }, vm.Query.List == id ? "selected" : null, label);
            button.MaxWidth = 160;
            button.Tag = id;
            Tabs.Children.Add(button);
        }
        Tab(null, "全部");
        foreach (var list in vm.Store.Lists) Tab(list.Id, list.Title);
        Undo.IsVisible = vm.UndoLabel != null;
        Cards.Margin = new Thickness(12, 12, 12, Undo.IsVisible ? 64 : 20);
        Undo.Content = vm.UndoLabel + "     撤销  ↶";
        bool filtered = vm.Query.Priority != null || vm.Query.Bot != null || vm.Query.Unbound ||
            vm.Query.Tags.Length > 0 || vm.Query.Due != DueFilter.Any;
        Filter.Classes.Set("selected", filtered);
        Reset.IsVisible = filtered || vm.ArchivedOnly;
        Reset.Content = vm.ArchivedOnly ? "归档清单   × 返回" : "筛选中   × 清除";
        History.Classes.Set("selected", vm.Query.Completed != DoneRange.Any);
        Banner.Children.Clear();
        Banner.IsVisible = vm.Query.Completed != DoneRange.Any;
        if (Banner.IsVisible) CompletionBanner();
    }

    private static MenuItem Option(string label, Action action)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) => action();
        return item;
    }

    private void Menu(Control owner, IEnumerable<MenuItem> options)
    {
        BuildMenu(options).ShowAt(owner);
    }

    private MenuFlyout BuildMenu(IEnumerable<MenuItem> options)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) =>
        {
            if (menu.Items.Count == 0)
                foreach (var option in options) menu.Items.Add(option);
        };
        menu.Opened += (_, _) => { menuOpen = true; Interaction(false); };
        menu.Closed += (_, _) => { menuOpen = false; Interaction(false); };
        return menu;
    }

    private void Confirm(string title, string description, Func<Task> confirm)
    {
        var message = Label(description, "Muted");
        message.TextWrapping = TextWrapping.Wrap;
        ShowDialog(title, message, "确认", confirm);
    }

    private void RenderCompleted()
    {
        var items = vm.Completed.ToList();
        if (items.Count == 0 && Cards.Children.Count == 0)
        {
            var empty = Label("没有匹配的待办", "Muted", 15);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Margin = new Thickness(0, 50);
            Cards.Children.Add(empty);
        }
        var header = ActionButton((vm.CompletedVisible ? "⌄" : "›") + $"   已完成   {items.Count}",
            () => vm.ShowCompleted = !vm.ShowCompleted);
        header.Name = "CompletedHeader";
        var actions = Row(0);
        if (items.Count > 0)
        {
            var active = items.Where(t => t.ArchivedAt == null).ToList();
            if (active.Count > 0)
                actions.Children.Add(ActionButton("归档", () => _ = Run(() => vm.ArchiveAsync(active))));
            actions.Children.Add(ActionButton("清除", () => Confirm("清除已完成", $"删除当前结果中的 {items.Count} 条已完成待办？",
                () => vm.DeleteAsync(items))));
        }
        Cards.Children.Add(Between(header, actions));
        if (vm.CompletedVisible)
            foreach (var item in items) Cards.Children.Add(Card(item));
    }

    private static ComboBox Choice(string[] values, int selected) =>
        new() { ItemsSource = values, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };

    private void Filters()
    {
        var q = vm.Query;
        var names = vm.Store.Todos.Select(t => t.Bot?.Name).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var bots = Choice(["全部 Bot", "未绑定", .. names], q.Unbound ? 1 : q.Bot == null ? 0 : Array.IndexOf(names, q.Bot) + 2);
        var priority = Choice(["全部优先级", .. PriorityLabels], Array.IndexOf(Priorities, q.Priority) + 1);
        var due = Choice(["全部到期日", "已过期", "今天到期", "七天内到期", "无到期日"], (int)q.Due);
        var tags = new TextBox { Watermark = "标签，多个以逗号分隔", Text = string.Join(", ", q.Tags) };
        var form = new StackPanel { Spacing = 9, Children = { bots, priority, due, tags } };
        ShowDialog("筛选待办", form, "应用", () =>
        {
            vm.Query = q with
            {
                Bot = bots.SelectedIndex >= 2 ? names[bots.SelectedIndex - 2] : null,
                Unbound = bots.SelectedIndex == 1,
                Priority = priority.SelectedIndex == 0 ? null : Priorities[priority.SelectedIndex - 1],
                Due = (DueFilter)due.SelectedIndex, Tags = SplitTags(tags.Text)
            };
            return Task.CompletedTask;
        });
    }

    private static string[] SplitTags(string? value) =>
        (value ?? "").Split([',', '，', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new ArgumentException("请使用 YYYY-MM-DD 日期格式");
        return date;
    }

    private void CompletionBanner()
    {
        var archived = new CheckBox { Content = "含归档", IsChecked = vm.Settings.IncludeArchived, FontSize = 12 };
        archived.Click += async (_, _) => await Run(() => vm.SaveSettingsAsync(vm.Settings with { IncludeArchived = archived.IsChecked == true }));
        Banner.Children.Add(Between(Label("完成时间", "Lilac"), archived));
        var row = Row(4);
        string[] labels = ["今天", "昨天", "近 7 天", "自定义"];
        foreach (var range in Enum.GetValues<DoneRange>().Skip(1))
            row.Children.Add(ActionButton(labels[(int)range - 1], () => vm.Query = vm.Query with { Completed = range },
                range == vm.Query.Completed ? "selected" : null));
        Banner.Children.Add(row);
        if (vm.Query.Completed != DoneRange.Custom) return;
        var from = new TextBox { Width = 124, Watermark = "起 YYYY-MM-DD", Text = vm.Query.From?.ToString("yyyy-MM-dd") };
        var to = new TextBox { Width = 124, Watermark = "止 YYYY-MM-DD", Text = vm.Query.To?.ToString("yyyy-MM-dd") };
        var dates = Row();
        dates.Children.Add(from);
        dates.Children.Add(to);
        dates.Children.Add(ActionButton("应用", () => _ = Run(() =>
        {
            vm.Query = vm.Query with { From = ParseDate(from.Text), To = ParseDate(to.Text) };
            return Task.CompletedTask;
        }), "selected"));
        Banner.Children.Add(dates);
    }
}
