using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using FocusTodo.Core;
using Lucide.Avalonia;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private static readonly string[] SortNames = ["优先级", "手动", "到期", "最新", "最旧"];
    private static readonly string[] Priorities = ["urgent", "high", "medium", "low", "none"];
    private static readonly string[] PriorityLabels = ["紧急", "高", "中", "低", "无优先级"];

    private void SetupToolbar()
    {
        drawer.Changed += OnDrawerStateChanged;

        // Smart views
        NavAll.Click += (_, _) => SelectSmartViewAndScroll(SmartView.All);
        NavNeeds.Click += (_, _) => SelectSmartViewAndScroll(SmartView.NeedsYou);
        NavBound.Click += (_, _) => SelectSmartViewAndScroll(SmartView.BoundBot);
        NavArchived.Click += (_, _) => SelectSmartViewAndScroll(SmartView.Archived);

        // Categories
        AddList.Click += (_, _) => ListEditor(null);
        Manage.Click += (_, _) => ShowManageCategories();

        // Mode & drawer buttons
        Pin.Click += (_, _) => drawer.TogglePin();
        Wide.Click += (_, _) => drawer.ShowDesktop();
        SwitchToDrawerButton.Click += (_, _) => drawer.ShowDrawer();

        // Refresh
        Refresh.Click += async (_, _) => await Run(async () =>
        {
            await vm.RefreshAsync();
            await vm.SyncAsync();
            Notify("清单已刷新");
        });

        // Sort
        Sort.Flyout = BuildMenu(SortOptions);
        DrawerSort.Flyout = BuildMenu(SortOptions);

        // Filter
        Filter.Click += (_, _) => Filters();
        DrawerFilter.Click += (_, _) => Filters();

        // Add Todo modal
        AddButton.Click += (_, _) => Edit(null);
        DrawerAddButton.Click += (_, _) => Edit(null);

        // Drawer view selector flyout
        DrawerViewSelector.Flyout = BuildMenu(DrawerNavigationOptions, PlacementMode.BottomEdgeAlignedLeft);

        // Search (Desktop inline & Drawer collapsible)
        Search.TextChanged += (_, _) => ApplySearchText(Search.Text ?? "", fromDesktop: true);
        DrawerSearch.TextChanged += (_, _) => ApplySearchText(DrawerSearch.Text ?? "", fromDesktop: false);
        ClearSearchButton.Click += (_, _) => ApplySearchText("", fromDesktop: true);
        DrawerClearSearch.Click += (_, _) =>
        {
            ApplySearchText("", fromDesktop: false);
            DrawerSearchBorder.IsVisible = false;
        };
        SearchButton.Click += (_, _) =>
        {
            DrawerSearchBorder.IsVisible = !DrawerSearchBorder.IsVisible;
            if (DrawerSearchBorder.IsVisible) DrawerSearch.Focus();
            else ApplySearchText("", fromDesktop: false);
        };
        Search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                ApplySearchText("", fromDesktop: true);
                e.Handled = true;
            }
        };
        DrawerSearch.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                ApplySearchText("", fromDesktop: false);
                DrawerSearchBorder.IsVisible = false;
                e.Handled = true;
            }
        };

        Reset.Click += (_, _) => ClearFilters();
        Undo.Click += async (_, _) => await Run(vm.UndoAsync);
        ToastBar.PointerPressed += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) == null) ToastBar.IsVisible = false;
        };
    }

    private void OnDrawerStateChanged()
    {
        Render();
    }

    private void SelectSmartViewAndScroll(SmartView view)
    {
        vm.SelectSmartView(view);
        Scroller.ScrollToHome();
    }

    private void ApplySearchText(string text, bool fromDesktop)
    {
        if (syncingSearch) return;
        syncingSearch = true;
        if (fromDesktop && DrawerSearch.Text != text) DrawerSearch.Text = text;
        if (!fromDesktop && Search.Text != text) Search.Text = text;
        syncingSearch = false;
        bool hasText = !string.IsNullOrEmpty(text);
        SearchKeyBadge.IsVisible = !hasText;
        ClearSearchButton.IsVisible = hasText;
        vm.Query = vm.Query with { Search = text };
    }

    private void ClearFilters()
    {
        ApplySearchText("", fromDesktop: true);
        vm.Query = new() { List = vm.Query.List, Sort = vm.Query.Sort };
    }

    private IEnumerable<object> SortOptions() =>
        Enum.GetValues<TodoSort>().Select(sort =>
            MenuOption(SortNames[(int)sort], () => vm.Query = vm.Query with { Sort = sort },
                vm.Query.Sort == sort ? LucideIconKind.Check : LucideIconKind.ArrowUpDown,
                vm.Query.Sort == sort ? Paint("AccentInk") : null));

    private IEnumerable<object> DrawerNavigationOptions()
    {
        List<object> items =
        [
            MenuOption($"全部待办  ({vm.AllOpenCount})", () => SelectSmartViewAndScroll(SmartView.All), LucideIconKind.ListTodo),
            MenuOption($"需我决策  ({vm.NeedsCount})", () => SelectSmartViewAndScroll(SmartView.NeedsYou), LucideIconKind.MessageCircleQuestionMark, Paint("AmberInk")),
            MenuOption($"已绑 Bot  ({vm.BoundBotCount})", () => SelectSmartViewAndScroll(SmartView.BoundBot), LucideIconKind.Bot, Paint("BlueInk")),
            MenuOption($"已归档  ({vm.ArchivedCount})", () => SelectSmartViewAndScroll(SmartView.Archived), LucideIconKind.Archive),
            new Separator()
        ];
        foreach (var list in vm.Store.Lists)
        {
            var id = list.Id;
            items.Add(MenuOption($"{list.Title}  ({vm.ListOpenCount(id)})", () =>
            {
                vm.SelectList(id);
                Scroller.ScrollToHome();
            }, id == "default" ? LucideIconKind.Inbox : LucideIconKind.Folder, Paint(CategoryColorKey(id))));
        }
        items.Add(new Separator());
        items.Add(MenuOption("管理分类与导入导出", ShowManageCategories, LucideIconKind.Folders));
        return items;
    }

    private void RenderNavigationCounts()
    {
        AllCountText.Text = vm.AllOpenCount.ToString();
        NeedsNumber.Text = vm.NeedsCount.ToString();
        NeedsBadge.IsVisible = vm.NeedsCount > 0;
        BoundCountText.Text = vm.BoundBotCount.ToString();
        ArchivedCountText.Text = vm.ArchivedCount.ToString();
    }

    private void RenderToolbar()
    {
        Pin.Classes.Set("selected", drawer.State == DrawerState.Pinned);
        PinIcon.Kind = drawer.State == DrawerState.Pinned ? LucideIconKind.PinOff : LucideIconKind.Pin;
        ToolTip.SetTip(Pin, drawer.State == DrawerState.Pinned ? "取消锁定" : "锁定抽屉");

        ToolTip.SetTip(Sort, "排序 · " + SortNames[(int)vm.Query.Sort]);
        ToolTip.SetTip(DrawerSort, "排序 · " + SortNames[(int)vm.Query.Sort]);

        ViewTitle.Text = vm.CurrentViewTitle;
        DrawerViewTitle.Text = vm.CurrentViewTitle;

        // Smart view active highlight
        bool inList = vm.Query.List != null;
        NavAll.Classes.Set("active", !inList && vm.ActiveSmartView == SmartView.All);
        NavNeeds.Classes.Set("active", !inList && vm.ActiveSmartView == SmartView.NeedsYou);
        NavBound.Classes.Set("active", !inList && vm.ActiveSmartView == SmartView.BoundBot);
        NavArchived.Classes.Set("active", !inList && vm.ActiveSmartView == SmartView.Archived);

        RenderNavigationCounts();

        // Sidebar Category list
        CategoryListPanel.Children.Clear();
        foreach (var list in vm.Store.Lists)
        {
            var id = list.Id;
            bool active = vm.Query.List == id;
            var count = vm.ListOpenCount(id);
            var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
            var icon = Icons.Create(id == "default" ? LucideIconKind.Inbox : LucideIconKind.Folder, 16,
                active ? Paint("AccentInk") : Paint(CategoryColorKey(id)));
            icon.Margin = new Thickness(0, 0, 11, 0);
            grid.Children.Add(icon);

            var title = new TextBlock
            {
                Text = list.Title,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(title, 1);
            grid.Children.Add(title);

            var countText = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 12,
                Foreground = active ? Paint("AccentInk") : Paint("InkMuted"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(countText, 2);
            grid.Children.Add(countText);

            var btn = new Button
            {
                Content = grid,
                Classes = { "nav" },
                Tag = id
            };
            if (active) btn.Classes.Add("active");
            ToolTip.SetTip(btn, list.Title);
            btn.Click += (_, _) =>
            {
                vm.SelectList(id);
                Scroller.ScrollToHome();
            };
            CategoryListPanel.Children.Add(btn);
        }

        // Filter & Completion banner state
        bool filtered = vm.Query.Priority != null || vm.Query.Bot != null || vm.Query.Unbound ||
            vm.Query.Tags.Length > 0 || vm.Query.Due != DueFilter.Any;
        bool hasRange = vm.Query.Completed != DoneRange.Any;
        Filter.Classes.Set("selected", filtered || hasRange);
        DrawerFilter.Classes.Set("selected", filtered || hasRange);

        ActiveFilterRow.IsVisible = filtered;
        if (filtered)
        {
            var resetContent = Row(5);
            resetContent.Children.Add(Icons.Create(LucideIconKind.X, 13, Paint("AccentInk")));
            resetContent.Children.Add(Label("清除筛选", "AccentInk", 12.5));
            Reset.Content = resetContent;
        }

        Banner.Children.Clear();
        BannerCard.IsVisible = hasRange;
        if (hasRange) CompletionBanner();
        FilterBannerArea.IsVisible = ActiveFilterRow.IsVisible || BannerCard.IsVisible;

        bool hasSearch = !string.IsNullOrEmpty(vm.Query.Search);
        SearchKeyBadge.IsVisible = !hasSearch;
        ClearSearchButton.IsVisible = hasSearch;
    }

    private static MenuItem MenuOption(string label, Action action, LucideIconKind? icon = null, IBrush? iconBrush = null)
    {
        var item = new MenuItem { Header = label };
        if (icon is { } kind) item.Icon = Icons.Create(kind, 14, iconBrush);
        item.Click += (_, _) => action();
        return item;
    }

    private MenuFlyout BuildMenu(Func<IEnumerable<object>> options,
        PlacementMode placement = PlacementMode.BottomEdgeAlignedRight)
    {
        var menu = new MenuFlyout { Placement = placement };
        // Initialize ItemCollection's observable AvaloniaList before CreatePresenter() binds
        // MenuFlyoutPresenter.ItemsSource = menu.Items; otherwise Avalonia 11.3 captures
        // ItemsSourceView.UninitializedSource and ignores items added during Opening.
        menu.Items.Clear();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var option in options()) menu.Items.Add(option);
        };
        menu.Opened += (_, _) => { openMenus++; Interaction(false); };
        menu.Closed += (_, _) => { openMenus = Math.Max(0, openMenus - 1); Interaction(false); };
        return menu;
    }

    private void Confirm(string title, string description, Func<Task> confirm)
    {
        var message = Label(description, "InkSecondary", 13.5);
        message.TextWrapping = TextWrapping.Wrap;
        message.LineHeight = 22;
        ShowDialog(title, LucideIconKind.Trash, message, "确认", confirm);
    }

    private void RenderEmptyState()
    {
        var empty = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 48)
        };
        empty.Children.Add(Icons.Create(LucideIconKind.Inbox, 34, Paint("InkMuted"), 1.5));
        empty.Children.Add(Label("没有匹配的待办", "InkMuted", 14));
        Cards.Children.Add(empty);
    }

    private void RenderCompleted()
    {
        var items = vm.Completed.ToList();
        if (items.Count == 0 && Cards.Children.Count == 0)
        {
            RenderEmptyState();
            return;
        }
        if (items.Count == 0) return;

        var headerRow = Row(7);
        headerRow.Children.Add(Icons.Create(
            vm.CompletedVisible ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight,
            15, Paint("InkMuted")));
        headerRow.Children.Add(Label("已完成", "InkSecondary", 13));
        headerRow.Children.Add(Label(items.Count.ToString(), "InkMuted", 12));

        var header = new Button
        {
            Name = "CompletedHeader",
            Content = headerRow,
            Classes = { "ghost" },
            Padding = new Thickness(4, 5),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        header.Click += (_, _) => vm.ShowCompleted = !vm.ShowCompleted;

        var actions = Row(4);
        if (vm.CompletedVisible)
        {
            var active = items.Where(t => t.ArchivedAt == null).ToList();
            if (active.Count > 0)
                actions.Children.Add(ActionButton("归档", () => _ = Run(() => vm.ArchiveAsync(active)), "ghost"));
            actions.Children.Add(ActionButton("清除", () => Confirm("清除已完成",
                $"确认删除当前结果中的 {items.Count} 条已完成待办？", () => vm.DeleteAsync(items)), "ghost"));
        }

        var bar = Between(header, actions);
        bar.Margin = new Thickness(0, 4, 0, 2);
        Cards.Children.Add(bar);

        if (vm.CompletedVisible)
            foreach (var item in items) Cards.Children.Add(Card(item));
    }

    private static ComboBox Choice(string[] values, int selected) =>
        new() { ItemsSource = values, SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, values.Length - 1)), HorizontalAlignment = HorizontalAlignment.Stretch };

    private void Filters()
    {
        var q = vm.Query;
        var names = vm.Store.Todos.Select(t => t.Bot?.Name).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var bots = Choice(["全部 Bot", "未绑定", .. names], q.Unbound ? 1 : q.Bot == null ? 0 : Array.IndexOf(names, q.Bot) + 2);
        var priority = Choice(["全部优先级", .. PriorityLabels], Array.IndexOf(Priorities, q.Priority) + 1);
        var due = Choice(["全部到期日", "已过期", "今天到期", "七天内到期", "无到期日"], (int)q.Due);
        var tags = new TextBox { Watermark = "多个标签以逗号分隔", Text = string.Join(", ", q.Tags) };

        string[] rangeLabels = ["不限", "今天", "昨天", "近 7 天", "自定义"];
        var completed = Choice(rangeLabels, (int)q.Completed);
        var fromBox = new TextBox { Watermark = "起 YYYY-MM-DD", Text = q.From?.ToString("yyyy-MM-dd") };
        var toBox = new TextBox { Watermark = "止 YYYY-MM-DD", Text = q.To?.ToString("yyyy-MM-dd") };
        var customDates = new Grid { ColumnDefinitions = new("*,Auto,*"), IsVisible = q.Completed == DoneRange.Custom };
        customDates.Children.Add(fromBox);
        var toSep = Label("至", "InkMuted", 12);
        toSep.Margin = new Thickness(8, 0);
        Grid.SetColumn(toSep, 1);
        customDates.Children.Add(toSep);
        Grid.SetColumn(toBox, 2);
        customDates.Children.Add(toBox);

        var includeArchived = new CheckBox
        {
            Content = "包含归档待办",
            IsChecked = vm.Settings.IncludeArchived,
            IsEnabled = q.Completed != DoneRange.Any
        };
        completed.SelectionChanged += (_, _) =>
        {
            var r = (DoneRange)completed.SelectedIndex;
            customDates.IsVisible = r == DoneRange.Custom;
            includeArchived.IsEnabled = r != DoneRange.Any;
        };

        var twoCol = new Grid { ColumnDefinitions = new("*,10,*") };
        twoCol.Children.Add(LabeledField("优先级", priority));
        var dueField = LabeledField("到期日", due);
        Grid.SetColumn(dueField, 2);
        twoCol.Children.Add(dueField);

        var form = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                LabeledField("Bot", bots),
                twoCol,
                LabeledField("标签", tags),
                new Border { Height = 1, Background = Paint("BorderLine"), Margin = new Thickness(0, 2) },
                LabeledField("完成时间", completed),
                customDates,
                includeArchived
            }
        };

        var resetBtn = ActionButton("重置", () =>
        {
            ClearFilters();
            CloseDialog();
        }, "ghost");

        ShowDialog("筛选待办", LucideIconKind.ListFilter, form, "应用", async () =>
        {
            var range = (DoneRange)completed.SelectedIndex;
            DateOnly? from = range == DoneRange.Custom ? ParseDate(fromBox.Text) : null;
            DateOnly? to = range == DoneRange.Custom ? ParseDate(toBox.Text) : null;
            if (includeArchived.IsChecked == true != vm.Settings.IncludeArchived)
                await vm.SaveSettingsAsync(vm.Settings with { IncludeArchived = includeArchived.IsChecked == true });
            vm.Query = q with
            {
                Bot = bots.SelectedIndex >= 2 ? names[bots.SelectedIndex - 2] : null,
                Unbound = bots.SelectedIndex == 1,
                Priority = priority.SelectedIndex == 0 ? null : Priorities[priority.SelectedIndex - 1],
                Due = (DueFilter)due.SelectedIndex,
                Tags = SplitTags(tags.Text),
                Completed = range,
                From = from,
                To = to
            };
        }, footerLeft: resetBtn);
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
        var clearRange = IconActionButton(LucideIconKind.X, () => vm.Query = vm.Query with { Completed = DoneRange.Any }, 13, tip: "关闭完成时间筛选");
        clearRange.Width = 24;
        clearRange.Height = 24;
        var right = Row(6);
        right.Children.Add(archived);
        right.Children.Add(clearRange);
        Banner.Children.Add(Between(Label("完成时间", "AccentInk", 12.5), right));

        var row = Row(4);
        string[] labels = ["今天", "昨天", "近 7 天", "自定义"];
        foreach (var range in Enum.GetValues<DoneRange>().Skip(1))
            row.Children.Add(ActionButton(labels[(int)range - 1], () => vm.Query = vm.Query with { Completed = range },
                range == vm.Query.Completed ? "ghost selected" : "ghost"));
        Banner.Children.Add(row);
        if (vm.Query.Completed != DoneRange.Custom) return;
        var from = new TextBox { Width = 124, Watermark = "起 YYYY-MM-DD", Text = vm.Query.From?.ToString("yyyy-MM-dd") };
        var to = new TextBox { Width = 124, Watermark = "止 YYYY-MM-DD", Text = vm.Query.To?.ToString("yyyy-MM-dd") };
        var dates = Row(6);
        dates.Children.Add(from);
        dates.Children.Add(to);
        dates.Children.Add(ActionButton("应用", () => _ = Run(() =>
        {
            vm.Query = vm.Query with { From = ParseDate(from.Text), To = ParseDate(to.Text) };
            return Task.CompletedTask;
        }), "toolbar"));
        Banner.Children.Add(dates);
    }
}
