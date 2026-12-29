using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class MainViewModelTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-ui-").FullName);
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
    public void Dispose() => Directory.Delete(paths.Directory, true);

    [Fact]
    public async Task CreateEditCompleteAndReopenInRenamedListThenRemoveList()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.RefreshAsync();
        await vm.CreateListAsync("  验收  ");
        var id = vm.Query.List!;
        await vm.RenameAsync(id, "验收清单");
        Assert.Equal("验收清单", vm.Store.Lists.Single(x => x.Id == id).Title);
        await vm.AddAsync("初稿");
        var todo = Assert.Single(vm.Open);
        Assert.Equal(id, todo.List);
        await vm.UpdateAsync(todo, todo with { Text = "复核", Priority = "high" });
        await vm.ToggleDoneAsync(vm.Open.Single());
        Assert.Empty(vm.Open);
        Assert.False(vm.CompletedVisible);
        var done = Assert.Single(vm.Completed);
        Assert.NotNull(done.DoneAt);
        vm.Query = vm.Query with { Search = done.Ref! };
        Assert.True(vm.CompletedVisible);
        await vm.ToggleDoneAsync(done);
        Assert.Null(vm.Open.Single().DoneAt);
        await vm.DeleteListAsync(id);
        await vm.RefreshAsync();
        Assert.Equal("复核", Assert.Single(vm.Open).Text);
        Assert.Null(vm.Open.Single().List);
        Assert.Equal("default", Assert.Single(vm.Store.Lists).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => vm.DeleteListAsync("default"));
    }

    [Fact]
    public async Task ImportedNeedsYouLeadsAcrossListsButRespectsFiltersAndExportScope()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.ImportAsync("- [ ] 首项 !urgent #qa due:today");
        await vm.ImportAsync("""
            {"format":"focus-todo","lists":[{"id":"x","title":"研发"}],"todos":[
              {"id":"bot","text":"审批","list":"x","bot":{"name":"Sam"},"botItem":{"botName":"Sam","itemNumber":8,"status":"needs_you"}}]}
            """);
        Assert.Equal("审批", vm.Open.First().Text);
        Assert.Equal(1, vm.NeedsCount);
        vm.Query = new() { Priority = "urgent", Tags = ["qa"], Due = DueFilter.Today, Unbound = true };
        Assert.Equal("首项", Assert.Single(vm.Open).Text);
        Assert.DoesNotContain("审批", vm.ExportMarkdown());
        Assert.Contains("审批", vm.ExportJson());
        vm.Query = new() { Bot = "sam" };
        await vm.ToggleDoneAsync(Assert.Single(vm.Open));
        Assert.Equal(0, vm.NeedsCount);
    }

    [Fact]
    public async Task ChecklistUsesLinePositionAndKeepsExpandedState()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync("# 计划\n- [ ] 相同\n- [ ] 相同\n正文\n下一页\n最后");
        var item = vm.Open.Single();
        Assert.False(vm.IsExpanded(item));
        vm.ToggleExpanded(item);
        await vm.ToggleStepAsync(item, 2);
        var edited = vm.Open.Single();
        Assert.Contains("- [ ] 相同\n- [x] 相同", edited.Text);
        Assert.True(vm.IsExpanded(edited));
        vm.ToggleExpanded(edited);
        Assert.False(vm.IsExpanded(edited));
    }

    [Fact]
    public async Task DefaultListAndEmptyTagsOnlyClearPreviouslyPopulatedFields()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync("初稿");
        var original = Assert.Single(vm.Open);
        var other = new MainViewModel(paths, clock);
        await other.RefreshAsync();
        await other.CreateListAsync("评审");
        await other.UpdateAsync(original, original with { List = other.CurrentList, Tags = ["外部"] });

        await vm.UpdateAsync(original, original with { Text = "定稿", List = "default", Tags = [] });
        var merged = Assert.Single(vm.Open);
        Assert.Equal(other.CurrentList, merged.List);
        Assert.Equal(["外部"], merged.Tags!);
        Assert.Null(vm.UndoLabel);

        await vm.UpdateAsync(merged, merged with { List = "default", Tags = [] });
        await vm.RefreshAsync();
        var cleared = Assert.Single(vm.Open);
        Assert.Null(cleared.List);
        Assert.Null(cleared.Tags);
    }

    [Fact]
    public async Task UndoReorderMoveArchiveAndDeleteWithoutRollingBackAnotherWriter()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync("A");
        await vm.AddAsync("B");
        var a = vm.Open.First();
        await vm.ReorderAsync(a, vm.Open.Last());
        Assert.Equal(TodoSort.Manual, vm.Query.Sort);
        Assert.Equal("B", vm.Open.First().Text);
        await vm.UndoAsync();
        Assert.Equal(a.Id, vm.Open.First().Id);
        await vm.CreateListAsync("其他");
        await vm.MoveAsync(a, vm.CurrentList);
        Assert.Equal(a.Id, Assert.Single(vm.Open).Id);
        await vm.UndoAsync();
        Assert.Empty(vm.Open);
        vm.Query = new();
        await vm.ArchiveAsync([a]);
        Assert.Single(vm.Open);
        var other = new MainViewModel(paths, clock);
        await other.RefreshAsync();
        await other.UpdateAsync(a, a with { Text = "更新" });
        await vm.UndoAsync();
        Assert.Contains(vm.Open, t => t.Text == "更新");
        await vm.DeleteAsync(vm.Open.ToList());
        Assert.Empty(vm.Open);
        await vm.UndoAsync();
        Assert.Equal(2, vm.Open.Count());
    }

    [Fact]
    public async Task CompletionBannerAndThemeRememberPreferencesAcrossRestart()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        await vm.AddAsync("昨晚");
        await vm.ToggleDoneAsync(vm.Open.Single());
        await vm.ArchiveAsync(vm.Completed);
        clock.Advance(TimeSpan.FromDays(1));
        vm.Query = new() { Completed = DoneRange.Yesterday };
        Assert.Empty(vm.Completed);
        await vm.SaveSettingsAsync(vm.Settings with { Theme = "light", IncludeArchived = true, DrawerWidth = 470,
            WideWidth = 990, WideHeight = 640, WideX = -880, WideY = 85, Pinned = true });
        Assert.Single(vm.Completed);
        vm.Query = vm.Query with { Completed = DoneRange.Today };
        Assert.Empty(vm.Completed);
        var reopened = new MainViewModel(paths, clock);
        await reopened.LoadAsync();
        Assert.Equal(vm.Settings, reopened.Settings);
        Assert.Empty(reopened.Completed);
        reopened.Query = new() { Completed = DoneRange.LastSevenDays };
        Assert.True(reopened.CompletedVisible);
        Assert.Single(reopened.Completed);
    }

    [Fact]
    public async Task UndoDragRestoresThePreviousVisibleSortEvenWhenDropMatchesDiskOrder()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync("先录入");
        await vm.AddAsync(new Todo("urgent", "紧急") { Priority = "urgent" });
        Assert.Equal("紧急", vm.Open.First().Text);
        await vm.ReorderAsync(vm.Open.First(), vm.Open.Last());
        Assert.Equal("先录入", vm.Open.First().Text);
        await vm.UndoAsync();
        Assert.Equal("紧急", vm.Open.First().Text);
    }

    [Fact]
    public async Task SmartViewsFilterAllNeedsBoundAndArchivedAndKeepQuickAddDraft()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.CreateListAsync("研发");
        var dev = vm.CurrentList;
        await vm.AddAsync(new Todo("need", "需确认")
        {
            List = dev, Bot = new("Desk"), BotItem = new("Desk", 408) { Status = "needs_you" }
        });
        await vm.AddAsync(new Todo("bot", "发版回归")
        {
            List = dev, BotChat = new("Rel", 1) { ChatId = "c1", Title = "发布" }
        });
        await vm.AddAsync(new Todo("plain", "本地待办") { List = "default" });
        await vm.AddAsync(new Todo("arch", "已归档旧项") { Done = true, DoneAt = 1, ArchivedAt = 2 });

        vm.SelectSmartView(SmartView.All);
        Assert.Equal("全部待办", vm.CurrentViewTitle);
        Assert.Equal(3, vm.AllOpenCount);
        Assert.Equal(1, vm.NeedsCount);
        Assert.Equal(2, vm.BoundBotCount);
        Assert.Equal(1, vm.ArchivedCount);
        Assert.Equal(2, vm.ListOpenCount(dev));
        Assert.Equal(1, vm.ListOpenCount("default"));

        vm.QuickAddDraft = "不丢失的草稿";
        vm.SelectSmartView(SmartView.NeedsYou);
        Assert.Equal("需我决策", vm.CurrentViewTitle);
        Assert.Equal("need", Assert.Single(vm.Open).Id);
        Assert.Equal("不丢失的草稿", vm.QuickAddDraft);

        vm.SelectSmartView(SmartView.BoundBot);
        Assert.Equal("已绑 Bot", vm.CurrentViewTitle);
        Assert.Equal(["need", "bot"], vm.Open.Select(t => t.Id));

        vm.SelectSmartView(SmartView.Archived);
        Assert.Equal("已归档", vm.CurrentViewTitle);
        Assert.True(vm.ArchivedOnly);
        Assert.Equal("arch", Assert.Single(vm.Completed).Id);

        vm.SelectList(dev);
        Assert.Equal("研发", vm.CurrentViewTitle);
        Assert.False(vm.ArchivedOnly);
        Assert.Equal(SmartView.All, vm.ActiveSmartView);
        Assert.Equal(["need", "bot"], vm.Open.Select(t => t.Id));
        Assert.Equal("不丢失的草稿", vm.QuickAddDraft);

        await vm.SubmitQuickAddAsync();
        Assert.Equal("", vm.QuickAddDraft);
        Assert.Contains(vm.Open, t => t.Text == "不丢失的草稿" && t.List == dev);
    }

    [Fact]
    public async Task TodayDoneViewAndCompletedTimeScopeFilterCompletedByLocalDay()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("open", "未完成项", 1));
        await vm.AddAsync(new Todo("today", "今天完成项", 2).WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()));
        await vm.AddAsync(new Todo("week", "三天前完成项", 3).WithDone(true, clock.GetUtcNow().AddDays(-3).ToUnixTimeMilliseconds()));
        await vm.AddAsync(new Todo("old", "二十天前完成项", 4).WithDone(true, clock.GetUtcNow().AddDays(-20).ToUnixTimeMilliseconds()));
        await vm.AddAsync(new Todo("arch", "今天归档项", 5).WithDone(true, clock.GetUtcNow().ToUnixTimeMilliseconds()) with { ArchivedAt = clock.GetUtcNow().ToUnixTimeMilliseconds() });

        Assert.Equal(1, vm.TodayDoneCount);

        vm.SelectSmartView(SmartView.TodayDone);
        Assert.Equal("今天完成", vm.CurrentViewTitle);
        Assert.True(vm.CompletedVisible);
        Assert.Empty(vm.Open);
        Assert.Equal(["today"], vm.VisibleCompleted.Select(t => t.Id).ToArray());

        vm.SelectSmartView(SmartView.All);
        Assert.Equal(CompletedTimeScope.All, vm.CompletedScope);
        Assert.Equal(["today", "week", "old"], vm.VisibleCompleted.Select(t => t.Id).ToArray());

        vm.CompletedScope = CompletedTimeScope.Today;
        Assert.Equal(["today"], vm.VisibleCompleted.Select(t => t.Id).ToArray());

        vm.CompletedScope = CompletedTimeScope.LastSevenDays;
        Assert.Equal(["today", "week"], vm.VisibleCompleted.Select(t => t.Id).ToArray());
    }

    [Fact]
    public async Task BotFocusFiltersTogglesAndQuickAddBindsSelectedBot()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("s1", "原型拍板", 1) { Bot = new("Shirley") });
        await vm.AddAsync(new Todo("x1", "测试集方案", 2) { Bot = new("小星") });
        await vm.AddAsync(new Todo("x2", "激光标定", 3) { Bot = new("小星") });
        await vm.AddAsync(new Todo("x3", "已完成项", 4) { Bot = new("小星"), Done = true, DoneAt = clock.GetUtcNow().ToUnixTimeMilliseconds() });
        await vm.AddAsync(new Todo("plain", "本地待办", 5));

        Assert.Equal(
            [new BotFocusSummary("Shirley", 1), new BotFocusSummary("小星", 2)],
            vm.ActiveBots);

        vm.ToggleBotFocus("小星");
        Assert.Equal("小星", vm.Query.Bot);
        Assert.Equal("小星 的待办", vm.CurrentViewTitle);
        Assert.Equal(["x1", "x2"], vm.Open.Select(t => t.Id).ToArray());
        Assert.Equal("小星", vm.QuickAddBot);

        // Quick-add inherits the focused Bot
        vm.QuickAddDraft = "补齐回归基准";
        Assert.True(await vm.SubmitQuickAddAsync());
        var addedUnderFocus = vm.Open.Single(t => t.Text == "补齐回归基准");
        Assert.Equal("小星", addedUnderFocus.Bot?.Name);

        // Clicking the same Bot again clears focus
        vm.ToggleBotFocus("小星");
        Assert.Null(vm.Query.Bot);
        Assert.Equal("全部待办", vm.CurrentViewTitle);
        Assert.Null(vm.QuickAddBot);

        // Explicit QuickAddBot binds even without sidebar focus
        vm.QuickAddBot = "Shirley";
        vm.QuickAddDraft = "确认配色细节";
        Assert.True(await vm.SubmitQuickAddAsync());
        var explicitBotTodo = vm.Open.Single(t => t.Text == "确认配色细节");
        Assert.Equal("Shirley", explicitBotTodo.Bot?.Name);

        // Switching from TodayDone into Bot focus returns to All view filtered by that Bot
        vm.SelectSmartView(SmartView.TodayDone);
        vm.ToggleBotFocus("Shirley");
        Assert.Equal(SmartView.All, vm.ActiveSmartView);
        Assert.Equal("Shirley", vm.Query.Bot);
        vm.ClearBotFocus();
        Assert.Null(vm.Query.Bot);
        Assert.Equal("全部待办", vm.CurrentViewTitle);
    }

    [Fact]
    public async Task BotFocusAndSidebarCountUnifyBotBotItemAndBotChatLinks()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("b1", "直接绑 Bot", 1) { Bot = new("Sam") });
        await vm.AddAsync(new Todo("b2", "仅绑事项", 2) { BotItem = new("Sam", 42) { Status = "in_progress" } });
        await vm.AddAsync(new Todo("b3", "仅绑对话", 3) { BotChat = new("Sam", 10) { ChatId = "c1", Title = "讨论" } });
        await vm.AddAsync(new Todo("b4", "已完成仅绑对话", 4)
        {
            BotChat = new("Sam", 11) { ChatId = "c2", Title = "历史" },
            Done = true,
            DoneAt = clock.GetUtcNow().ToUnixTimeMilliseconds()
        });
        await vm.AddAsync(new Todo("plain", "普通待办", 5));

        var sam = Assert.Single(vm.ActiveBots);
        Assert.Equal(new BotFocusSummary("Sam", 3), sam);
        Assert.Equal(3, vm.BoundBotCount);

        vm.ToggleBotFocus("Sam");
        Assert.Equal(["b1", "b2", "b3"], vm.Open.Select(t => t.Id).ToArray());
        Assert.Equal(["b4"], vm.Completed.Select(t => t.Id).ToArray());
    }

    [Fact]
    public async Task QuickAddExplicitNoBotDoesNotFallBackToFocusedBot()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("x1", "已有任务", 1) { Bot = new("小星") });

        vm.ToggleBotFocus("小星");
        Assert.Equal("小星", vm.Query.Bot);
        Assert.Equal("小星", vm.QuickAddBot);

        // Explicitly choose "不绑 Bot" while keeping Bot focus active
        vm.QuickAddBot = null;
        vm.Query = vm.Query with { Search = "过滤词" };
        Assert.Null(vm.QuickAddBot);

        vm.QuickAddDraft = "不绑任何 Bot 的待办";
        Assert.True(await vm.SubmitQuickAddAsync());

        var created = vm.Store.Todos.Single(t => t.Text == "不绑任何 Bot 的待办");
        Assert.Null(created.Bot);
    }

    [Fact]
    public async Task QuickAddBotRefPersistsFullBotRefAndStaysSyncedWithQuickAddBotName()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("seed", "已有任务", 1) { Bot = new("小星") });

        // Setting full QuickAddBotRef syncs QuickAddBot and persists Name + Id + Server
        vm.QuickAddBotRef = new BotRef("Nova", "bot-nova", "server-b");
        Assert.Equal("Nova", vm.QuickAddBot);

        vm.QuickAddDraft = "远程新 Bot 待办";
        Assert.True(await vm.SubmitQuickAddAsync());
        var created = vm.Store.Todos.Single(t => t.Text == "远程新 Bot 待办");
        Assert.Equal(new BotRef("Nova", "bot-nova", "server-b"), created.Bot);

        // External name-only QuickAddBot assignment still works and resets stale Id/Server
        vm.QuickAddBot = "Shirley";
        Assert.Equal(new BotRef("Shirley"), vm.QuickAddBotRef);
        vm.QuickAddDraft = "按名称绑定待办";
        Assert.True(await vm.SubmitQuickAddAsync());
        var byName = vm.Store.Todos.Single(t => t.Text == "按名称绑定待办");
        Assert.Equal(new BotRef("Shirley"), byName.Bot);

        // Clearing QuickAddBot also clears QuickAddBotRef
        vm.QuickAddBotRef = new BotRef("Alpha", "bot-alpha", null);
        vm.QuickAddBot = null;
        Assert.Null(vm.QuickAddBotRef);

        // Switching to same-name remote Bot updates QuickAddBotRef without losing Id/Server
        vm.QuickAddBotRef = new BotRef("Shirley", "local-id", null);
        vm.QuickAddBotRef = new BotRef("Shirley", "remote-id", "prod");
        Assert.Equal("Shirley", vm.QuickAddBot);
        Assert.Equal(new BotRef("Shirley", "remote-id", "prod"), vm.QuickAddBotRef);
    }

    [Fact]
    public async Task FocusingSameNameBotResetsStaleRemoteQuickAddBotIdentity()
    {
        var vm = new MainViewModel(paths, clock);
        await vm.AddAsync(new Todo("local-alpha", "本机 Alpha 任务", 1) { Bot = new("Alpha", "local-id", null) });

        // 1. Manually select remote Alpha · server-b under All Todos, then focus sidebar Alpha by name
        vm.QuickAddBotRef = new BotRef("Alpha", "remote-id", "server-b");
        Assert.Equal("Alpha", vm.QuickAddBot);
        Assert.Equal(new BotRef("Alpha", "remote-id", "server-b"), vm.QuickAddBotRef);

        vm.ToggleBotFocus("Alpha");
        Assert.Equal("Alpha", vm.Query.Bot);
        Assert.Equal("Alpha", vm.QuickAddBot);
        Assert.Equal(new BotRef("Alpha"), vm.QuickAddBotRef);

        vm.QuickAddDraft = "同名聚焦后快速录入";
        Assert.True(await vm.SubmitQuickAddAsync());
        var created = vm.Store.Todos.Single(t => t.Text == "同名聚焦后快速录入");
        Assert.Equal(new BotRef("Alpha"), created.Bot);
        Assert.Null(created.Bot?.Id);
        Assert.Null(created.Bot?.Server);

        // 2. Filtering by same-name Bot via Query also clears stale remote Id/Server
        vm.ClearBotFocus();
        vm.QuickAddBotRef = new BotRef("Alpha", "remote-id", "server-b");
        vm.Query = vm.Query with { Bot = "Alpha" };
        Assert.Equal(new BotRef("Alpha"), vm.QuickAddBotRef);

        // 3. Direct name-only QuickAddBot assignment with same name also resets stale remote Id/Server
        vm.QuickAddBotRef = new BotRef("Alpha", "remote-id", "server-b");
        vm.QuickAddBot = "Alpha";
        Assert.Equal(new BotRef("Alpha"), vm.QuickAddBotRef);
    }
}
