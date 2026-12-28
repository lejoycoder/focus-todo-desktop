using System.Collections.Concurrent;
using System.Diagnostics;
using FocusTodo.Orca;

namespace FocusTodo.Tests;

public class OrcaTests : IDisposable
{
    sealed class Runner(Func<ProcessStartInfo, string> run) : IProcessRunner
    {
        public Task<string> RunAsync(ProcessStartInfo info, CancellationToken token) => Task.FromResult(run(info));
    }

    sealed class AsyncRunner(Func<ProcessStartInfo, CancellationToken, Task<string>> run) : IProcessRunner
    {
        public Task<string> RunAsync(ProcessStartInfo info, CancellationToken token) => run(info, token);
    }

    [Fact]
    public async Task CliUsesLiteralArgumentsAndReportsProtocolAndTimeoutErrors()
    {
        var cli = new OrcaCliClient(new Runner(p =>
        {
            Assert.False(p.UseShellExecute);
            Assert.Equal(["a & b", "--json"], p.ArgumentList);
            return """{"ok":true,"result":42}""";
        }));
        Assert.Equal(42, (await cli.CallAsync("a & b"))!.GetValue<int>());
        foreach (var (output, expected) in new[] {
            ("""{"ok":false,"error":{"code":"OFF","message":"offline"}}""", "OFF offline"),
            ("bad", "JSON"), ("", "超时") })
        {
            var broken = new OrcaCliClient(new Runner(_ => output == "" ? throw new OperationCanceledException() : output));
            Assert.Contains(expected, (await Assert.ThrowsAsync<OrcaException>(() => broken.CallAsync("bot"))).Message);
        }
    }

    static string Ok(string json) => """{"ok":true,"result":""" + json + "}";
    readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider clock = new();

