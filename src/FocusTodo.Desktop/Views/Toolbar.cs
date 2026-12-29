using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using FocusTodo.Core;
using FocusTodo.Orca;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private static readonly string[] SortNames = ["优先级", "手动", "到期", "最新", "最旧"];

    private sealed record PriorityOption(
        string? Value,
        string Label,
        string InkKey,
        string DotKey,
        string BgKey,
        string BorderKey,
        bool HollowDot = false);

    private static readonly PriorityOption AllPriorityOption =
        new(null, "全部优先级", "InkSecondary", "InkMuted", "BgControl", "BorderLine", HollowDot: true);

    private static readonly PriorityOption[] PriorityChoiceOptions =
    [
        new("urgent", "紧急", "PriUrgentInk", "PriUrgentDot", "PriUrgentBg", "PriUrgentBorder"),
        new("high", "高", "PriHighInk", "PriHighDot", "PriHighBg", "PriHighBorder"),
        new("medium", "中", "PriMediumInk", "PriMediumDot", "PriMediumBg", "PriMediumBorder"),
        new("low", "低", "PriLowInk", "PriLowDot", "PriLowBg", "PriLowBorder"),
        new("none", "无优先级", "PriNoneInk", "PriNoneDot", "PriNoneBg", "PriNoneBorder", HollowDot: true)
    ];

    private static Control BuildPriorityDot(PriorityOption option, double size = 7.5)
    {
        if (option.HollowDot)
        {
            return BindResource(new Ellipse
            {
                Width = size,
                Height = size,
                Fill = Brushes.Transparent,
                StrokeThickness = 1.5,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }, Shape.StrokeProperty, option.DotKey);
        }
        var dot = BindResource(new Ellipse
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        }, Shape.FillProperty, option.DotKey);
        if (option.Value == "urgent")
        {
            return BindResource(new Border
            {
                Width = size + 4.5,
                Height = size + 4.5,
                CornerRadius = new CornerRadius(999),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = dot
            }, Border.BackgroundProperty, option.BgKey);
        }
        return dot;
    }

    private static Control BuildPriorityChip(PriorityOption option)
    {
        var row = Row(6);
        row.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(BuildPriorityDot(option, 7.5));
        var label = Label(option.Label, option.InkKey, 12.5);
        label.FontWeight = option.HollowDot ? FontWeight.Normal : FontWeight.Medium;
        row.Children.Add(label);

        if (option.HollowDot)
        {
            return new Border
            {
                Padding = new Thickness(4, 2),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = row
            };
        }

        var chip = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = row
        };
        BindResource(chip, Border.BackgroundProperty, option.BgKey);
        BindResource(chip, Border.BorderBrushProperty, option.BorderKey);
        return chip;
    }

    private static ComboBox CreatePriorityComboBox(string name, string? selectedPriority, bool includeAll)
    {
        PriorityOption[] items = includeAll
            ? [AllPriorityOption, .. PriorityChoiceOptions]
            : PriorityChoiceOptions;
        string? targetValue = includeAll ? selectedPriority : (selectedPriority ?? "none");
        int selectedIndex = Array.FindIndex(items, o => string.Equals(o.Value, targetValue, StringComparison.Ordinal));
        if (selectedIndex < 0) selectedIndex = includeAll ? 0 : items.Length - 1;

        var combo = new ComboBox
        {
            Name = name,
            ItemsSource = items,
            SelectedIndex = selectedIndex,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<PriorityOption>((option, _) =>
                option == null ? new Panel() : BuildPriorityChip(option))
        };
        combo.Classes.Add("priority-picker");
        return combo;
    }

    private static readonly string[] BotDotColors =
        ["#A78BFA", "#38BDF8", "#34D399", "#F59E0B", "#F472B6", "#60A5FA"];

    private IReadOnlyList<BotFocusSummary> activeBotsCache = [];
    private readonly Dictionary<string, IBrush> botBrushCache = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<BotFocusSummary> RefreshActiveBotsCache()
    {
        activeBotsCache = vm.ActiveBots;
        botBrushCache.Clear();
        for (int i = 0; i < activeBotsCache.Count; i++)
            botBrushCache[activeBotsCache[i].Name] = Brush.Parse(BotDotColors[i % BotDotColors.Length]);
        return activeBotsCache;
    }

    private IBrush BotDotBrush(string botName)
    {
        if (botBrushCache.TryGetValue(botName, out var cached)) return cached;
        int hash = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(botName));
        return Brush.Parse(BotDotColors[hash % BotDotColors.Length]);
    }

    private Ellipse BotDot(string botName, double size = 7) => new()
    {
        Width = size,
        Height = size,
        Fill = BotDotBrush(botName),
        VerticalAlignment = VerticalAlignment.Center
    };

    private void SetupToolbar()
    {
        drawer.Changed += OnDrawerStateChanged;

        // Smart views
        NavAll.Click += (_, _) => SelectSmartViewAndScroll(SmartView.All);
        NavNeeds.Click += (_, _) => SelectSmartViewAndScroll(SmartView.NeedsYou);
        NavTodayDone.Click += (_, _) => SelectSmartViewAndScroll(SmartView.TodayDone);
        NavArchived.Click += (_, _) => SelectSmartViewAndScroll(SmartView.Archived);
        ClearBotFocusButton.Click += (_, _) =>
        {
            vm.ClearBotFocus();
            Scroller.ScrollToHome();
        };
        GroupByCategoryToggle.Click += async (_, _) => await Run(vm.ToggleGroupByCategoryAsync);
        DrawerGroupByCategoryToggle.Click += async (_, _) => await Run(vm.ToggleGroupByCategoryAsync);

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
            vm.Bridge?.Catalog.ExpireAll();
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

        // Full modal Add Todo (secondary subtle trigger next to inline composer)
        AddButton.Click += (_, _) => Edit(null);

        // Drawer view selector flyout
        DrawerViewSelector.Flyout = BuildMenu(DrawerNavigationOptions, PlacementMode.BottomEdgeAlignedRight);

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
        Undo.Click += async (_, _) =>
        {
            DismissToast();
            await Run(vm.UndoAsync);
        };
    }

    private void OnDrawerStateChanged()
    {
        CancelAllSliceEffects();
        CancelAllEnterEffects();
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
        vm.QuickAddBotRef = null;
        vm.Query = new() { List = vm.Query.List, Sort = vm.Query.Sort };
    }

    private IEnumerable<object> SortOptions() =>
        Enum.GetValues<TodoSort>().Select(sort =>
            MenuOption(SortNames[(int)sort], () => vm.Query = vm.Query with { Sort = sort },
                vm.Query.Sort == sort ? AppIconKind.Check : AppIconKind.ArrowUpDown,
                vm.Query.Sort == sort ? Paint("AccentInk") : null));

    private Control MenuBotDot(string botName) => new Panel
    {
        Width = 14,
        Height = 14,
        Children =
        {
            new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = BotDotBrush(botName),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        }
    };

    private int quickAddBotMenuVersion;

    private MenuFlyout BuildQuickAddBotMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Clear();
        bool menuActive = false;

        void Populate(AvailableBot[]? onlineBots)
        {
            menu.Items.Clear();
            foreach (var option in QuickAddBotMenuOptions(onlineBots))
                menu.Items.Add(option);
        }

        menu.Opening += (_, _) =>
        {
            menuActive = true;
            var version = ++quickAddBotMenuVersion;
            if (vm.Bridge == null)
            {
                Populate(null);
                return;
            }

            var loadTask = vm.Bridge.Catalog.BotsAsync();
            if (loadTask.IsCompletedSuccessfully)
            {
                Populate(loadTask.Result);
                return;
            }

            Populate(null);
            _ = Run(async () =>
            {
                try
                {
                    var loaded = await loadTask;
                    if (version == quickAddBotMenuVersion && menuActive)
                        Populate(loaded);
                }
                catch (OperationCanceledException) when (vm.Shutdown.IsCancellationRequested) { }
                catch
                {
                    // Smooth fallback to ActiveBots without surfacing a blocking error toast.
                }
            });
        };
        menu.Opened += (_, _) => { openMenus++; Interaction(false); };
        menu.Closed += (_, _) =>
        {
            menuActive = false;
            quickAddBotMenuVersion++;
            openMenus = Math.Max(0, openMenus - 1);
            Interaction(false);
        };
        return menu;
    }

    private IEnumerable<object> QuickAddBotMenuOptions(AvailableBot[]? onlineBots)
    {
        var currentRef = vm.QuickAddBotRef;

        yield return MenuOption("不绑 Bot", () => vm.QuickAddBotRef = null,
            currentRef == null ? AppIconKind.Check : null,
            currentRef == null ? Paint("AccentInk") : null);

        var dedupedOnline = onlineBots != null ? DeduplicateOnlineBots(onlineBots) : [];
        RefreshActiveBotsCache();
        var fallbackBots = new List<BotRef>();
        foreach (var localBot in vm.LocalActiveBotCandidates())
        {
            if (dedupedOnline.Any(b => IsSameBotOption(b.Bot, localBot)))
                continue;
            if (fallbackBots.Any(b => IsSameBotOption(b, localBot)))
                continue;
            fallbackBots.Add(localBot);
        }

        BotRef? extraCurrent = null;
        if (currentRef != null)
        {
            bool inOnline = dedupedOnline.Any(b => MatchesBotRef(b.Bot, currentRef));
            bool inFallback = fallbackBots.Any(b => MatchesBotRef(b, currentRef));
            if (!inOnline && !inFallback)
                extraCurrent = currentRef;
        }

        if (dedupedOnline.Length > 0 || fallbackBots.Count > 0 || extraCurrent != null)
            yield return new Separator();

        foreach (var entry in dedupedOnline)
        {
            var targetBot = entry.Bot;
            var item = MenuOption(FormatOnlineBotLabel(entry), () => vm.QuickAddBotRef = targetBot);
            item.Icon = MenuBotDot(targetBot.Name);
            if (currentRef != null && MatchesBotRef(targetBot, currentRef))
            {
                item.FontWeight = FontWeight.SemiBold;
                item.Foreground = Paint("AccentInk");
            }
            yield return item;
        }

        foreach (var localBot in fallbackBots)
        {
            var targetBot = localBot;
            var item = MenuOption(FormatLocalBotLabel(targetBot), () => vm.QuickAddBotRef = targetBot);
            item.Icon = MenuBotDot(targetBot.Name);
            if (currentRef != null && MatchesBotRef(targetBot, currentRef))
            {
                item.FontWeight = FontWeight.SemiBold;
                item.Foreground = Paint("AccentInk");
            }
            yield return item;
        }

        if (extraCurrent != null)
        {
            var selectedRef = extraCurrent;
            var item = MenuOption(FormatLocalBotLabel(selectedRef), () => vm.QuickAddBotRef = selectedRef);
            item.Icon = MenuBotDot(selectedRef.Name);
            item.FontWeight = FontWeight.SemiBold;
            item.Foreground = Paint("AccentInk");
            yield return item;
        }
    }

    private void RenderQuickAddBotButton()
    {
        var botRef = vm.QuickAddBotRef;
        var row = Row(5);
        if (botRef != null)
        {
            var server = botRef.Server;
            var display = FormatLocalBotLabel(botRef);
            row.Children.Add(BotDot(botRef.Name, 6.5));
            var lbl = Label(display, "InkPrimary", 11.5);
            lbl.MaxWidth = IsDrawerMode
                ? (server != null ? 92 : 68)
                : (server != null ? 140 : 96);
            lbl.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(lbl);
            ToolTip.SetTip(QuickAddBotButton, $"新待办默认绑定：{display}");
        }
        else
        {
            row.Children.Add(Label("不绑 Bot", "InkMuted", 11.5));
            ToolTip.SetTip(QuickAddBotButton, "新待办默认绑定的 Bot");
        }
        row.Children.Add(Icons.Create(AppIconKind.ChevronDown, 11, Paint("InkMuted")));
        QuickAddBotButton.Content = row;
    }

    private IEnumerable<object> DrawerNavigationOptions()
    {
        List<object> items =
        [
            MenuOption($"全部待办  ({vm.AllOpenCount})", () => SelectSmartViewAndScroll(SmartView.All), AppIconKind.Layers),
            MenuOption($"需我决策  ({vm.NeedsCount})", () => SelectSmartViewAndScroll(SmartView.NeedsYou), AppIconKind.MessageCircleQuestionMark, Paint("AmberInk")),
            MenuOption($"今天完成  ({vm.TodayDoneCount})", () => SelectSmartViewAndScroll(SmartView.TodayDone), AppIconKind.CircleCheck),
            MenuOption($"已归档  ({vm.ArchivedCount})", () => SelectSmartViewAndScroll(SmartView.Archived), AppIconKind.Archive),
            new Separator()
        ];
        foreach (var list in vm.Store.Lists)
        {
            var id = list.Id;
            items.Add(MenuOption($"{list.Title}  ({vm.ListOpenCount(id)})", () =>
            {
                vm.SelectList(id);
                Scroller.ScrollToHome();
            }, CategoryIconKind(id), Paint(CategoryToneFor(id).InkKey)));
        }
        items.Add(new Separator());
        items.Add(MenuOption("管理分类与导入导出", ShowManageCategories, AppIconKind.Folders));
        return items;
    }

    private void RenderNavigationCounts()
    {
        AllCountText.Text = vm.AllOpenCount.ToString();
        NeedsNumber.Text = vm.NeedsCount.ToString();
        bool hasNeeds = vm.NeedsCount > 0;
        NeedsBadge.IsVisible = hasNeeds;
        NeedsZeroText.IsVisible = !hasNeeds;
        NavNeedsIcon.Foreground = Paint(hasNeeds ? "AmberInk" : "InkSecondary");
        NavNeedsText.Foreground = Paint(hasNeeds ? "AmberInk" : "InkSecondary");
        TodayDoneCountText.Text = vm.TodayDoneCount.ToString();
        ArchivedCountText.Text = vm.ArchivedCount.ToString();
    }

    private void RenderDrawerPills()
    {
        DrawerViewPills.Children.Clear();

        Button Pill(Control content, bool active, Action onClick, string? name = null)
        {
            var btn = new Button { Content = content, Classes = { "drawer-pill" } };
            if (name != null) btn.Name = name;
            if (active) btn.Classes.Add("active");
            btn.Click += (_, _) => onClick();
            return btn;
        }

        if (vm.Query.List is { } activeListId &&
            vm.Store.Lists.FirstOrDefault(l => l.Id == activeListId) is { } activeList)
        {
            var catChip = Row(5);
            catChip.Children.Add(Icons.Create(CategoryIconKind(activeList.Id), 12, Paint(CategoryToneFor(activeList.Id).InkKey)));
            var catText = Label($"{activeList.Title} {vm.ListOpenCount(activeList.Id)}", "InkPrimary", 12);
            catText.MaxWidth = 112;
            catText.TextTrimming = TextTrimming.CharacterEllipsis;
            catChip.Children.Add(catText);
            catChip.Children.Add(Icons.Create(AppIconKind.X, 11, Paint("InkMuted")));
            var catBtn = Pill(catChip, active: true, () => SelectSmartViewAndScroll(SmartView.All), "DrawerPillActiveCategory");
            ToolTip.SetTip(catBtn, $"当前分类：{activeList.Title}（点击返回全部待办）");
            DrawerViewPills.Children.Add(catBtn);
            ToolTip.SetTip(DrawerViewSelector, $"当前分类：{activeList.Title} · 切换视图与分类");
        }
        else if (vm.ActiveSmartView == SmartView.Archived)
        {
            var archChip = Row(5);
            archChip.Children.Add(Icons.Create(AppIconKind.Archive, 12, Paint("InkPrimary")));
            archChip.Children.Add(Label($"已归档 {vm.ArchivedCount}", "InkPrimary", 12));
            archChip.Children.Add(Icons.Create(AppIconKind.X, 11, Paint("InkMuted")));
            var archBtn = Pill(archChip, active: true, () => SelectSmartViewAndScroll(SmartView.All), "DrawerPillArchived");
            ToolTip.SetTip(archBtn, "当前查看已归档（点击返回全部待办）");
            DrawerViewPills.Children.Add(archBtn);
            ToolTip.SetTip(DrawerViewSelector, "当前视图：已归档 · 切换视图与分类");
        }
        else
        {
            ToolTip.SetTip(DrawerViewSelector, "全部视图与分类");
        }

        bool inAll = vm.Query.List == null && vm.ActiveSmartView == SmartView.All && vm.Query.Bot == null;
        DrawerViewPills.Children.Add(Pill(Label($"全部 {vm.AllOpenCount}", inAll ? "InkPrimary" : "InkSecondary", 12),
            inAll, () => SelectSmartViewAndScroll(SmartView.All), "DrawerPillAll"));

        var needsContent = Row(5);
        if (vm.NeedsCount > 0)
        {
            needsContent.Children.Add(new Ellipse
            {
                Width = 6, Height = 6, Fill = Paint("AmberInk"), VerticalAlignment = VerticalAlignment.Center
            });
        }
        needsContent.Children.Add(Label($"决策 {vm.NeedsCount}",
            vm.ActiveSmartView == SmartView.NeedsYou ? "InkPrimary" : (vm.NeedsCount > 0 ? "AmberInk" : "InkSecondary"), 12));
        DrawerViewPills.Children.Add(Pill(needsContent, vm.ActiveSmartView == SmartView.NeedsYou,
            () => SelectSmartViewAndScroll(SmartView.NeedsYou), "DrawerPillNeeds"));

        DrawerViewPills.Children.Add(Pill(Label($"今日 {vm.TodayDoneCount}",
            vm.ActiveSmartView == SmartView.TodayDone ? "InkPrimary" : "InkSecondary", 12),
            vm.ActiveSmartView == SmartView.TodayDone, () => SelectSmartViewAndScroll(SmartView.TodayDone), "DrawerPillToday"));

        foreach (var bot in activeBotsCache)
        {
            var botName = bot.Name;
            bool botActive = string.Equals(vm.Query.Bot, botName, StringComparison.OrdinalIgnoreCase);
            var chip = Row(5);
            chip.Children.Add(BotDot(botName, 6.5));
            chip.Children.Add(Label(botName, botActive ? "InkPrimary" : "InkSecondary", 12));
            DrawerViewPills.Children.Add(Pill(chip, botActive, () =>
            {
                vm.ToggleBotFocus(botName);
                Scroller.ScrollToHome();
            }));
        }
    }

    private void RenderToolbar()
    {
        Pin.Classes.Set("selected", drawer.State == DrawerState.Pinned);
        PinIcon.Kind = drawer.State == DrawerState.Pinned ? AppIconKind.PinOff : AppIconKind.Pin;
        ToolTip.SetTip(Pin, drawer.State == DrawerState.Pinned ? "取消锁定" : "锁定抽屉");

        ToolTip.SetTip(Sort, "排序 · " + SortNames[(int)vm.Query.Sort]);
        ToolTip.SetTip(DrawerSort, "排序 · " + SortNames[(int)vm.Query.Sort]);

        ViewTitle.Text = vm.CurrentViewTitle;
        int viewItemCount = vm.ArchivedOnly
            ? vm.Open.Count() + vm.Completed.Count()
            : vm.ActiveSmartView == SmartView.TodayDone
                ? vm.VisibleCompleted.Count()
                : vm.Open.Count();
        ViewCountText.Text = $"{viewItemCount} 项";
        ClearBotFocusButton.IsVisible = vm.Query.Bot != null;

        bool canGroup = vm.CanGroupByCategory;
        bool grouped = vm.Settings.GroupByCategory;
        var groupTip = grouped ? "按分类分组中，点击切换为平铺列表" : "平铺显示中，点击切换为按分类分组";
        GroupByCategoryToggle.IsVisible = canGroup;
        GroupByCategoryToggle.Classes.Set("selected", grouped);
        if (canGroup)
        {
            var toggleContent = Row(5);
            toggleContent.VerticalAlignment = VerticalAlignment.Center;
            toggleContent.Children.Add(Icons.Create(AppIconKind.Folders, 13,
                Paint(grouped ? "AccentInk" : "InkSecondary"), 1.8));
            toggleContent.Children.Add(Label("按分类分组", grouped ? "AccentInk" : "InkSecondary", 12));
            GroupByCategoryToggle.Content = toggleContent;
            ToolTip.SetTip(GroupByCategoryToggle, groupTip);
        }
        DrawerGroupByCategoryToggle.IsVisible = canGroup;
        DrawerGroupByCategoryToggle.Classes.Set("selected", grouped);
        if (canGroup) ToolTip.SetTip(DrawerGroupByCategoryToggle, groupTip);

        // Smart view active highlight
        bool inList = vm.Query.List != null;
        bool hasBotFocus = vm.Query.Bot != null;
        NavAll.Classes.Set("active", !inList && !hasBotFocus && vm.ActiveSmartView == SmartView.All);
        NavNeeds.Classes.Set("active", !inList && vm.ActiveSmartView == SmartView.NeedsYou);
        NavTodayDone.Classes.Set("active", !inList && vm.ActiveSmartView == SmartView.TodayDone);
        NavArchived.Classes.Set("active", !inList && vm.ActiveSmartView == SmartView.Archived);

        RenderNavigationCounts();

        // Sidebar Bot Focus section
        var activeBots = activeBotsCache;
        BotFocusSection.IsVisible = activeBots.Count > 0;
        BotFocusPanel.Children.Clear();
        foreach (var bot in activeBots)
        {
            var botName = bot.Name;
            bool active = string.Equals(vm.Query.Bot, botName, StringComparison.OrdinalIgnoreCase);
            var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
            var dot = BotDot(botName, 7);
            dot.Margin = new Thickness(4, 0, 10, 0);
            grid.Children.Add(dot);

            var title = new TextBlock
            {
                Text = botName,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(title, 1);
            grid.Children.Add(title);

            var countText = new TextBlock
            {
                Text = bot.OpenCount.ToString(),
                FontSize = 11.5,
                Foreground = Paint(active ? "InkPrimary" : "InkMuted"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(countText, 2);
            grid.Children.Add(countText);

            var btn = new Button
            {
                Content = grid,
                Classes = { "nav" },
                Tag = new BotFocusTag(botName)
            };
            if (active) btn.Classes.Add("active");
            ToolTip.SetTip(btn, active ? $"取消按 {botName} 聚焦" : $"只看 {botName} 的待办");
            btn.Click += (_, _) =>
            {
                vm.ToggleBotFocus(botName);
                Scroller.ScrollToHome();
            };
            BotFocusPanel.Children.Add(btn);
        }

        // Sidebar Categories section (smart visibility: converge when only single default list exists)
        bool multiCategory = vm.Store.Lists.Count > 1;
        CategoriesHeaderText.Text = multiCategory ? "我的分类" : "分类";
        CategoryListPanel.IsVisible = multiCategory;
        CategoryListPanel.Children.Clear();
        if (multiCategory)
        {
            foreach (var list in vm.Store.Lists)
            {
                var id = list.Id;
                bool active = vm.Query.List == id;
                var count = vm.ListOpenCount(id);
                var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
                var icon = Icons.Create(CategoryIconKind(id), 14.5, Paint(CategoryToneFor(id).InkKey));
                icon.Margin = new Thickness(0, 0, 8, 0);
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
                    FontSize = 11.5,
                    Foreground = Paint(active ? "InkPrimary" : "InkMuted"),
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
        }

        if (IsDrawerMode) RenderDrawerPills();

        // Filter & Completion banner state
        bool otherFilters = vm.Query.Priority != null || vm.Query.Unbound ||
            vm.Query.Tags.Length > 0 || vm.Query.Due != DueFilter.Any;
        bool filtered = otherFilters || vm.Query.Bot != null;
        bool hasRange = vm.Query.Completed != DoneRange.Any;
        Filter.Classes.Set("selected", filtered || hasRange);
        DrawerFilter.Classes.Set("selected", filtered || hasRange);

        ActiveFilterRow.IsVisible = otherFilters;
        if (otherFilters)
        {
            var resetContent = Row(5);
            resetContent.Children.Add(Icons.Create(AppIconKind.X, 13, Paint("AccentInk")));
            resetContent.Children.Add(Label("清除筛选", "AccentInk", 12));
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

    private sealed record BotFocusTag(string BotName);

    private static MenuItem MenuOption(string label, Action action, AppIconKind? icon = null, IBrush? iconBrush = null)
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
        var message = Label(description, "InkSecondary", 13);
        message.TextWrapping = TextWrapping.Wrap;
        message.LineHeight = 21;
        ShowDialog(title, AppIconKind.Trash, message, "确认", confirm);
    }

    private void RenderEmptyState()
    {
        var empty = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 48)
        };
        empty.Children.Add(Icons.Create(AppIconKind.Inbox, 30, Paint("InkMuted"), 1.5));
        empty.Children.Add(Label("当前视图暂无待办", "InkMuted", 13));
        Cards.Children.Add(empty);
    }

    private static double CompletedHeaderTopMargin(bool hasOpenItems) => hasOpenItems ? 16 : 6;

    private void RenderCompleted(int openCount)
    {
        var allCompleted = vm.Completed.ToList();
        var visibleItems = vm.VisibleCompleted.ToList();
        if (allCompleted.Count == 0 && openCount == 0)
        {
            if (ActiveSliceCount == 0) RenderEmptyState();
            return;
        }
        if (allCompleted.Count == 0) return;

        bool scopeRestricted = vm.Query.Completed == DoneRange.Any &&
            vm.CompletedScope != CompletedTimeScope.All &&
            visibleItems.Count < allCompleted.Count;
        var scopeName = vm.CompletedScope == CompletedTimeScope.Today ? "今天" : "近 7 天";
        var completedHeading = scopeRestricted && (visibleItems.Count == 0 || !string.IsNullOrWhiteSpace(vm.Query.Search))
            ? visibleItems.Count == 0
                ? $"已完成 0（当前筛选：{scopeName}）"
                : $"已完成 {visibleItems.Count}（当前筛选：{scopeName}，共 {allCompleted.Count} 条）"
            : $"已完成 {visibleItems.Count}";

        var headerRow = Row(6);
        headerRow.Children.Add(Icons.Create(
            vm.CompletedVisible ? AppIconKind.ChevronDown : AppIconKind.ChevronRight,
            13, Paint("InkMuted")));
        headerRow.Children.Add(Label(completedHeading, "InkMuted", 12));

        var header = new Button
        {
            Name = "CompletedHeader",
            Content = headerRow,
            Classes = { "ghost" },
            Padding = new Thickness(4, 3),
            Margin = new Thickness(-4, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        header.Click += (_, _) => vm.ShowCompleted = !vm.ShowCompleted;

        var rightBar = Row(6);
        rightBar.VerticalAlignment = VerticalAlignment.Center;

        // Inline Today / Last 7 Days / All range pills (when not already using modal Completed filter)
        if (vm.Query.Completed == DoneRange.Any)
        {
            var pills = Row(2);
            Button ScopePill(string text, CompletedTimeScope scope, string name)
            {
                var b = new Button { Name = name, Content = text, Classes = { "range-pill" } };
                if (vm.CompletedScope == scope) b.Classes.Add("active");
                b.Click += (_, _) =>
                {
                    vm.CompletedScope = scope;
                    if (!vm.ShowCompleted) vm.ShowCompleted = true;
                };
                return b;
            }
            pills.Children.Add(ScopePill("今天", CompletedTimeScope.Today, "DoneScopeToday"));
            pills.Children.Add(ScopePill("近 7 天", CompletedTimeScope.LastSevenDays, "DoneScopeWeek"));
            pills.Children.Add(ScopePill("全部", CompletedTimeScope.All, "DoneScopeAll"));
            rightBar.Children.Add(pills);
        }

        if (vm.CompletedVisible && visibleItems.Count > 0)
        {
            var active = visibleItems.Where(t => t.ArchivedAt == null).ToList();
            if (active.Count > 0)
                rightBar.Children.Add(ActionButton("归档", () => _ = Run(() => vm.ArchiveAsync(active)), "ghost"));
            rightBar.Children.Add(ActionButton("清除", () => Confirm("清除已完成",
                $"确认删除当前结果中的 {visibleItems.Count} 条已完成待办？", () => vm.DeleteAsync(visibleItems)), "ghost"));
        }

        var sectionHeader = new Border
        {
            BorderBrush = Paint("BorderHairline"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, CompletedHeaderTopMargin(openCount > 0), 0, 4),
            Padding = new Thickness(0, 11, 0, 2),
            Child = Between(header, rightBar)
        };
        Cards.Children.Add(sectionHeader);

        if (vm.CompletedVisible)
        {
            if (visibleItems.Count == 0 && scopeRestricted)
            {
                var hintRow = Row(6);
                hintRow.Margin = new Thickness(4, 6, 4, 8);
                hintRow.Children.Add(Label($"当前仅显示「{scopeName}」已完成项，另有 {allCompleted.Count} 条更早完成项", "InkMuted", 12));
                var showAllBtn = ActionButton("查看全部", () => vm.CompletedScope = CompletedTimeScope.All, "ghost");
                showAllBtn.Name = "ShowAllCompletedScope";
                showAllBtn.FontSize = 12;
                showAllBtn.Padding = new Thickness(6, 2);
                hintRow.Children.Add(showAllBtn);
                Cards.Children.Add(hintRow);
            }
            for (int i = 0; i < visibleItems.Count; i++)
                AddHairlineRow(Card(visibleItems[i]), i > 0);
        }
    }

    private static ComboBox Choice(string[] values, int selected) =>
        new() { ItemsSource = values, SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, values.Length - 1)), HorizontalAlignment = HorizontalAlignment.Stretch };

    private void Filters()
    {
        var q = vm.Query;
        var names = vm.Store.Todos.Select(TodoQuery.ResolvedBotName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var bots = Choice(["全部 Bot", "未绑定", .. names], q.Unbound ? 1 : q.Bot == null ? 0 : Array.IndexOf(names, q.Bot) + 2);
        var priority = CreatePriorityComboBox("FilterPriorityChoice", q.Priority, includeAll: true);
        var due = Choice(["全部到期日", "已过期", "今天到期", "七天内到期", "无到期日"], (int)q.Due);
        var tags = new TextBox { Watermark = "多个标签以逗号分隔", Text = string.Join(", ", q.Tags) };

        string[] rangeLabels = ["不限", "今天", "昨天", "近 7 天", "自定义"];
        var completed = Choice(rangeLabels, (int)q.Completed);
        var fromField = CreateDatePicker("FilterFrom", q.From, "起 YYYY-MM-DD");
        var toField = CreateDatePicker("FilterTo", q.To, "止 YYYY-MM-DD");
        var customDates = new Grid { ColumnDefinitions = new("*,Auto,*"), IsVisible = q.Completed == DoneRange.Custom };
        customDates.Children.Add(fromField.Control);
        var toSep = Label("至", "InkMuted", 12);
        toSep.Margin = new Thickness(8, 0);
        Grid.SetColumn(toSep, 1);
        customDates.Children.Add(toSep);
        Grid.SetColumn(toField.Control, 2);
        customDates.Children.Add(toField.Control);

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
                BindResource(new Border { Height = 1, Margin = new Thickness(0, 2) }, Border.BackgroundProperty, "BorderLine"),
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

        ShowDialog("筛选待办", AppIconKind.ListFilter, form, "应用", async () =>
        {
            var range = (DoneRange)completed.SelectedIndex;
            DateOnly? from = range == DoneRange.Custom ? fromField.ResolveDate() : null;
            DateOnly? to = range == DoneRange.Custom ? toField.ResolveDate() : null;
            if (includeArchived.IsChecked == true != vm.Settings.IncludeArchived)
                await vm.SaveSettingsAsync(vm.Settings with { IncludeArchived = includeArchived.IsChecked == true });
            var selectedBot = bots.SelectedIndex >= 2 ? names[bots.SelectedIndex - 2] : null;
            vm.Query = q with
            {
                Bot = selectedBot,
                Unbound = bots.SelectedIndex == 1,
                Priority = (priority.SelectedItem as PriorityOption)?.Value,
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
        var clearRange = IconActionButton(AppIconKind.X, () => vm.Query = vm.Query with { Completed = DoneRange.Any }, 13, tip: "关闭完成时间筛选");
        clearRange.Width = 24;
        clearRange.Height = 24;
        var right = Row(6);
        right.Children.Add(archived);
        right.Children.Add(clearRange);
        Banner.Children.Add(Between(Label("完成时间", "AccentInk", 12), right));

        var row = Row(4);
        string[] labels = ["今天", "昨天", "近 7 天", "自定义"];
        foreach (var range in Enum.GetValues<DoneRange>().Skip(1))
            row.Children.Add(ActionButton(labels[(int)range - 1], () => vm.Query = vm.Query with { Completed = range },
                range == vm.Query.Completed ? "ghost selected" : "ghost"));
        Banner.Children.Add(row);
        if (vm.Query.Completed != DoneRange.Custom) return;
        var from = CreateDatePicker("BannerFrom", vm.Query.From, "起 YYYY-MM-DD");
        var to = CreateDatePicker("BannerTo", vm.Query.To, "止 YYYY-MM-DD");
        var dates = new Grid { ColumnDefinitions = new("*,6,*,6,Auto") };
        dates.Children.Add(from.Control);
        Grid.SetColumn(to.Control, 2);
        dates.Children.Add(to.Control);
        var applyBtn = ActionButton("应用", () => _ = Run(() =>
        {
            vm.Query = vm.Query with { From = from.ResolveDate(), To = to.ResolveDate() };
            return Task.CompletedTask;
        }), "toolbar");
        Grid.SetColumn(applyBtn, 4);
        dates.Children.Add(applyBtn);
        Banner.Children.Add(dates);
    }
}
