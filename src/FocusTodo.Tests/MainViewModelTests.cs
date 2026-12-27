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
}
