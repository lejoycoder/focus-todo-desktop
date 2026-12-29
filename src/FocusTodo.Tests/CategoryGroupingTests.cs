using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class CategoryGroupingTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-cat-group-").FullName);
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
    public void Dispose() => Directory.Delete(paths.Directory, true);

    [Fact]
    public void CategoryPaletteAssignsSlateToDefaultAndCyclesFiveCollisionFreeTonesForCustomLists()
    {
        var lists = new List<TodoList>
        {
            new("default", "收件箱"),
            new("c1", "产品研发"),
            new("c2", "团队协作"),
            new("c3", "客户现场"),
            new("c4", "个人学习"),
            new("c5", "长期规划"),
            new("c6", "循环第六个")
        };

        var defaultTone = CategoryPalette.Resolve("default", lists);
        Assert.Equal("CatSlate", defaultTone.Prefix);
        Assert.Equal("CatSlateInk", defaultTone.InkKey);
        Assert.Equal("CatSlateBg", defaultTone.BgKey);
        Assert.Equal("CatSlateBorder", defaultTone.BorderKey);
        Assert.Equal(defaultTone, CategoryPalette.Resolve(null, lists));
        Assert.Equal(defaultTone, CategoryPalette.Resolve("", lists));

        Assert.Equal("CatIndigo", CategoryPalette.Resolve("c1", lists).Prefix);
        Assert.Equal("CatTeal", CategoryPalette.Resolve("c2", lists).Prefix);
        Assert.Equal("CatEmerald", CategoryPalette.Resolve("c3", lists).Prefix);
        Assert.Equal("CatSky", CategoryPalette.Resolve("c4", lists).Prefix);
        Assert.Equal("CatPlum", CategoryPalette.Resolve("c5", lists).Prefix);
        Assert.Equal("CatIndigo", CategoryPalette.Resolve("c6", lists).Prefix);

        var allTones = new[] { CategoryPalette.DefaultTone }.Concat(CategoryPalette.CustomTones).ToList();
        Assert.Equal(6, allTones.Count);
        Assert.Equal(6, allTones.Select(t => t.Prefix).Distinct().Count());
        foreach (var tone in allTones)
        {
            Assert.DoesNotContain("Amber", tone.InkKey, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Red", tone.InkKey, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Orange", tone.InkKey, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual("AmberInk", tone.InkKey);
            Assert.NotEqual("RedInk", tone.InkKey);
            Assert.EndsWith("Ink", tone.InkKey);
            Assert.EndsWith("Bg", tone.BgKey);
            Assert.EndsWith("Border", tone.BorderKey);
        }

        // Custom index ignores default's position in the list.
        var reorderedLists = new List<TodoList> { new("c1", "产品研发"), new("default", "收件箱"), new("c2", "团队协作") };
        Assert.Equal("CatIndigo", CategoryPalette.Resolve("c1", reorderedLists).Prefix);
        Assert.Equal("CatTeal", CategoryPalette.Resolve("c2", reorderedLists).Prefix);
        Assert.Equal("CatSlate", CategoryPalette.Resolve("default", reorderedLists).Prefix);
    }

    [Fact]
    public async Task OpenGroupsPinsNeedsYouFirstFollowsStoreListsOrderSkipsEmptyAndPreservesSort()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("产品研发");
        var dev = vm.CurrentList;
        await vm.CreateListAsync("空分类");
        await vm.CreateListAsync("团队协作");
        var team = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        await vm.AddAsync(new Todo("team-low", "团队低优", 100) { List = team, Priority = "low", Due = "2027-01-20" });
        await vm.AddAsync(new Todo("team-urgent", "团队紧急", 200) { List = team, Priority = "urgent", Due = "2027-01-10" });
        await vm.AddAsync(new Todo("default-a", "收件箱任务", 300));
        await vm.AddAsync(new Todo("dev-mid", "研发中优", 400) { List = dev, Priority = "medium", Due = "2027-01-15" });
        await vm.AddAsync(new Todo("dev-high", "研发高优", 500) { List = dev, Priority = "high", Due = "2027-01-05" });
        await vm.AddAsync(new Todo("need-team", "团队需决策", 600)
        {
            List = team,
            Priority = "low",
            BotItem = new("CEO", 12) { Status = "needs_you" }
        });
        await vm.AddAsync(new Todo("need-default", "收件箱需决策", 700)
        {
            Priority = "high",
            BotItem = new("Shirley", 408) { Status = "needs_you" }
        });
        await vm.AddAsync(new Todo("done-dev", "研发已完成", 800)
        {
            List = dev,
            Done = true,
            DoneAt = clock.GetUtcNow().ToUnixTimeMilliseconds()
        });

        Assert.True(vm.CanGroupByCategory);
        Assert.True(vm.IsGroupedByCategory);

        // Default sort = Priority: needs_you pinned first (ordered by Priority), then Store.Lists order skipping "空分类"
        var groups = vm.OpenGroups;
        Assert.Equal(4, groups.Count);

        Assert.Equal(TodoGroupKind.NeedsYou, groups[0].Kind);
        Assert.Equal(TodoGroupSection.NeedsYouGroupKey, groups[0].GroupKey);
        Assert.Null(groups[0].ListId);
        Assert.Equal("需我决策", groups[0].Title);
        Assert.Equal(["need-default", "need-team"], groups[0].Items.Select(t => t.Id));

        Assert.Equal(TodoGroupKind.Category, groups[1].Kind);
        Assert.Equal("default", groups[1].ListId);
        Assert.Equal("CatSlate", groups[1].Tone!.Prefix);
        Assert.Equal(["default-a"], groups[1].Items.Select(t => t.Id));

        Assert.Equal(TodoGroupKind.Category, groups[2].Kind);
        Assert.Equal(dev, groups[2].ListId);
        Assert.Equal("CatIndigo", groups[2].Tone!.Prefix);
        Assert.Equal(["dev-high", "dev-mid"], groups[2].Items.Select(t => t.Id));

        Assert.Equal(TodoGroupKind.Category, groups[3].Kind);
        Assert.Equal(team, groups[3].ListId);
        Assert.Equal("CatEmerald", groups[3].Tone!.Prefix);
        Assert.Equal(["team-urgent", "team-low"], groups[3].Items.Select(t => t.Id));

        // Sort = Newest preserves Newest inside every group
        vm.Query = vm.Query with { Sort = TodoSort.Newest };
        var newestGroups = vm.OpenGroups;
        Assert.Equal(["need-default", "need-team"], newestGroups[0].Items.Select(t => t.Id));
        Assert.Equal(["dev-high", "dev-mid"], newestGroups[2].Items.Select(t => t.Id));
        Assert.Equal(["team-urgent", "team-low"], newestGroups[3].Items.Select(t => t.Id));

        // Sort = Oldest flips within each group while keeping Store.Lists section order
        vm.Query = vm.Query with { Sort = TodoSort.Oldest };
        var oldestGroups = vm.OpenGroups;
        Assert.Equal(["need-team", "need-default"], oldestGroups[0].Items.Select(t => t.Id));
        Assert.Equal(["dev-mid", "dev-high"], oldestGroups[2].Items.Select(t => t.Id));
        Assert.Equal(["team-low", "team-urgent"], oldestGroups[3].Items.Select(t => t.Id));

        // Sort = Due preserves Due inside each group
        vm.Query = vm.Query with { Sort = TodoSort.Due };
        var dueGroups = vm.OpenGroups;
        Assert.Equal(["dev-high", "dev-mid"], dueGroups[2].Items.Select(t => t.Id));
        Assert.Equal(["team-urgent", "team-low"], dueGroups[3].Items.Select(t => t.Id));
    }

    [Fact]
    public async Task GroupingDisablesForSingleCategorySingleListFilterTodayDoneArchivedAndFlatSetting()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("solo", "单分类待办", 100));

        // Only single default list -> never groups
        Assert.False(vm.CanGroupByCategory);
        Assert.False(vm.IsGroupedByCategory);
        Assert.Empty(vm.OpenGroups);

        // Add second list -> selected into that single list -> still does not group
        await vm.CreateListAsync("研发");
        var dev = vm.CurrentList;
        await vm.AddAsync(new Todo("dev1", "研发待办", 200) { List = dev });
        Assert.Equal(dev, vm.Query.List);
        Assert.False(vm.CanGroupByCategory);
        Assert.False(vm.IsGroupedByCategory);
        Assert.Empty(vm.OpenGroups);

        // Cross-category All view -> groups enabled
        vm.SelectSmartView(SmartView.All);
        Assert.True(vm.CanGroupByCategory);
        Assert.True(vm.IsGroupedByCategory);
        Assert.Equal(2, vm.OpenGroups.Count);

        // TodayDone & Archived stay flat
        vm.SelectSmartView(SmartView.TodayDone);
        Assert.False(vm.CanGroupByCategory);
        Assert.False(vm.IsGroupedByCategory);
        Assert.Empty(vm.OpenGroups);

        vm.SelectSmartView(SmartView.Archived);
        Assert.False(vm.CanGroupByCategory);
        Assert.False(vm.IsGroupedByCategory);
        Assert.Empty(vm.OpenGroups);

        // Toggle flat mode via ToggleGroupByCategoryAsync persists only to desktop-settings.json
        vm.SelectSmartView(SmartView.All);
        await vm.ToggleGroupByCategoryAsync();
        Assert.True(vm.CanGroupByCategory);
        Assert.False(vm.IsGroupedByCategory);
        Assert.Empty(vm.OpenGroups);
        Assert.False((await new DesktopSettingsStore(paths).ReadAsync()).GroupByCategory);

        await vm.ToggleGroupByCategoryAsync();
        Assert.True(vm.IsGroupedByCategory);
        Assert.Equal(2, vm.OpenGroups.Count);
        Assert.True((await new DesktopSettingsStore(paths).ReadAsync()).GroupByCategory);
    }

    [Fact]
    public async Task CollapsedGroupKeysPersistAcrossViewSwitchesWithinSession()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("研发");
        var dev = vm.CurrentList;
        vm.SelectSmartView(SmartView.All);

        var key = TodoGroupSection.CategoryGroupKey(dev);
        Assert.False(vm.IsGroupCollapsed(key));
        vm.ToggleGroupCollapsed(key);
        Assert.True(vm.IsGroupCollapsed(key));

        // Switch views and return -> collapse state preserved
        vm.SelectList(dev);
        vm.SelectSmartView(SmartView.NeedsYou);
        vm.SelectSmartView(SmartView.All);
        Assert.True(vm.IsGroupCollapsed(key));

        vm.ToggleGroupCollapsed(key);
        Assert.False(vm.IsGroupCollapsed(key));
    }

    [Fact]
    public void DropResolutionDistinguishesReorderCrossCategoryMoveAndInvalidDrops()
    {
        var def1 = new Todo("d1", "默认1", 1);
        var def2 = new Todo("d2", "默认2", 2);
        var dev1 = new Todo("v1", "研发1", 3) { List = "dev" };
        var doneDev = new Todo("vd", "研发已完成", 4) { List = "dev", Done = true, DoneAt = 10 };
        var needDef = new Todo("nd", "默认决策", 5) { BotItem = new("Sam", 1) { Status = "needs_you" } };
        var needDev = new Todo("nv", "研发决策", 6) { List = "dev", BotItem = new("Sam", 2) { Status = "needs_you" } };

        // Header drops
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.MoveToCategory, "dev"),
            CategoryGroupProjection.ResolveDropOnCategoryHeader(def1, TodoGroupKind.Category, "dev"));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.None),
            CategoryGroupProjection.ResolveDropOnCategoryHeader(def1, TodoGroupKind.Category, "default"));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.None),
            CategoryGroupProjection.ResolveDropOnCategoryHeader(def1, TodoGroupKind.NeedsYou, null));

        // Grouped card drops
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.Reorder),
            CategoryGroupProjection.ResolveDropOnCard(def1, def2, isGroupedOpenView: true, pinNeedsYou: true));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.MoveToCategory, "dev"),
            CategoryGroupProjection.ResolveDropOnCard(def1, dev1, isGroupedOpenView: true, pinNeedsYou: true));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.MoveToCategory, "dev"),
            CategoryGroupProjection.ResolveDropOnCard(def1, needDev, isGroupedOpenView: true, pinNeedsYou: true));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.None),
            CategoryGroupProjection.ResolveDropOnCard(def1, needDef, isGroupedOpenView: true, pinNeedsYou: true));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.Reorder),
            CategoryGroupProjection.ResolveDropOnCard(needDef, needDev, isGroupedOpenView: true, pinNeedsYou: true));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.MoveToCategory, "dev"),
            CategoryGroupProjection.ResolveDropOnCard(needDef, dev1, isGroupedOpenView: true, pinNeedsYou: true));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.None),
            CategoryGroupProjection.ResolveDropOnCard(needDef, def2, isGroupedOpenView: true, pinNeedsYou: true));

        // Flat mode and done target never hijack Reorder into MoveToCategory
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.Reorder),
            CategoryGroupProjection.ResolveDropOnCard(def1, dev1, isGroupedOpenView: false, pinNeedsYou: true));
        Assert.Equal(
            new CardDropResolution(CardDropActionKind.Reorder),
            CategoryGroupProjection.ResolveDropOnCard(def1, doneDev, isGroupedOpenView: true, pinNeedsYou: true));
    }
}