    [Fact]
    public async Task ListsLocalAndRemoteBotsOnceAndIsolatesLocalItemFailures()
    {
        int calls = 0;
        var catalog = new OrcaCatalog(new(new Runner(p =>
        {
            Interlocked.Increment(ref calls);
            return p.ArgumentList.ToArray() switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"A","id":"a","paused":true},{"name":"B","id":"b","agent":"x"},{"id":"c","name":"A","server":{"on":"lab"}}]}"""),
                ["bot", "item", "list", "--bot", "A", "--json"] => Ok("""
                    {"items":[{"number":3,"uid":"u","status":"needs_you","question":{"gist":"ask","decisions":[{},{"prompt":"Which  one?"}],"text":"one  \n\n\n two"}}]}
                    """),
                _ => throw new IOException()
            };
        })), clock);
        await Task.WhenAll(catalog.BotsAsync(), catalog.BotsAsync());
        var bots = await catalog.BotsAsync();
        Assert.True(bots[0].Paused);
        Assert.Equal("x", bots[1].Agent);
        Assert.Equal("lab", bots[2].Bot.Server);
        var item = Assert.Single(await catalog.ItemsAsync([]));
        Assert.Equal("Which one?", item.Summary);
        Assert.Equal("one\n\n two", item.Detail);
        Assert.Equal(3, calls);
    }

    readonly StorePaths paths = new(Directory.CreateTempSubdirectory("orca-tests-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);

    [Theory]
    [InlineData("u")]
    [InlineData(null)]
    public async Task OlderItemCannotReplaceNewerBoundSnapshot(string? uid)
    {
        var repo = new FocusTodoStoreRepository(paths);
        var item = new BotItemLink("A", 1) { Uid = uid, Status = "done", UpdatedAt = 20 };
        await repo.SaveAsync(new(), new() { Todos = [new("t", "task") { BotItem = item }] });
        var bridge = new OrcaBridge(repo, new(new Runner(p => Ok(p.ArgumentList[1] == "list"
            ? """{"bots":[{"name":"A","id":"a"}]}"""
            : """{"items":[{"uid":"u","number":1,"status":"in_progress","updatedAt":10}]}"""))), clock);
        Assert.False(await bridge.SyncAsync(true));
        Assert.Equal(item, (await repo.ReadAsync()).Todos.Single().BotItem);
    }

    [Fact]
    public async Task ExternalCompletionRefreshesCachedItemAndStaysReopenedAtNextPoll()
    {
        var vm = new FocusTodo.Desktop.MainViewModel(paths, clock);
        vm.Settings = vm.Settings with { AutoTickOnItemDone = true };
        var page = """{"items":[{"uid":"u","number":1,"status":"in_progress","updatedAt":10}]}""";
        vm.Connect(new(new Runner(p => Ok(p.ArgumentList[1] == "list"
            ? """{"bots":[{"name":"A","id":"a"}]}""" : page))), () => Task.CompletedTask);
        await vm.AddAsync(new Todo("t", "task") { BotItem = new("A", 1) });
        await vm.SyncAsync();
        var original = Assert.Single(vm.Open);
        Assert.Equal("in_progress", original.BotItem!.Status);
        Assert.Equal(10, original.BotItem!.UpdatedAt);

        clock.Advance(TimeSpan.FromSeconds(5));
        var notified = new TaskCompletionSource<Func<Task>>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var watch = vm.Watch(action => notified.TrySetResult(action), e => throw e);
        var external = new FocusTodoStoreRepository(paths);
        page = """{"items":[{"uid":"u","number":1,"status":"done","updatedAt":20,"title":"fresh"}]}""";
        var done = original.WithDone(true, 20) with
        {
            BotItem = original.BotItem with { Status = "done", UpdatedAt = 20, AutoTicked = true }
        };
        await external.UpdateAsync(s => s with { Todos = [done] });
        var refresh = await notified.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await refresh();
        var synced = Assert.Single((await external.ReadAsync()).Todos);
        Assert.True(synced.Done && synced.BotItem!.AutoTicked);
        Assert.Equal("done", synced.BotItem!.Status);
        Assert.Equal(20, synced.BotItem.UpdatedAt);
        Assert.Equal("fresh", synced.BotItem.Title);

        await vm.ToggleDoneAsync(synced);
        clock.Advance(TimeSpan.FromSeconds(20));
        await vm.SyncAsync();
        var reopened = Assert.Single((await external.ReadAsync()).Todos);
        Assert.False(reopened.Done);
        Assert.False(reopened.BotItem!.AutoTicked);
        Assert.DoesNotContain("autoTicked", await File.ReadAllTextAsync(paths.StoreFile));
    }

    [Fact]
    public async Task SyncBindsByPrioritySuppressesUnboundAndOnlyTicksOnTransition()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var todo = new Todo("t", "task") { BotChat = new("A", 1) { ChatId = "c" } };
        await repo.SaveAsync(new(), new() { Todos = [todo, todo with { Id = "second" }] });
        var status = "needs_you";
        var bridge = new OrcaBridge(repo, new(new Runner(p => p.ArgumentList[1] == "list"
            ? Ok("""{"bots":[{"name":"A","id":"a"}]}""")
            : Ok("""{"items":[{"uid":"d","number":1,"status":"done","chat":{"id":"c"}},{"uid":"u","number":2,"chat":{"id":"c"},"status":"STATUS"}]}""".Replace("STATUS", status)))), clock);
        Assert.True(await bridge.SyncAsync(true));
        var first = (await repo.ReadAsync()).Todos[0];
        Assert.Equal("u", first.BotItem!.Uid);
        var stamp = File.GetLastWriteTimeUtc(paths.StoreFile);
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(await bridge.SyncAsync(true));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(paths.StoreFile));
        await bridge.BindItemAsync(first.Id, null, true);
        status = "done";
        clock.Advance(TimeSpan.FromSeconds(20));
        await bridge.SyncAsync(true);
        var store = await repo.ReadAsync();
        Assert.Null(store.Todos[0].BotItem);
        Assert.True(store.Todos[0].BotChat!.AutoBindSuppressed);
        var done = store.Todos[1];
        Assert.True(done.Done && done.BotItem!.AutoTicked);
        await repo.SaveAsync(store, store with { Todos = [store.Todos[0], done.WithDone(false, 0)] });
        Assert.False(await bridge.SyncAsync(true));
        Assert.False((await repo.ReadAsync()).Todos[1].Done);
        await bridge.BindItemAsync(first.Id, done.BotItem, true);
        Assert.True((await repo.ReadAsync()).Todos[0].Done);
    }

    [Fact]
    public async Task SendDiscoversAndRenamesNewChatThenResumesWithoutRenaming()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var todo = new Todo("id", "## Review\n  line\n    code");
        await repo.SaveAsync(new(), new() { Todos = [todo] });
        List<string> calls = [];
        string? file = null, body = null;
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList;
            calls.Add(string.Join(" ", args));
            if (args[1] == "chats") return Ok(calls.Count == 1 ? """{"chats":[]}""" :
                """{"chats":[{"id":"chat:x","title":"Review"},{"id":"y","closed":true}]}""");
            if (args.Contains("--body-file"))
            {
                file = args[args.IndexOf("--body-file") + 1];
                body = File.ReadAllText(file);
            }
            return Ok("""{"message":{"id":"msg"}}""");
        })), clock);
        await bridge.SendAsync(todo, new("A"), " ok ", false, false);
        Assert.Equal("  line\n    code\n\n补充说明：ok", body);
        Assert.False(File.Exists(file));
        Assert.Contains("--chat new --type handoff --subject Review --body-file", calls[1]);
        Assert.Equal("chat rename --session x --name Review --json", calls[3]);
        var bound = (await repo.ReadAsync()).Todos.Single();
        Assert.Equal("msg", bound.BotChat!.MessageId);
        await bridge.SendAsync(bound, new("A"), "", true, false);
        Assert.Contains("--chat chat:x", calls.Last());
        Assert.Equal(5, calls.Count);
        await bridge.SendAsync(bound with { Text = "- list" }, new("B", "b", "lab"), "", false, false);
        Assert.Contains("--on lab --to bot:B --chat new --type handoff --subject 待办任务", calls.Last());
        Assert.Equal("- list", body);
    }

    [Fact]
    public async Task OpenResolvesItemAndFallsBackToBotHomeChatWithoutNewWindowOrOpeningRemote()
    {
        var repo = new FocusTodoStoreRepository(paths);
        List<string> calls = [];
        int focuses = 0;
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Add(string.Join(" ", args));
            return args switch
            {
                ["bot", "item", "show", "1", "--json"] => Ok("""{"item":{"uid":"u","number":1,"owner":{"name":"A"},"status":"waiting","chat":{"id":"chat:x"}}}"""),
                ["bot", "chats", "--bot", "B", "--json"] => Ok("""{"chats":[{"id":"chat:recent","lastActivityAt":200,"home":false},{"id":"chat:home-b","lastActivityAt":100,"home":true},{"id":"chat:closed","lastActivityAt":999,"home":true,"closed":true}]}"""),
                _ => Ok("{}")
            };
        })), clock, () => { focuses++; return Task.CompletedTask; });

        var knownChat = new Todo("known", "direct") { BotChat = new("A", 1) { ChatId = "chat:direct" } };
        Assert.Equal("已打开 Orca 对话", await bridge.OpenAsync(knownChat, true));
        Assert.Equal("bot chats open chat:direct --bot A --focus --json", calls.Last());

        var t = new Todo("t", "go") { BotItem = new("A", 1) };
        await repo.SaveAsync(new(), new() { Todos = [t] });
        Assert.Equal("已打开 Orca 对话", await bridge.OpenAsync(t, false));
        Assert.Equal("chat:x", (await repo.ReadAsync()).Todos.Single().BotItem!.ChatId);
        Assert.Equal("bot chats open chat:x --bot A --focus --json", calls.Last());

        var fallbackMessage = await bridge.OpenAsync(t with { BotItem = new("B", 1) }, false);
        Assert.Contains("B", fallbackMessage);
        Assert.DoesNotContain("新窗口", fallbackMessage);
        Assert.Equal("bot chats open chat:home-b --bot B --focus --json", calls.Last());

        Assert.Contains("lab", await bridge.OpenAsync(t with { BotChat = new("B", 1) { Server = "lab" } }, true));
        Assert.DoesNotContain(calls, c => c.Contains("--new-window"));
        Assert.Equal(6, calls.Count);
        Assert.Equal(3, focuses);
    }

    [Fact]
    public async Task OpenBotItemWhenShowFailsFallsBackToHomeChatOrHintsWhenNoActiveChatsExist()
    {
        var repo = new FocusTodoStoreRepository(paths);
        List<string> calls = [];
        int focuses = 0;
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Add(string.Join(" ", args));
            return args switch
            {
                ["bot", "item", "show", ..] => """{"ok":false,"error":{"code":"not_found","message":"item gone"}}""",
                ["bot", "chats", "--bot", "A", "--json"] => Ok("""{"chats":[{"id":"chat:home-a","lastActivityAt":10,"home":true}]}"""),
                ["bot", "chats", "--bot", "Empty", "--json"] => Ok("""{"chats":[]}"""),
                _ => Ok("{}")
            };
        })), clock, () => { focuses++; return Task.CompletedTask; });

        var recovered = await bridge.OpenAsync(new Todo("t1", "go") { BotItem = new("A", 9) }, false);
        Assert.Contains("A", recovered);
        Assert.DoesNotContain("新窗口", recovered);
        Assert.Equal("bot chats open chat:home-a --bot A --focus --json", calls.Last());
        Assert.Equal(1, focuses);

        var none = await bridge.OpenAsync(new Todo("t2", "go") { BotItem = new("Empty", 9) }, false);
        Assert.Contains("未找到", none);
        Assert.Equal(1, focuses);
        Assert.DoesNotContain(calls, c => c.Contains("--new-window"));
    }

    [Fact]
    public async Task BackgroundChecksEveryMinuteAndDeduplicatesDueAndNeedsYou()
    {
        var vm = new FocusTodo.Desktop.MainViewModel(paths, clock);
        var done = new Todo("a", "archive").WithDone(true, clock.GetUtcNow().AddDays(-14).AddMinutes(1).ToUnixTimeMilliseconds());
        await vm.AddAsync(done);
        var open = new Todo("b", "review") { Due = "1999-12-31" };
        await vm.AddAsync(open);
        List<string> notices = [];
        vm.Reminder += notices.Add;
        var queue = new Queue<Func<Task>>();
        using var timer = vm.StartMaintenance(queue.Enqueue);
        await queue.Dequeue()();
        Assert.Single(notices);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Empty(queue);
        Assert.Null(vm.Store.Todos[0].ArchivedAt);
        clock.Advance(TimeSpan.FromSeconds(1));
        await queue.Dequeue()();
        Assert.NotNull(vm.Store.Todos[0].ArchivedAt);
        Assert.Single(notices);
        await vm.UpdateAsync(open, open with { BotItem = new("X", 2) { Status = "needs_you" } });
        await vm.RefreshAsync();
        Assert.Equal(2, notices.Count);
        Assert.Contains("Needs you", notices.Last());
        vm.Settings = vm.Settings with { DueReminders = false };
        await vm.AddAsync(open with { Id = "silent" });
        clock.Advance(TimeSpan.FromMinutes(1));
        await queue.Dequeue()();
        Assert.Equal(2, notices.Count);
    }

    [Fact]
    public async Task ChatPickerFiltersClosedSortsCachesThenReplacesIncompatibleLinks()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new() { Todos = [new("id", "test") { BotItem = new("B", 1) { ChatId = "x" } }] });
        int calls = 0;
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            calls++;
            return Ok(p.ArgumentList[1] == "list" ? """{"bots":[{"id":"a","name":"A"}]}""" :
                """{"chats":[{"id":"old","lastActivityAt":1},{"id":"x","lastActivityAt":4},{"id":"gone","closed":true}]}""");
        })), clock);
        var chats = await bridge.Catalog.ChatsAsync();
        Assert.Equal(["x", "old"], chats.Select(c => c.Id));
        await bridge.Catalog.ChatsAsync();
        Assert.Equal(2, calls);
        await bridge.BindChatAsync("id", chats[0]);
        var bound = (await repo.ReadAsync()).Todos.Single();
        Assert.Equal("A", bound.Bot!.Name);
        Assert.Equal("x", bound.BotChat!.ChatId);
        Assert.Null(bound.BotItem);
        await bridge.BindChatAsync("id", null);
        Assert.Null((await repo.ReadAsync()).Todos.Single().BotChat);
        var entry = PickerEntry.ForItem(new("A", 2) { Status = "needs_you", Summary = "Confirm" });
        Assert.Equal("A #2 · needs_you", entry.Label);
        Assert.True(entry.Matches("#2 confirm", false));
        Assert.False(PickerEntry.ForItem(new("B", 3) { Status = "done" }).Matches("", false));
    }

    [Fact]
    public async Task MissingItemLookupSharesTwentySecondCacheAndSkipsArchived()
    {
        int calls = 0;
        var catalog = new OrcaCatalog(new(new Runner(p =>
        {
            calls++;
            return Ok(p.ArgumentList[1] == "list" ? """{"bots":[]}""" :
                """{"item":{"uid":"u","number":1,"status":"waiting","wait":{"questions":[{"text":"Need input"}]}}}""");
        })), clock);
        var todo = new Todo("t", "test") { BotItem = new("A", 1) { Uid = "u" } };
        Todo[] todos = [todo, todo with { Id = "other", ArchivedAt = 1, BotItem = new("B", 2) }];
        var item = Assert.Single(await catalog.ItemsAsync(todos));
        Assert.Equal("Need input", item.Summary);
        Assert.Null(item.Detail);
        clock.Advance(TimeSpan.FromSeconds(19));
        await catalog.ItemsAsync(todos);
        Assert.Equal(2, calls);
        clock.Advance(TimeSpan.FromSeconds(1));
        await catalog.ItemsAsync(todos);
        Assert.Equal(3, calls); // Item lookup expired at 20s while bot list remains cached for 60s.
        clock.Advance(TimeSpan.FromSeconds(40));
        await catalog.ItemsAsync(todos);
        Assert.Equal(5, calls); // Both bot list (60s) and item lookup (20s) expired.
    }

    [Fact]
    public async Task SendGuardsAgainstDoubleClicksAndConcurrentRebind()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var todo = new Todo("id", "task") { BotChat = new("A", 1) { ChatId = "old" } };
        await repo.SaveAsync(new(), new() { Todos = [todo] });
        var runner = new PendingSend();
        var bridge = new OrcaBridge(repo, new(runner), clock);
        var first = bridge.SendAsync(todo, new("A"), "", true, false);
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<OrcaException>(() => bridge.SendAsync(todo, new("A"), "", true, false));
        await bridge.BindChatAsync(todo.Id, new(new("A"), "other", null, null, null, false));
        runner.Result.SetResult(Ok("""{"messageId":"m"}"""));
        Assert.Contains("未覆盖", await first);
        var chat = (await repo.ReadAsync()).Todos.Single().BotChat!;
        Assert.Equal("other", chat.ChatId);
        Assert.Null(chat.MessageId);
    }

    sealed class PendingSend : IProcessRunner
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<string> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string> RunAsync(ProcessStartInfo info, CancellationToken token)
        {
            Started.TrySetResult();
            return Result.Task;
        }
    }

    [Fact]
    public void SubjectLiftingHandlesMarkdownBoundaries()
    {
        foreach (var line in new[] { "> quote", "1. list", "~~~", "-flag", "* list", new string('a', 61) })
        {
            var fallback = SendPayload.Build(line, "", true);
            Assert.Equal("续发待办", fallback.Subject);
            Assert.Equal(line, fallback.Body);
        }
        var payload = SendPayload.Build("\r\n###### " + new string('a', 60) + "\r\n\r\n  1\r\n  2\r\n", "", false);
        Assert.Equal(new string('a', 60), payload.Subject);
        Assert.Equal("  1\r\n  2", payload.Body);
    }

    [Fact]
    public async Task EmojiAtSummaryAndDetailLimitsDoesNotRewriteIdenticalSnapshots()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new() { Todos = [new("t", "task") { BotItem = new("A", 1) }] });
        var gist = new string('a', 178);
        var text = new string('b', 798);
        var page = """
            {"items":[{"uid":"u","number":1,"status":"needs_you","question":{"gist":"GIST😀x","text":"TEXT😀x"}}]}
            """.Replace("GIST", gist).Replace("TEXT", text);
        var bridge = new OrcaBridge(repo, new(new Runner(p => Ok(p.ArgumentList[1] == "list"
            ? """{"bots":[{"name":"A","id":"a"}]}""" : page))), clock);
        Assert.True(await bridge.SyncAsync(false));
        var saved = (await repo.ReadAsync()).Todos.Single().BotItem!;
        Assert.Equal(gist + "…", saved.Summary);
        Assert.Equal(text + "…", saved.Detail);
        for (int i = 0; i < 2; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(20));
            Assert.False(await bridge.SyncAsync(false));
        }
    }

    [Fact]
    public async Task SnapshotsLimitDetailsAndRespectNeedsYouFallbacks()
    {
        var raw = """
            {"items":[
                {"uid":"a","number":1,"status":"needs_you","question":{"gist":"gist","question":"question"},"wait":"wait"},
                {"uid":"b","number":2,"status":"needs_you","question":{"questions":[{"prompt":"nested"}]},"wait":"wait"},
                {"uid":"c","number":3,"status":"needs_you","question":{},"wait":"wait"},
                {"uid":"d","number":4,"status":"canceled","closeNote":"LONG"},
                {"uid":"e","number":5,"status":"waiting","wait":"same"}
            ]}
            """.Replace("LONG", new string('q', 810));
        var catalog = new OrcaCatalog(new(new Runner(p => Ok(p.ArgumentList[1] == "list"
            ? """{"bots":[{"name":"A","id":"a"}]}""" : raw))), clock);
        var rows = (await catalog.ItemsAsync([])).ToDictionary(i => i.ItemNumber);
        Assert.Equal("gist", rows[1].Summary);
        Assert.Equal("nested", rows[2].Summary);
        Assert.Equal("wait", rows[3].Summary);
        Assert.Equal(180, rows[4].Summary!.Length);
        Assert.Equal(800, rows[4].Detail!.Length);
        Assert.Null(rows[5].Detail);
    }

    [Fact]
    public async Task RemoteNewChatOpensOnlyByHintAndRenameErrorDoesNotUndoSend()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var todo = new Todo("id", "## Review");
        await repo.SaveAsync(new(), new() { Todos = [todo] });
        List<string> calls = [];
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            calls.Add(string.Join(" ", p.ArgumentList));
            return p.ArgumentList[0] == "chat" ? """{"ok":false,"error":{"message":"fail"}}""" :
                Ok("""{"chat":{"id":"chat:abc"}}""");
        })), clock);
        Assert.Contains("lab", await bridge.SendAsync(todo, new("A", "a", "lab"), "", false, true));
        Assert.Equal(["orchestration send --from todo --on lab --to bot:A --chat new --type handoff --subject Review --full --json",
            "chat rename --environment lab --session abc --name Review --json"], calls);
        Assert.Equal("chat:abc", (await repo.ReadAsync()).Todos.Single().BotChat!.ChatId);
    }

    [Theory]
    [InlineData("bot list", 8)]
    [InlineData("bot item list", 8)]
    [InlineData("bot item show uid", 6)]
    [InlineData("orchestration send", 20)]
    public async Task EnforcesRealDeadlineWithVirtualTime(string args, int seconds)
    {
        var runner = new PendingSend();
        var cli = new OrcaCliClient(runner, clock);
        var call = cli.CallAsync(args.Split(' '));
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(seconds - 1));
        Assert.False(call.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        var error = await Assert.ThrowsAsync<OrcaException>(() => call.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Contains("超时", error.Message);
    }

    [Fact]
    public async Task OpenBotOnlyTodoOpensHomeOrRecentActiveChatInExistingWindowAndOnlyHintsRemoteServer()
    {
        var repo = new FocusTodoStoreRepository(paths);
        List<string> calls = [];
        int focuses = 0;
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Add(string.Join(" ", args));
            return args switch
            {
                ["bot", "chats", "--bot", "Desk", "--json"] => Ok("""{"chats":[{"id":"chat:newer","lastActivityAt":500,"home":false},{"id":"chat:home","lastActivityAt":100,"home":true},{"id":"chat:gone","lastActivityAt":900,"home":true,"closed":true}]}"""),
                ["bot", "chats", "--bot", "NoHome", "--json"] => Ok("""{"chats":[{"id":"chat:old","lastActivityAt":100,"home":false},{"id":"chat:latest","lastActivityAt":300,"home":false},{"id":"chat:closed","lastActivityAt":900,"closed":true}]}"""),
                ["bot", "chats", "--bot", "Empty", "--json"] => Ok("""{"chats":[{"id":"chat:closed","closed":true}]}"""),
                _ => Ok("{}")
            };
        })), clock, () => { focuses++; return Task.CompletedTask; });

        var local = new Todo("local", "本地 Bot") { Bot = new("Desk") };
        var localResult = await bridge.OpenAsync(local, true);
        Assert.Equal(["bot chats --bot Desk --json", "bot chats open chat:home --bot Desk --focus --json"], calls);
        Assert.Equal(1, focuses);
        Assert.Contains("Desk", localResult);
        Assert.DoesNotContain("新窗口", localResult);

        var noHome = new Todo("nohome", "无 Home 对话") { Bot = new("NoHome") };
        var noHomeResult = await bridge.OpenAsync(noHome, true);
        Assert.Equal("bot chats open chat:latest --bot NoHome --focus --json", calls.Last());
        Assert.Equal(2, focuses);
        Assert.Contains("NoHome", noHomeResult);

        var empty = new Todo("empty", "无活跃对话") { Bot = new("Empty") };
        var emptyResult = await bridge.OpenAsync(empty, true);
        Assert.Contains("未找到", emptyResult);
        Assert.Equal(2, focuses);

        var remote = new Todo("remote", "远程 Bot") { Bot = new("Desk", "d", "lab") };
        var remoteResult = await bridge.OpenAsync(remote, true);
        Assert.Equal(5, calls.Count);
        Assert.Equal(2, focuses);
        Assert.Contains("lab", remoteResult);
        Assert.DoesNotContain(calls, c => c.Contains("--new-window"));
    }

    [Fact]
    public async Task SendWithOpenAfterSendAndUnresolvedChatIdOpensExistingWindowWithoutNewWindow()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var todo = new Todo("id", "- generic list task");
        await repo.SaveAsync(new(), new() { Todos = [todo] });
        List<string> calls = [];
        int focuses = 0;
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Add(string.Join(" ", args));
            return args switch
            {
                ["bot", "chats", "--bot", "A", "--json"] => Ok("""{"chats":[{"id":"chat:home-a","title":"Home","lastActivityAt":50,"home":true}]}"""),
                ["orchestration", "send", ..] => Ok("""{"message":{"id":"msg"}}"""),
                _ => Ok("{}")
            };
        })), clock, () => { focuses++; return Task.CompletedTask; });

        var sendTask = bridge.SendAsync(todo, new("A"), "", resume: false, open: true);
        for (int i = 0; i < 40 && !sendTask.IsCompleted; i++)
        {
            await Task.Delay(15);
            clock.Advance(TimeSpan.FromMilliseconds(100));
        }
        var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Contains("已发送", result);
        Assert.DoesNotContain("新窗口", result);
        Assert.Equal("bot chats open chat:home-a --bot A --focus --json", calls.Last());
        Assert.DoesNotContain(calls, c => c.Contains("--new-window"));
        Assert.Equal(1, focuses);

        // Clicking the saved BotChat backlink whose ChatId is still null also opens in existing window.
        var saved = (await repo.ReadAsync()).Todos.Single();
        Assert.Null(saved.BotChat!.ChatId);
        var reopen = await bridge.OpenAsync(saved, true);
        Assert.DoesNotContain("新窗口", reopen);
        Assert.Equal("bot chats open chat:home-a --bot A --focus --json", calls.Last());
        Assert.DoesNotContain(calls, c => c.Contains("--new-window"));
        Assert.Equal(2, focuses);
    }

    [Fact]
    public async Task SendWithResolvedNewChatAndResumeOpensExactChatInExistingWindow()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var todo = new Todo("id", "## Fix window");
        await repo.SaveAsync(new(), new() { Todos = [todo] });
        List<string> calls = [];
        int focuses = 0;
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Add(string.Join(" ", args));
            return args switch
            {
                ["bot", "chats", "--bot", "A", "--json"] => Ok("""{"chats":[]}"""),
                ["orchestration", "send", ..] => Ok("""{"chat":{"id":"chat:created-1"},"message":{"id":"m1"}}"""),
                _ => Ok("{}")
            };
        })), clock, () => { focuses++; return Task.CompletedTask; });

        var created = await bridge.SendAsync(todo, new("A"), "", resume: false, open: true);
        Assert.Equal("已发送，已打开 Orca 对话", created);
        Assert.Equal("bot chats open chat:created-1 --bot A --focus --json", calls.Last());
        Assert.Equal(1, focuses);

        var bound = (await repo.ReadAsync()).Todos.Single();
        var resumed = await bridge.SendAsync(bound, new("A"), "follow-up", resume: true, open: true);
        Assert.Equal("已发送，已打开 Orca 对话", resumed);
        Assert.Equal("bot chats open chat:created-1 --bot A --focus --json", calls.Last());
        Assert.Equal(2, focuses);
        Assert.DoesNotContain(calls, c => c.Contains("--new-window"));
    }

    private static ProcessStartInfo EmitStreamProcess(string mode) => new("dotnet")
    {
        ArgumentList = { typeof(DesktopLifetimeTests).Assembly.Location, "--emit-orca-stream", mode },
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };

    [Fact]
    public async Task ProcessRunnerStreamsLargeJsonWithSupplementaryUtf8AcrossChunkBoundaries()
    {
        IProcessRunner runner = new ProcessRunner();
        using var doc = await runner.RunJsonAsync(EmitStreamProcess("large-utf8"), CancellationToken.None);
        var items = doc.RootElement.GetProperty("result").GetProperty("items");
        Assert.Equal(600, items.GetArrayLength());
        Assert.StartsWith("测试𠀀𠮷𪚥😀边界-", items[0].GetProperty("title").GetString());
        Assert.StartsWith("测试𠀀𠮷𪚥😀边界-", items[599].GetProperty("title").GetString());
        Assert.EndsWith("-599", items[599].GetProperty("title").GetString());
    }

    [Fact]
    public async Task ProcessRunnerReportsEmptyOutputNonJsonNonZeroExitAndOverflow()
    {
        IProcessRunner runner = new ProcessRunner();

        var emptyOk = await Assert.ThrowsAsync<OrcaException>(() => runner.RunJsonAsync(EmitStreamProcess("empty-ok"), CancellationToken.None));
        Assert.Contains("无响应", emptyOk.Message);

        var emptyErr = await Assert.ThrowsAsync<OrcaException>(() => runner.RunJsonAsync(EmitStreamProcess("empty-err"), CancellationToken.None));
        Assert.Contains("2", emptyErr.Message);
        Assert.Contains("daemon unavailable", emptyErr.Message);

        var badOk = await Assert.ThrowsAsync<OrcaException>(() => runner.RunJsonAsync(EmitStreamProcess("bad-json-ok"), CancellationToken.None));
        Assert.Contains("JSON", badOk.Message);

        var badErr = await Assert.ThrowsAsync<OrcaException>(() => runner.RunJsonAsync(EmitStreamProcess("bad-json-err"), CancellationToken.None));
        Assert.Contains("JSON", badErr.Message);
        Assert.Contains("3", badErr.Message);
        Assert.Contains("segfault", badErr.Message);

        using (var errDoc = await runner.RunJsonAsync(EmitStreamProcess("orca-error-exit1"), CancellationToken.None))
        {
            Assert.False(errDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("NOT_FOUND", errDoc.RootElement.GetProperty("error").GetProperty("code").GetString());
        }

        var unexpectedExit = await Assert.ThrowsAsync<OrcaException>(() => runner.RunJsonAsync(EmitStreamProcess("nonzero-unexpected-json"), CancellationToken.None));
        Assert.Contains("4", unexpectedExit.Message);
        Assert.Contains("aborted", unexpectedExit.Message);

        var overflow = await Assert.ThrowsAsync<OrcaException>(() => runner.RunJsonAsync(EmitStreamProcess("overflow"), CancellationToken.None));
        Assert.Contains("16 MB", overflow.Message);
    }

    [Fact]
    public async Task SyncQueriesOnlyBoundLocalBotsActiveItemsAndSkipsWhenUnbound()
    {
        ConcurrentQueue<string> calls = new();
        var catalog = new OrcaCatalog(new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"A","id":"a"},{"name":"B","id":"b"},{"name":"C","id":"c"}]}"""),
                ["bot", "item", "list", "--bot", "A", "--json"] => Ok("""{"items":[{"uid":"u1","number":1,"status":"in_progress"}]}"""),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        // No non-archived bound todos -> 0 CLI calls at all (skips bot list too).
        Todo[] unboundTodos =
        [
            new("plain", "no bot"),
            new("archived", "done long ago") { ArchivedAt = 100, BotItem = new("B", 2) { Uid = "u2" } },
            new("remote", "remote only") { BotChat = new("C", 1) { Server = "lab", ChatId = "c1" } }
        ];
        Assert.Empty(await catalog.ItemsAsync(unboundTodos, onlyBoundBots: true));
        Assert.Empty(calls);

        // With one active bound bot (A), only A is queried and without --all / --limit.
        Todo[] boundTodos =
        [
            .. unboundTodos,
            new("active", "bound to A") { BotItem = new("A", 1) { Uid = "u1", Status = "in_progress" } }
        ];
        var items = await catalog.ItemsAsync(boundTodos, onlyBoundBots: true);
        Assert.Single(items);
        Assert.Equal(["bot list --json", "bot item list --bot A --json"], calls.ToArray());
    }

