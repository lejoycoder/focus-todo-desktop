namespace FocusTodo.Tests;

public class QueryTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);

    [Theory]
    [InlineData(TodoSort.Manual, "padbc")]
    [InlineData(TodoSort.Priority, "pbdac")]
    [InlineData(TodoSort.Due, "pcdba")]
    [InlineData(TodoSort.Newest, "padcb")]
    [InlineData(TodoSort.Oldest, "pbcda")]
    public void OpenNeedsYouAcrossListsComesFirst(TodoSort sort, string ids)
    {
        var link = new BotItemLink("bot", 1) { Status = "needs_you" };
        Todo[] source = [
            new("a", "", 4) { Priority = "low" },
            new("d", "", 3) { Priority = "urgent", Due = "2026-12-27" },
            new("b", "", 1) { Priority = "urgent" },
            new("c", "", 2) { Due = "2026-12-26", Done = true, BotItem = link },
            new("p", "", 5) { List = "other", BotItem = link },
            new("x", "", 6) { ArchivedAt = 0, BotItem = link }
        ];
        Assert.Equal(ids, string.Concat(new TodoQuery { Sort = sort }.Apply(source, Today).Select(t => t.Id)));
    }

    [Fact]
    public void FiltersIntersectAndBotNameSpansServers()
    {
        var task = new Todo("a", "Hello")
        {
            Ref = "WEB-7",
            Bot = new("Sam"),
            Priority = "high",
            Tags = ["Bug"],
            Due = "2026-12-27",
            BotItem = new("Sam", 42) { Summary = "Fix" }
        };
        Todo[] all = [task, task with { Id = "b", Bot = new("Sam", Server: "office") },
            task with { Id = "c", List = "other" }, task with { Id = "d", Priority = null },
            task with { Id = "e", Tags = [] }, task with { Id = "f", Due = null },
            task with { Id = "g", BotItem = null }, task with { Id = "h", Bot = null, BotItem = null }];
        var q = new TodoQuery
        {
            List = "default",
            Bot = "sam",
            Priority = "high",
            Tags = ["bug"],
            Due = DueFilter.Today,
            Search = "item:42"
        };
        Assert.Equal(["a", "b"], q.Apply(all, Today).Select(t => t.Id));
        Assert.Equal("h", (q with { Bot = null, Unbound = true, Search = "#web-7" }).Apply(all, Today).Single().Id);
        Assert.Equal("b", (q with { Search = "OFFICE" }).Apply(all, Today).Single().Id);
        Assert.Empty((q with { Due = DueFilter.Overdue }).Apply(all, Today));
        Assert.Equal("f", (q with { Due = DueFilter.None }).Apply(all, Today).Single().Id);
        Assert.Equal(2, (q with { Due = DueFilter.Week, Search = "fix" }).Apply(all, Today).Count);
    }

    [Fact]
    public void BotFilterAndUnboundCoverDirectBotItemAndChatLinks()
    {
        Todo[] items = [
            new("direct", "直接绑 Bot", 1) { Bot = new("Sam") },
            new("item", "仅绑事项", 2) { BotItem = new("Sam", 42) { Status = "in_progress" } },
            new("chat", "仅绑对话", 3) { BotChat = new("Sam", 10) { ChatId = "c1" } },
            new("plain", "无绑定", 4)
        ];

        Assert.Equal(["direct", "item", "chat"],
            new TodoQuery { Bot = "sam" }.Apply(items, Today).Select(t => t.Id).ToArray());
        Assert.Equal(["plain"],
            new TodoQuery { Unbound = true }.Apply(items, Today).Select(t => t.Id).ToArray());
    }

    [Theory]
    [InlineData(DoneRange.Today, false, "cd")]
    [InlineData(DoneRange.Yesterday, true, "b")]
    [InlineData(DoneRange.LastSevenDays, true, "abcd")]
    [InlineData(DoneRange.Custom, false, "a")]
    [InlineData(DoneRange.Custom, true, "ab")]
    public void CompletedWithinInclusiveLocalDays(DoneRange range, bool includeArchived, string expected)
    {
        long Midnight(int offset) => new DateTimeOffset(Today.AddDays(offset)
            .ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)).ToUnixTimeMilliseconds();
        Todo Done(string id, long ms) => new Todo(id, "").WithDone(true, ms);
        Todo[] items = [Done("0", Midnight(-6)-1), Done("a", Midnight(-6)),
            Done("b", Midnight(0)-1) with { ArchivedAt = 1 }, Done("c", Midnight(0)),
            Done("d", Midnight(1)-1), Done("e", Midnight(1)), new("legacy", "") { Done = true },
            new("open", "") { DoneAt = Midnight(0) }];
        var query = new TodoQuery
        {
            Completed = range,
            IncludeArchived = includeArchived,
            From = Today.AddDays(-1),
            To = Today.AddDays(-6)
        };
        Assert.Equal(expected, string.Concat(query.Apply(items, Today).Select(t => t.Id)));
    }

    [Fact]
    public void CompletionFilterSkipsOutOfRangeTimestampsWithoutLosingValidResults()
    {
        var noon = new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Local))
            .ToUnixTimeMilliseconds();
        Todo[] items = [
            new Todo("microseconds", "").WithDone(true, noon * 1000),
            new Todo("valid", "").WithDone(true, noon),
            new Todo("underflow", "").WithDone(true, long.MinValue)
        ];

        var query = new TodoQuery { Completed = DoneRange.Today };
        Assert.Equal("valid", Assert.Single(query.Apply(items, Today)).Id);
    }

    [Fact]
    public void ArchiveCutoffUsesElapsedTimeAndZeroDisables()
    {
        var done = new Todo("a", "").WithDone(true, 5000);
        const long cutoff = 5000 + 14 * 86_400_000L;
        Assert.True(TodoQuery.ShouldArchive(done, 14, cutoff));
        Assert.False(TodoQuery.ShouldArchive(done, 14, cutoff - 1));
        Assert.False(TodoQuery.ShouldArchive(done, 0, cutoff));
        Assert.False(TodoQuery.ShouldArchive(done with { ArchivedAt = 0 }, 14, cutoff));
        Assert.False(TodoQuery.ShouldArchive(done with { DoneAt = null }, 14, cutoff));
    }
}