    [Fact]
    public async Task ActiveSyncFetchesMissingOpenItemOnceAndSkipsShowForAlreadyClosedItems()
    {
        ConcurrentQueue<string> calls = new();
        var catalog = new OrcaCatalog(new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"A","id":"a"}]}"""),
                ["bot", "item", "list", "--bot", "A", "--json"] => Ok("""{"items":[]}"""),
                ["bot", "item", "show", "u-open", "--json"] => Ok("""{"item":{"uid":"u-open","number":1,"owner":{"name":"A"},"status":"done","updatedAt":20}}"""),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        Todo[] todos =
        [
            new("t1", "was open") { BotItem = new("A", 1) { Uid = "u-open", Status = "in_progress" } },
            new("t2", "already done") { BotItem = new("A", 2) { Uid = "u-done", Status = "done" } },
            new("t3", "already canceled") { BotItem = new("A", 3) { Uid = "u-canceled", Status = "canceled" } }
        ];
        var items = await catalog.ItemsAsync(todos, onlyBoundBots: true, includeClosed: false);
        var found = Assert.Single(items);
        Assert.Equal("u-open", found.Uid);
        Assert.Equal("done", found.Status);
        Assert.Equal(["bot list --json", "bot item list --bot A --json", "bot item show u-open --json"], calls.ToArray());
    }

    [Fact]
    public async Task PickerQueriesAllLocalBotsActiveFirstAndLoadsClosedOnDemand()
    {
        ConcurrentQueue<string> calls = new();
        var catalog = new OrcaCatalog(new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"A","id":"a"},{"name":"B","id":"b"}]}"""),
                ["bot", "item", "list", "--bot", "A", "--json"] => Ok("""{"items":[{"uid":"a1","number":1,"status":"in_progress"}]}"""),
                ["bot", "item", "list", "--bot", "B", "--json"] => Ok("""{"items":[{"uid":"b1","number":2,"status":"needs_you"}]}"""),
                ["bot", "item", "list", "--bot", "A", "--all", "--limit", "100", "--json"] => Ok("""{"items":[{"uid":"a1","number":1,"status":"in_progress"},{"uid":"a2","number":3,"status":"done"}]}"""),
                ["bot", "item", "list", "--bot", "B", "--all", "--limit", "100", "--json"] => Ok("""{"items":[{"uid":"b1","number":2,"status":"needs_you"}]}"""),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        var active = await catalog.ItemsAsync([], onlyBoundBots: false, includeClosed: false);
        Assert.Equal(2, active.Length);
        Assert.DoesNotContain(calls.ToArray(), c => c.Contains("--all"));

        var all = await catalog.ItemsAsync([], onlyBoundBots: false, includeClosed: true);
        Assert.Equal(3, all.Length);
        Assert.Contains(all, i => i.Uid == "a2" && i.Status == "done");
        var recorded = calls.ToArray();
        Assert.Contains("bot item list --bot A --all --limit 100 --json", recorded);
        Assert.Contains("bot item list --bot B --all --limit 100 --json", recorded);
    }

    sealed class ConcurrencyTrackingRunner : IProcessRunner
    {
        private int inFlight;
        private int peak;
        public int PeakConcurrency => Volatile.Read(ref peak);
        public int ItemListCalls;

        public async Task<string> RunAsync(ProcessStartInfo info, CancellationToken token)
        {
            var args = info.ArgumentList.ToArray();
            if (args is ["bot", "list", "--json"])
            {
                var bots = string.Join(",", Enumerable.Range(0, 8).Select(i => "{\"name\":\"Bot" + i + "\",\"id\":\"b" + i + "\"}"));
                return "{\"ok\":true,\"result\":{\"bots\":[" + bots + "]}}";
            }

            Interlocked.Increment(ref ItemListCalls);
            int active = Interlocked.Increment(ref inFlight);
            int observed;
            do { observed = Volatile.Read(ref peak); }
            while (active > observed && Interlocked.CompareExchange(ref peak, active, observed) != observed);
            try
            {
                await Task.Delay(35, token);
                var bot = args[4];
                return "{\"ok\":true,\"result\":{\"items\":[{\"uid\":\"u-" + bot + "\",\"number\":1,\"status\":\"in_progress\"}]}}";
            }
            finally { Interlocked.Decrement(ref inFlight); }
        }
    }

    [Fact]
    public async Task CatalogThrottlesConcurrentBotQueriesToMaxConcurrency()
    {
        var runner = new ConcurrencyTrackingRunner();
        var catalog = new OrcaCatalog(new(runner), clock);
        var items = await catalog.ItemsAsync([], onlyBoundBots: false, includeClosed: false);
        Assert.Equal(8, items.Length);
        Assert.Equal(8, runner.ItemListCalls);
        Assert.InRange(runner.PeakConcurrency, 2, OrcaCatalog.DefaultMaxConcurrency);
    }

    [Fact]
    public async Task CatalogCachesBotsForSixtySecondsAndItemsForTwentySeconds()
    {
        int botCalls = 0, itemCalls = 0;
        var catalog = new OrcaCatalog(new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            if (args is ["bot", "list", "--json"])
            {
                Interlocked.Increment(ref botCalls);
                return Ok("""{"bots":[{"name":"A","id":"a"}]}""");
            }
            Interlocked.Increment(ref itemCalls);
            return Ok("""{"items":[{"uid":"u1","number":1,"status":"in_progress"}]}""");
        })), clock);
        Todo[] todos = [new("t1", "task") { BotItem = new("A", 1) { Uid = "u1", Status = "in_progress" } }];

        await catalog.ItemsAsync(todos, onlyBoundBots: true);
        Assert.Equal((1, 1), (botCalls, itemCalls));

        clock.Advance(TimeSpan.FromSeconds(19));
        await catalog.ItemsAsync(todos, onlyBoundBots: true);
        Assert.Equal((1, 1), (botCalls, itemCalls));

        clock.Advance(TimeSpan.FromSeconds(1)); // t = 20s: items expire, bots still cached!
        await catalog.ItemsAsync(todos, onlyBoundBots: true);
        Assert.Equal((1, 2), (botCalls, itemCalls));

        clock.Advance(TimeSpan.FromSeconds(39)); // t = 59s: items expire again, bots still cached!
        await catalog.ItemsAsync(todos, onlyBoundBots: true);
        Assert.Equal((1, 3), (botCalls, itemCalls));

        clock.Advance(TimeSpan.FromSeconds(21)); // t = 80s (>= 60s): both expire!
        await catalog.ItemsAsync(todos, onlyBoundBots: true);
        Assert.Equal((2, 4), (botCalls, itemCalls));
    }

    [Fact]
    public async Task SyncSkipsStoreLockAndDiskWriteWhenSnapshotUnchanged()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new()
        {
            Todos = [new("t1", "task") { BotItem = new("A", 1) { Uid = "u1", Status = "in_progress", UpdatedAt = 10 } }]
        });
        var payload = """{"items":[{"uid":"u1","number":1,"status":"in_progress","title":"Demo","updatedAt":10}]}""";
        var bridge = new OrcaBridge(repo, new(new Runner(p => Ok(p.ArgumentList[1] == "list"
            ? """{"bots":[{"name":"A","id":"a"}]}""" : payload))), clock);

        Assert.True(await bridge.SyncAsync(false));
        var stampBefore = File.GetLastWriteTimeUtc(paths.StoreFile);

        // Hold the real shared store.lock: an unchanged sync MUST NOT block on store.lock or write disk.
        var heldLock = await StoreLock.AcquireAsync(paths);
        try
        {
            clock.Advance(TimeSpan.FromSeconds(20));
            var unchanged = await bridge.SyncAsync(false).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.False(unchanged);
            Assert.Equal(stampBefore, File.GetLastWriteTimeUtc(paths.StoreFile));

            // When remote state actually changes, sync acquires store.lock and persists once lock is released.
            payload = """{"items":[{"uid":"u1","number":1,"status":"needs_you","title":"Demo","updatedAt":20,"question":{"gist":"Please approve"}}]}""";
            clock.Advance(TimeSpan.FromSeconds(20));
            var changingSync = bridge.SyncAsync(false);
            await Task.Delay(80);
            Assert.False(changingSync.IsCompleted);

            await heldLock.DisposeAsync();
            heldLock = null;

            Assert.True(await changingSync.WaitAsync(TimeSpan.FromSeconds(3)));
            var updated = (await repo.ReadAsync()).Todos.Single().BotItem!;
            Assert.Equal("needs_you", updated.Status);
            Assert.Equal("Please approve", updated.Summary);
        }
        finally
        {
            if (heldLock != null) await heldLock.DisposeAsync();
        }
    }

    [Fact]
    public async Task ChatOnlyOpenTodoFindsAlreadyClosedItemOnFirstSyncAndOnlyQueriesItsBotHistory()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new()
        {
            Todos =
            [
                new("t-chat", "follow up alpha")
                {
                    BotChat = new("Alpha", 1) { BotId = "stable-id", ChatId = "same-chat" }
                },
                new("t-beta", "already bound beta")
                {
                    BotItem = new("Beta", 1) { Uid = "b1", BotId = "beta-id", Status = "in_progress", UpdatedAt = 10 }
                }
            ]
        });

        ConcurrentQueue<string> calls = new();
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"Alpha","id":"stable-id"},{"name":"Beta","id":"beta-id"}]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--json"] => Ok("""{"items":[]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--all", "--limit", "100", "--json"] => Ok("""
                    {"items":[{"uid":"u","number":1,"owner":{"name":"Alpha","botId":"stable-id"},"chat":{"id":"same-chat"},"status":"done","title":"Finished work","updatedAt":50}]}
                    """),
                ["bot", "item", "list", "--bot", "Beta", "--json"] => Ok("""
                    {"items":[{"uid":"b1","number":1,"owner":{"name":"Beta","botId":"beta-id"},"status":"in_progress","title":"Beta task","updatedAt":10}]}
                    """),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        Assert.True(await bridge.SyncAsync(autoTick: true));
        var saved = (await repo.ReadAsync()).Todos.Single(t => t.Id == "t-chat");
        Assert.NotNull(saved.BotItem);
        Assert.Equal("u", saved.BotItem!.Uid);
        Assert.Equal("done", saved.BotItem.Status);
        Assert.True(saved.Done);
        Assert.True(saved.BotItem.AutoTicked);

        var firstCalls = calls.ToArray();
        Assert.Contains("bot item list --bot Alpha --all --limit 100 --json", firstCalls);
        Assert.DoesNotContain(firstCalls, c => c.Contains("--bot Beta --all"));

        // Next poll after cache expires: t-chat now has a closed BotItem -> 0 --all calls and 0 show calls.
        calls.Clear();
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(await bridge.SyncAsync(autoTick: true));
        var secondCalls = calls.ToArray();
        Assert.DoesNotContain(secondCalls, c => c.Contains("--all"));
        Assert.DoesNotContain(secondCalls, c => c.Contains("show"));
    }

    [Fact]
    public async Task ChatOnlyHistoricalMissIsThrottledAcrossPollsAndClearedOnManualRefresh()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new()
        {
            Todos =
            [
                new("t-miss", "chat without items yet")
                {
                    BotChat = new("Alpha", 1) { BotId = "a-id", ChatId = "chat-empty" }
                },
                new("t-active-match", "chat with active item")
                {
                    BotChat = new("Beta", 1) { BotId = "b-id", ChatId = "chat-active" }
                },
                new("t-already-done", "done chat only")
                {
                    Done = true,
                    BotChat = new("Gamma", 1) { BotId = "g-id", ChatId = "chat-done-todo" }
                },
                new("t-suppressed", "suppressed chat only")
                {
                    BotChat = new("Delta", 1) { BotId = "d-id", ChatId = "chat-suppressed", AutoBindSuppressed = true }
                }
            ]
        });

        bool alphaNowHasClosedItem = false;
        ConcurrentQueue<string> calls = new();
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"Alpha","id":"a-id"},{"name":"Beta","id":"b-id"},{"name":"Gamma","id":"g-id"},{"name":"Delta","id":"d-id"}]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--json"] => Ok("""{"items":[]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--all", "--limit", "100", "--json"] => Ok(alphaNowHasClosedItem
                    ? """{"items":[{"uid":"u-late","number":7,"owner":{"name":"Alpha","botId":"a-id"},"chat":{"id":"chat-empty"},"status":"done","title":"Late closed","updatedAt":90}]}"""
                    : """{"items":[]}"""),
                ["bot", "item", "list", "--bot", "Beta", "--json"] => Ok("""{"items":[{"uid":"b-active","number":1,"owner":{"name":"Beta","botId":"b-id"},"chat":{"id":"chat-active"},"status":"in_progress","updatedAt":10}]}"""),
                ["bot", "item", "list", "--bot", "Gamma", "--json"] => Ok("""{"items":[]}"""),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        // First sync: Beta matches active (0 --all), Gamma is Done (0 --all), Delta is suppressed (0 calls),
        // Alpha is unmatched open chat-only -> 1 --all query, confirmed miss.
        Assert.True(await bridge.SyncAsync(autoTick: true)); // Beta auto-binds
        var round1 = calls.ToArray();
        Assert.Equal(1, round1.Count(c => c == "bot item list --bot Alpha --all --limit 100 --json"));
        Assert.DoesNotContain(round1, c => c.Contains("--bot Beta --all"));
        Assert.DoesNotContain(round1, c => c.Contains("--bot Gamma --all"));
        Assert.DoesNotContain(round1, c => c.Contains("--bot Delta"));

        // Subsequent 20s polls: Alpha miss is throttled -> 0 --all queries!
        calls.Clear();
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(await bridge.SyncAsync(autoTick: true));
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(await bridge.SyncAsync(autoTick: true));
        Assert.DoesNotContain(calls.ToArray(), c => c.Contains("--all"));

        // Manual refresh (ExpireAll) clears the miss throttle -> re-checks Alpha history and binds/auto-ticks!
        alphaNowHasClosedItem = true;
        calls.Clear();
        bridge.Catalog.ExpireAll();
        Assert.True(await bridge.SyncAsync(autoTick: true));
        Assert.Equal(1, calls.ToArray().Count(c => c == "bot item list --bot Alpha --all --limit 100 --json"));
        var boundAlpha = (await repo.ReadAsync()).Todos.Single(t => t.Id == "t-miss");
        Assert.Equal("u-late", boundAlpha.BotItem?.Uid);
        Assert.True(boundAlpha.Done);
    }

    [Fact]
    public async Task RenamedBotStillAutoBindsExistingChatByStableBotId()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new()
        {
            Todos =
            [
                new("t-renamed", "follow up renamed bot")
                {
                    BotChat = new("Alpha", 1) { BotId = "stable-id", ChatId = "same-chat" }
                }
            ]
        });

        ConcurrentQueue<string> calls = new();
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"Renamed","id":"stable-id"},{"name":"Other","id":"other-id"}]}"""),
                ["bot", "item", "list", "--bot", "Renamed", "--json"] => Ok("""
                    {"items":[{"uid":"u-renamed","number":5,"owner":{"name":"Renamed","botId":"stable-id"},"chat":{"id":"same-chat"},"status":"in_progress","title":"Active after rename","updatedAt":30}]}
                    """),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        Assert.True(await bridge.SyncAsync(autoTick: false));
        var saved = (await repo.ReadAsync()).Todos.Single();
        Assert.NotNull(saved.BotItem);
        Assert.Equal("u-renamed", saved.BotItem!.Uid);
        Assert.Equal("Renamed", saved.BotItem.BotName);
        Assert.Equal("in_progress", saved.BotItem.Status);

        var recorded = calls.ToArray();
        Assert.Contains("bot item list --bot Renamed --json", recorded);
        Assert.DoesNotContain(recorded, c => c.Contains("--bot Alpha"));
        Assert.DoesNotContain(recorded, c => c.Contains("--bot Other"));
    }

    [Fact]
    public async Task BoundBotSelectionPrefersStableBotIdOverRecycledNameAndFallsBackToNameWhenBotIdMissing()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new()
        {
            Todos =
            [
                new("t-item-renamed", "bound item renamed")
                {
                    BotItem = new("OldName", 1) { Uid = "u1", BotId = "id-1", Status = "in_progress", UpdatedAt = 10 }
                },
                new("t-legacy", "legacy chat without botId")
                {
                    BotChat = new("LegacyBot", 1) { BotId = null, ChatId = "c-legacy" }
                }
            ]
        });

        ConcurrentQueue<string> calls = new();
        var bridge = new OrcaBridge(repo, new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""
                    {"bots":[{"name":"NewName","id":"id-1"},{"name":"OldName","id":"id-collision"},{"name":"LegacyBot","id":"id-legacy"}]}
                    """),
                ["bot", "item", "list", "--bot", "NewName", "--json"] => Ok("""
                    {"items":[{"uid":"u1","number":1,"owner":{"name":"NewName","botId":"id-1"},"status":"needs_you","title":"Updated","updatedAt":25,"question":{"gist":"Review"}}]}
                    """),
                ["bot", "item", "list", "--bot", "LegacyBot", "--json"] => Ok("""
                    {"items":[{"uid":"u-leg","number":2,"owner":{"name":"LegacyBot","botId":"id-legacy"},"chat":{"id":"c-legacy"},"status":"in_progress","title":"Legacy active","updatedAt":15}]}
                    """),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        Assert.True(await bridge.SyncAsync(autoTick: false));
        var todos = (await repo.ReadAsync()).Todos;
        var renamed = todos.Single(t => t.Id == "t-item-renamed");
        Assert.Equal("NewName", renamed.BotItem!.BotName);
        Assert.Equal("needs_you", renamed.BotItem.Status);

        var legacy = todos.Single(t => t.Id == "t-legacy");
        Assert.Equal("u-leg", legacy.BotItem?.Uid);

        var recorded = calls.ToArray();
        Assert.Contains("bot item list --bot NewName --json", recorded);
        Assert.Contains("bot item list --bot LegacyBot --json", recorded);
        Assert.DoesNotContain(recorded, c => c.Contains("--bot OldName"));
    }

    [Fact]
    public async Task RefreshWhileHistoryRequestIsRunningMustNotReinstallOldThrottle()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.SaveAsync(new(), new()
        {
            Todos =
            [
                new("t-race", "chat waiting for done item")
                {
                    BotChat = new("Alpha", 1) { BotId = "a-id", ChatId = "same-chat" }
                }
            ]
        });

        var firstHistoryEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstHistoryGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int historyCalls = 0;
        ConcurrentQueue<string> calls = new();

        var bridge = new OrcaBridge(repo, new(new AsyncRunner(async (p, _) =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"Alpha","id":"a-id"}]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--json"] => Ok("""{"items":[]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--all", "--limit", "100", "--json"] =>
                    Interlocked.Increment(ref historyCalls) == 1
                        ? await WaitFirstAsync()
                        : Ok("""{"items":[{"uid":"u-done","number":9,"owner":{"name":"Alpha","botId":"a-id"},"chat":{"id":"same-chat"},"status":"done","title":"Finished","updatedAt":120}]}"""),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };

            async Task<string> WaitFirstAsync()
            {
                firstHistoryEntered.TrySetResult();
                return await firstHistoryGate.Task;
            }
        })), clock);

        var sync1 = bridge.SyncAsync(autoTick: true);
        await firstHistoryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Manual refresh while the 1st history request is still in-flight (same sequence as Toolbar refresh).
        bridge.Catalog.ExpireAll();
        var sync2 = bridge.SyncAsync(autoTick: true);

        // Old in-flight history request now finishes empty; it must not reinstall the 300s miss throttle.
        firstHistoryGate.SetResult(Ok("""{"items":[]}"""));
        await Task.WhenAll(sync1, sync2).WaitAsync(TimeSpan.FromSeconds(5));

        // Subsequent sync must re-query Alpha history immediately (not blocked for 300s) and auto-bind + tick.
        var synced = await bridge.SyncAsync(autoTick: true).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(synced);
        Assert.Equal(2, Volatile.Read(ref historyCalls));

        var saved = (await repo.ReadAsync()).Todos.Single();
        Assert.Equal("u-done", saved.BotItem?.Uid);
        Assert.Equal("done", saved.BotItem?.Status);
        Assert.True(saved.Done);
        Assert.True(saved.BotItem?.AutoTicked);
    }

    [Fact]
    public async Task ItemsAsyncForAllBotsPickerDoesNotQueryHistoryWhenIncludeClosedIsFalse()
    {
        ConcurrentQueue<string> calls = new();
        var catalog = new OrcaCatalog(new(new Runner(p =>
        {
            var args = p.ArgumentList.ToArray();
            calls.Enqueue(string.Join(" ", args));
            return args switch
            {
                ["bot", "list", "--json"] => Ok("""{"bots":[{"name":"Alpha","id":"a"}]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--json"] => Ok("""{"items":[{"uid":"u-active","number":1,"owner":{"name":"Alpha","botId":"a"},"chat":{"id":"other"},"status":"in_progress","updatedAt":10}]}"""),
                ["bot", "item", "list", "--bot", "Alpha", "--all", "--limit", "100", "--json"] => Ok("""{"items":[{"uid":"u-closed","number":2,"owner":{"name":"Alpha","botId":"a"},"chat":{"id":"unmatched"},"status":"done","updatedAt":20}]}"""),
                _ => throw new InvalidOperationException("Unexpected call: " + string.Join(" ", args))
            };
        })), clock);

        Todo[] todos =
        [
            new("t1", "unmatched chat only")
            {
                BotChat = new("Alpha", 1) { BotId = "a", ChatId = "unmatched" }
            }
        ];

        var pickerActive = await catalog.ItemsAsync(todos, onlyBoundBots: false, includeClosed: false);
        Assert.Equal("u-active", Assert.Single(pickerActive).Uid);
        Assert.Equal(["bot list --json", "bot item list --bot Alpha --json"], calls.ToArray());
    }
}
