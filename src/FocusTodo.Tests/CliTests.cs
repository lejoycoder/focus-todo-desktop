using System.Text.Json.Nodes;
using FocusTodo.Cli;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class CliTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-cli-unit-").FullName);
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
    public void Dispose() => Directory.Delete(paths.Directory, true);

    private Task<CliResult> Run(params string[] args) => CliApp.RunAsync(args, paths.Directory, clock);
    [Fact]
    public void CoreCleanTagsAndJsonHelpersMatchContract()
    {
        Assert.Equal(
            ["laser", "urgent-check", "a-b"],
            StoreJson.CleanTags(["##laser", "LASER", " urgent check ", "a , b", "   ", "#"]));

        var indented = StoreJson.SerializeJson(new { message = "中文", skipped = (string?)null }, indented: true);
        Assert.Contains("\"message\": \"中文\"", indented);
        Assert.DoesNotContain("\\u", indented);
        Assert.DoesNotContain("\r", indented);
        Assert.DoesNotContain("skipped", indented);

        var compact = StoreJson.SerializeJson(new { error = "分类\"火星\"不存在" }, indented: false);
        Assert.Equal("{\"error\":\"分类\\\"火星\\\"不存在\"}", compact);
        Assert.DoesNotContain("\n", compact);
    }

    [Fact]
    public void CoreDomainCategoryStatsAndFindersMatchContract()
    {
        var lists = new List<TodoList>
        {
            new("default", "Focus Todo"),
            new("work", "工作"),
            new("life", "生活")
        };
        var todos = new List<Todo>
        {
            new("id-1", "默认待办", 1) { Ref = "TODO-1" },
            new("id-2", "工作未完成", 2) { Ref = "ORC-1", List = "work" },
            new("id-3", "工作已完成", 3) { Ref = "ORC-2", List = "work", Done = true, DoneAt = 10 },
            new("id-4", "工作已归档", 4) { Ref = "ORC-3", List = "work", Done = true, DoneAt = 10, ArchivedAt = 20 }
        };

        Assert.Equal("work", TodoDomain.FindCategory(lists, "WORK")?.Id);
        Assert.Equal("work", TodoDomain.FindCategory(lists, " 工作 ")?.Id);
        Assert.Null(TodoDomain.FindCategory(lists, "   "));
        Assert.Null(TodoDomain.FindCategory(lists, "火星"));

        var stats = TodoDomain.GetCategoryStats(todos, lists);
        Assert.Equal(
            [
                new CategoryStats("default", "Focus Todo", 1, 1, true),
                new CategoryStats("work", "工作", 2, 1, false),
                new CategoryStats("life", "生活", 0, 0, false)
            ],
            stats);

        Assert.Equal("id-2", TodoDomain.FindTodo(todos, "orc-1")?.Id);
        Assert.Equal("id-2", TodoDomain.FindTodo(todos, "  ORC-1 ")?.Id);
        Assert.Equal("id-3", TodoDomain.FindTodo(todos, "id-3")?.Id);
        Assert.Null(TodoDomain.FindTodo(todos, "ID-3"));
        Assert.Null(TodoDomain.FindTodo(todos, " "));

        var withList = TodoDomain.WithExplicitList(todos[0]);
        Assert.Equal("default", withList.List);
        Assert.Equal("default", TodoDomain.ListOf(todos[0]));
        Assert.Equal("work", TodoDomain.ListOf(todos[1]));
        Assert.Equal("none", TodoDomain.PriorityOf(todos[0]));
    }

    [Theory]
    [InlineData("\n  \r\n## **Bold** _italic_ `code` ~strike~\nsecond line", "Bold italic code strike")]
    [InlineData("- [x] 完成 `标定` 任务", "完成 标定 任务")]
    [InlineData("- [ ] 未勾选任务", "未勾选任务")]
    [InlineData("* 普通列表项", "普通列表项")]
    [InlineData("12. 有序列表项", "有序列表项")]
    [InlineData("3) 括号序号项", "括号序号项")]
    [InlineData("> 引用行", "引用行")]
    [InlineData("   \n\n  ", "")]
    public void CoreDomainTitleOfStripsMarkdownFromFirstNonEmptyLine(string rawText, string expected)
    {
        Assert.Equal(expected, TodoDomain.TitleOf(new Todo("t1", rawText)));
    }

    [Fact]
    public void CoreDomainTitleOfTruncatesOver60Utf16CharsTo57PlusEllipsis()
    {
        var exact60 = new string('a', 60);
        Assert.Equal(exact60, TodoDomain.TitleOf(new Todo("t1", exact60)));

        var len61 = new string('a', 61);
        Assert.Equal(new string('a', 57) + "...", TodoDomain.TitleOf(new Todo("t2", len61)));

        var cjk61 = new string('测', 61);
        Assert.Equal(new string('测', 57) + "...", TodoDomain.TitleOf(new Todo("t3", cjk61)));
    }

    [Fact]
    public void CoreDomainParsersValidatePrioritiesDatesBotsAndItems()
    {
        Assert.Equal("urgent", TodoDomain.ParsePriority(" URGENT "));
        Assert.Equal("none", TodoDomain.ParsePriority("none"));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParsePriority("super"));

        Assert.Equal("2026-12-31", TodoDomain.ParseDue(" 2026-12-31 ", allowNone: false));
        Assert.Equal("2024-02-29", TodoDomain.ParseDue("2024-02-29", allowNone: false));
        Assert.Null(TodoDomain.ParseDue("NONE", allowNone: true));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseDue("none", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseDue("2026-02-30", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseDue("2026-02-29", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseDue("2026-13-01", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseDue("2026-1-1", allowNone: false));

        Assert.Null(TodoDomain.ParseBot(""));
        Assert.Null(TodoDomain.ParseBot("  NONE "));
        Assert.Equal(new BotRef("小星"), TodoDomain.ParseBot(" 小星 "));

        Assert.Equal(new BotItemLink("小星", 42), TodoDomain.ParseBotItem("小星#42", allowNone: false));
        Assert.Equal(new BotItemLink("CEO", 280), TodoDomain.ParseBotItem(" CEO #280 ", allowNone: false));
        Assert.Null(TodoDomain.ParseBotItem("none", allowNone: true));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseBotItem("none", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseBotItem("CEO", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseBotItem("#42", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseBotItem("CEO#0", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseBotItem("CEO#01", allowNone: false));
        Assert.Throws<ArgumentException>(() => TodoDomain.ParseBotItem("CEO#99999999999999999999999", allowNone: false));
    }

    [Theory]
    [InlineData()]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public async Task TopLevelHelpIncludesBotAndDataDirAndOmitsProject(params string[] args)
    {
        var result = await Run(args);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Contains("Usage: focus-todo <command> [options]", result.Stdout);
        Assert.Contains("--bot", result.Stdout);
        Assert.Contains("--data-dir", result.Stdout);
        Assert.DoesNotContain("--project", result.Stdout);
        Assert.DoesNotContain("\r", result.Stdout);
        Assert.EndsWith("\n", result.Stdout);
    }

    [Theory]
    [InlineData("categories", "--help")]
    [InlineData("categories", "-h")]
    [InlineData("list", "--help")]
    [InlineData("list", "-h")]
    [InlineData("add", "--help")]
    [InlineData("add", "-h")]
    [InlineData("done", "--help")]
    [InlineData("done", "-h")]
    [InlineData("move", "--help")]
    [InlineData("move", "-h")]
    [InlineData("update", "--help")]
    [InlineData("update", "-h")]
    [InlineData("help", "list")]
    public async Task SubcommandHelpReturnsZeroAndConciseUsageWithoutProject(params string[] args)
    {
        var result = await Run(args);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        var command = args[0] == "help" ? args[1] : args[0];
        Assert.Contains($"Usage: focus-todo {command}", result.Stdout);
        Assert.Contains("--data-dir", result.Stdout);
        Assert.DoesNotContain("--project", result.Stdout);
        Assert.DoesNotContain("\r", result.Stdout);
        Assert.EndsWith("\n", result.Stdout);
    }

    [Fact]
    public async Task UnknownCommandAndCaseSensitivityFollowErrorContract()
    {
        var plain = await Run("LIST");
        Assert.Equal(1, plain.ExitCode);
        Assert.Empty(plain.Stdout);
        Assert.StartsWith("Error: Unknown command \"LIST\".", plain.Stderr);
        Assert.EndsWith("\n", plain.Stderr);
        Assert.DoesNotContain("\r", plain.Stderr);

        var json = await Run("nope", "--json");
        Assert.Equal(1, json.ExitCode);
        Assert.Empty(json.Stdout);
        Assert.EndsWith("\n", json.Stderr);
        Assert.DoesNotContain("\n", json.Stderr.TrimEnd('\n'));
        var node = JsonNode.Parse(json.Stderr)!.AsObject();
        Assert.Contains("Unknown command \"nope\"", (string)node["error"]!);

        var missingDataDir = await Run("--data-dir");
        Assert.Equal(1, missingDataDir.ExitCode);
        Assert.Empty(missingDataDir.Stdout);
        Assert.Equal("Error: Missing value for --data-dir.\n", missingDataDir.Stderr);

        var leadingSepDataDir = await Run("--data-dir", "--", "list", "--json");
        Assert.Equal(1, leadingSepDataDir.ExitCode);
        Assert.Empty(leadingSepDataDir.Stdout);
        Assert.Equal("Error: Missing value for --data-dir.\n", leadingSepDataDir.Stderr);

        var subSepDataDir = await Run("add", "--json", "--data-dir", "--", "task from separator");
        Assert.Equal(1, subSepDataDir.ExitCode);
        Assert.Empty(subSepDataDir.Stdout);
        Assert.Equal("Missing value for --data-dir.", (string)JsonNode.Parse(subSepDataDir.Stderr)!["error"]!);
        Assert.False(File.Exists(paths.StoreFile));

        var subSepBotHelp = await Run("add", "--json", "--bot", "--", "--help");
        Assert.Equal(1, subSepBotHelp.ExitCode);
        Assert.Empty(subSepBotHelp.Stdout);
        Assert.Equal("Missing value for --bot.", (string)JsonNode.Parse(subSepBotHelp.Stderr)!["error"]!);
        Assert.False(File.Exists(paths.StoreFile));

        var subSepCat = await Run("move", "TODO-1", "--category", "--", "work");
        Assert.Equal(1, subSepCat.ExitCode);
        Assert.Equal("Error: Missing value for --category.\n", subSepCat.Stderr);

        var subSepDue = await Run("update", "TODO-1", "--due", "--", "2026-12-31");
        Assert.Equal(1, subSepDue.ExitCode);
        Assert.Equal("Error: Missing value for --due.\n", subSepDue.Stderr);
    }

    [Fact]
    public async Task EmptyDataDirFallsBackSymmetricallyAndRespectsLastWins()
    {
        var otherDir = Directory.CreateTempSubdirectory("focus-cli-lastwins-");
        try
        {
            await File.WriteAllTextAsync(paths.StoreFile,
                """{"schemaVersion":1,"todos":[{"id":"fallback-1","ref":"TODO-1","text":"回退目录项"}]}""");
            await File.WriteAllTextAsync(Path.Combine(otherDir.FullName, "store.json"),
                """{"schemaVersion":1,"todos":[{"id":"alt-1","ref":"TODO-1","text":"显式目录项"}]}""");

            var eqEmpty = await Run("list", "--data-dir=", "--json");
            Assert.Equal(0, eqEmpty.ExitCode);
            Assert.Empty(eqEmpty.Stderr);
            Assert.Equal(["fallback-1"], JsonNode.Parse(eqEmpty.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

            var blankEmpty = await Run("list", "--data-dir", "   ", "--json");
            Assert.Equal(0, blankEmpty.ExitCode);
            Assert.Empty(blankEmpty.Stderr);
            Assert.Equal(["fallback-1"], JsonNode.Parse(blankEmpty.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

            var leadingEmptyThenValid = await Run("--data-dir=", "list", "--data-dir", otherDir.FullName, "--json");
            Assert.Equal(0, leadingEmptyThenValid.ExitCode);
            Assert.Equal(["alt-1"], JsonNode.Parse(leadingEmptyThenValid.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

            var leadingValidThenEmpty = await Run("--data-dir", otherDir.FullName, "list", "--data-dir=", "--json");
            Assert.Equal(0, leadingValidThenEmpty.ExitCode);
            Assert.Equal(["fallback-1"], JsonNode.Parse(leadingValidThenEmpty.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

            var trailingEmptyThenValid = await Run("list", "--data-dir=", "--data-dir", otherDir.FullName, "--json");
            Assert.Equal(0, trailingEmptyThenValid.ExitCode);
            Assert.Equal(["alt-1"], JsonNode.Parse(trailingEmptyThenValid.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

            var trailingValidThenBlank = await Run("list", "--data-dir", otherDir.FullName, "--data-dir", "  ", "--json");
            Assert.Equal(0, trailingValidThenBlank.ExitCode);
            Assert.Equal(["fallback-1"], JsonNode.Parse(trailingValidThenBlank.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));
        }
        finally
        {
            otherDir.Delete(true);
        }
    }

    [Fact]
    public async Task CategoriesDoesNotCreateStoreFileAndExcludesArchived()
    {
        var missingDir = Path.Combine(paths.Directory, "not-created-yet");
        var emptyText = await CliApp.RunAsync(["categories"], missingDir, clock);
        Assert.Equal(0, emptyText.ExitCode);
        Assert.Equal("default\tFocus Todo [default]\topen:0 total:0\n", emptyText.Stdout);
        Assert.False(Directory.Exists(missingDir));

        var repo = new FocusTodoStoreRepository(paths);
        await repo.UpdateAsync(_ => StoreJson.Normalize(new FocusTodoStore
        {
            Lists = [new("default", "Focus Todo"), new("work", "工作"), new("life", "生活")],
            Todos =
            [
                new("a", "默认1", 1),
                new("b", "工作未完成", 2) { List = "work" },
                new("c", "工作已完成", 3) { List = "work", Done = true, DoneAt = 10 },
                new("d", "工作已归档", 4) { List = "work", Done = true, DoneAt = 10, ArchivedAt = 20 }
            ]
        }));

        var json = await Run("categories", "--json");
        Assert.Equal(0, json.ExitCode);
        var cats = JsonNode.Parse(json.Stdout)!["categories"]!.AsArray();
        Assert.Equal(3, cats.Count);
        Assert.Equal("default", (string)cats[0]!["id"]!);
        Assert.True((bool)cats[0]!["isDefault"]!);
        Assert.Equal(1, (int)cats[0]!["openCount"]!);
        Assert.Equal(1, (int)cats[0]!["totalCount"]!);
        Assert.Equal("work", (string)cats[1]!["id"]!);
        Assert.False((bool)cats[1]!["isDefault"]!);
        Assert.Equal(1, (int)cats[1]!["openCount"]!);
        Assert.Equal(2, (int)cats[1]!["totalCount"]!);
        Assert.Equal("life", (string)cats[2]!["id"]!);
        Assert.Equal(0, (int)cats[2]!["openCount"]!);
        Assert.Equal(0, (int)cats[2]!["totalCount"]!);

        var text = await Run("categories");
        Assert.Equal(0, text.ExitCode);
        Assert.Equal(
            "default\tFocus Todo [default]\topen:1 total:1\nwork\t工作\topen:1 total:2\nlife\t生活\topen:0 total:0\n",
            text.Stdout);

        var extraArg = await Run("categories", "unexpected");
        Assert.Equal(1, extraArg.ExitCode);
        Assert.Contains("Unexpected argument", extraArg.Stderr);
    }

    [Fact]
    public async Task ListPreservesStorageOrderMatchesBotStrictlyAndAlwaysEmitsListInJson()
    {
        var empty = await Run("list");
        Assert.Equal(0, empty.ExitCode);
        Assert.Equal("No to-dos.\n", empty.Stdout);
        Assert.False(File.Exists(paths.StoreFile));

        // Seed raw JSON with unknown extension fields, needs_you second (must NOT be hoisted),
        // and todos that only have botItem/botChat without todo.bot.
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [
                { "id": "default", "title": "Focus Todo" },
                { "id": "work", "title": "工作" }
              ],
              "todos": [
                {
                  "id": "t1",
                  "ref": "ORC-1",
                  "text": "## 第一条 **普通** 任务\n第二行",
                  "done": false,
                  "createdAt": 100,
                  "project": "orca",
                  "bot": { "name": "小星", "server": "office", "extraBot": 1 },
                  "priority": "high",
                  "due": "2026-12-31",
                  "tags": ["laser", "qa"],
                  "botItem": { "botName": "CEO", "itemNumber": 42 },
                  "customExt": "keep-me"
                },
                {
                  "id": "t2",
                  "ref": "TODO-1",
                  "text": "第二条 needs_you 仅绑 item 和 chat",
                  "done": false,
                  "createdAt": 200,
                  "list": "work",
                  "botChat": { "botName": "小星", "chatId": "c1", "sentAt": 10 },
                  "botItem": { "botName": "小星", "itemNumber": 9, "status": "needs_you" }
                },
                {
                  "id": "t3",
                  "ref": "TODO-2",
                  "text": "已完成项",
                  "done": true,
                  "doneAt": 300,
                  "createdAt": 150,
                  "bot": { "name": "CEO" }
                },
                {
                  "id": "t4",
                  "ref": "TODO-3",
                  "text": "归档项",
                  "done": true,
                  "doneAt": 310,
                  "archivedAt": 320,
                  "createdAt": 50
                }
              ],
              "refs": { "prefixes": { "orca": "ORC" }, "next": { "ORC": 2, "TODO": 4 } }
            }
            """);

        // Default (--open) preserves storage order: t1 before t2 (t2 is needs_you, must NOT hoist!)
        var openJson = await Run("list", "--json");
        Assert.Equal(0, openJson.ExitCode);
        var openRoot = JsonNode.Parse(openJson.Stdout)!;
        Assert.Equal(2, (int)openRoot["count"]!);
        var openTodos = openRoot["todos"]!.AsArray();
        Assert.Equal(["t1", "t2"], openTodos.Select(n => (string)n!["id"]!));
        // Explicit "list": "default" even though omitted on disk; unknown fields preserved
        Assert.Equal("default", (string)openTodos[0]!["list"]!);
        Assert.Equal("keep-me", (string)openTodos[0]!["customExt"]!);
        Assert.Equal(1, (int)openTodos[0]!["bot"]!["extraBot"]!);
        Assert.Equal("work", (string)openTodos[1]!["list"]!);

        // Text formatting check
        var openText = await Run("list");
        Assert.Equal(0, openText.ExitCode);
        Assert.Equal(
            "[ ] ORC-1 第一条 普通 任务 (Focus Todo) !high due:2026-12-31 @bot:小星@office @orca #laser #qa [CEO#42]\n" +
            "[ ] TODO-1 第二条 needsyou 仅绑 item 和 chat (工作) [小星#9]\n",
            openText.Stdout);

        // --bot matches ONLY todo.bot?.name (case-insensitive); t2 only has botItem/botChat so it is unbound!
        var botXiao = await Run("list", "--bot", "小星", "--json");
        Assert.Equal(0, botXiao.ExitCode);
        Assert.Equal(["t1"], JsonNode.Parse(botXiao.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        var botNone = await Run("list", "--bot", "NONE", "--json");
        Assert.Equal(0, botNone.ExitCode);
        Assert.Equal(["t2"], JsonNode.Parse(botNone.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        var botEmpty = await Run("list", "--bot=", "--json");
        Assert.Equal(0, botEmpty.ExitCode);
        Assert.Equal(["t2"], JsonNode.Parse(botEmpty.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        // --done, --all, --archived, --category
        var doneRes = await Run("list", "--done", "--bot", "ceo", "--json");
        Assert.Equal(["t3"], JsonNode.Parse(doneRes.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        var allRes = await Run("list", "--all", "--json");
        Assert.Equal(["t1", "t2", "t3"], JsonNode.Parse(allRes.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        var archRes = await Run("list", "--archived", "--json");
        Assert.Equal(["t4"], JsonNode.Parse(archRes.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        var catRes = await Run("list", "--category", "工作", "--json");
        Assert.Equal(["t2"], JsonNode.Parse(catRes.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        // Conflicting filters & invalid category & bool value
        var conflict = await Run("list", "--done", "--open");
        Assert.Equal(1, conflict.ExitCode);
        Assert.Contains("Conflicting list filters: --open, --done.", conflict.Stderr);

        var badCat = await Run("list", "--category", "不存在");
        Assert.Equal(1, badCat.ExitCode);
        Assert.Contains("Category \"不存在\" not found.", badCat.Stderr);
        Assert.Contains("工作 (work)", badCat.Stderr);

        var badBool = await Run("list", "--open=true");
        Assert.Equal(1, badBool.ExitCode);
        Assert.Contains("Flag --open does not take a value.", badBool.Stderr);

        // --data-dir overrides storeDirOverride (both leading and trailing, space and =)
        var otherDir = Directory.CreateTempSubdirectory("focus-cli-alt-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(otherDir.FullName, "store.json"),
                """{"schemaVersion":1,"todos":[{"id":"alt-1","ref":"TODO-1","text":"隔离目录项"}]}""");

            var lead = await CliApp.RunAsync(["--data-dir", otherDir.FullName, "list", "--json"], paths.Directory, clock);
            Assert.Equal(0, lead.ExitCode);
            Assert.Equal(["alt-1"], JsonNode.Parse(lead.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

            var trail = await CliApp.RunAsync(["list", $"--data-dir={otherDir.FullName}", "--json"], paths.Directory, clock);
            Assert.Equal(0, trail.ExitCode);
            Assert.Equal(["alt-1"], JsonNode.Parse(trail.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));
        }
        finally
        {
            otherDir.Delete(true);
        }
    }

    [Fact]
    public async Task AddCreatesNormalizedTodoSupportsAllOptionsAndFallsBackUnknownCategory()
    {
        var repo = new FocusTodoStoreRepository(paths);
        await repo.UpdateAsync(_ => StoreJson.Normalize(new FocusTodoStore
        {
            Lists = [new("default", "Focus Todo"), new("work", "工作"), new("life", "生活")]
        }));

        var add1 = await Run(
            "add", "完成", "激光标定方案",
            "--category", "工作",
            "--priority", "high",
            "--due", "2026-12-31",
            "--tag", "laser,urgent-check",
            "--tag", "LASER",
            "--tag", "qa pass",
            "--bot", "小星",
            "--project", "orca",
            "--item", "CEO#42",
            "--json");
        Assert.Equal(0, add1.ExitCode);
        Assert.Empty(add1.Stderr);
        var root1 = JsonNode.Parse(add1.Stdout)!;
        var todo1 = root1["todo"]!.AsObject();
        Assert.Equal("ORC-1", (string)todo1["ref"]!);
        Assert.Equal("完成 激光标定方案", (string)todo1["text"]!);
        Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds(), (long)todo1["createdAt"]!);
        Assert.Equal("work", (string)todo1["list"]!);
        Assert.Equal("high", (string)todo1["priority"]!);
        Assert.Equal("2026-12-31", (string)todo1["due"]!);
        Assert.Equal(["laser", "urgent-check", "qa-pass"], todo1["tags"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("小星", (string)todo1["bot"]!["name"]!);
        Assert.Equal("orca", (string)todo1["project"]!);
        Assert.Equal("CEO", (string)todo1["botItem"]!["botName"]!);
        Assert.Equal(42, (long)todo1["botItem"]!["itemNumber"]!);
        Assert.Equal("work", (string)root1["category"]!["id"]!);
        Assert.False((bool)root1["category"]!["isDefault"]!);
        Assert.False((bool)root1["fallbackToDefault"]!);

        // Unknown category falls back to default without creating a new category; omits list on disk, emits default in JSON
        var addFallbackJson = await Run("add", "未匹配分类任务", "--category", "不存在分类", "--bot", "none", "--json");
        Assert.Equal(0, addFallbackJson.ExitCode);
        var root2 = JsonNode.Parse(addFallbackJson.Stdout)!;
        Assert.True((bool)root2["fallbackToDefault"]!);
        Assert.Equal("default", (string)root2["category"]!["id"]!);
        Assert.True((bool)root2["category"]!["isDefault"]!);
        Assert.Equal("default", (string)root2["todo"]!["list"]!);
        Assert.Null(root2["todo"]!["bot"]);

        var diskJson = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!;
        Assert.Equal(["default", "work", "life"], diskJson["lists"]!.AsArray().Select(l => (string)l!["id"]!));
        Assert.False(diskJson["todos"]![1]!.AsObject().ContainsKey("list"));
        Assert.Equal(2, (long)diskJson["refs"]!["next"]!["ORC"]!);
        Assert.Equal(2, (long)diskJson["refs"]!["next"]!["TODO"]!);

        // Text mode fallback parenthetical note
        var addFallbackText = await Run("add", "文本回退任务", "--category", "火星");
        Assert.Equal(0, addFallbackText.ExitCode);
        Assert.Equal(
            "Added [ ] TODO-2 文本回退任务 (Focus Todo) (category \"火星\" not found; placed in \"Focus Todo\")\n",
            addFallbackText.Stdout);

        // Separator `--` treats following tokens strictly as positionals; `--bot -h` treats `-h` as value
        var sep = await Run("add", "--", "--help", "-h", "--data-dir", "foo");
        Assert.Equal(0, sep.ExitCode);
        Assert.Contains("--help -h --data-dir foo", sep.Stdout);

        var botDashH = await Run("add", "特殊名", "--bot", "-h", "--json");
        Assert.Equal(0, botDashH.ExitCode);
        Assert.Equal("-h", (string)JsonNode.Parse(botDashH.Stdout)!["todo"]!["bot"]!["name"]!);

        // Validation errors
        Assert.Equal(1, (await Run("add")).ExitCode);
        Assert.Equal(1, (await Run("add", "Bad due", "--due", "2026-02-30")).ExitCode);
        Assert.Equal(1, (await Run("add", "Bad due", "--due", "none")).ExitCode);
        Assert.Equal(1, (await Run("add", "Bad prio", "--priority", "super")).ExitCode);
        Assert.Equal(1, (await Run("add", "Bad item", "--item", "CEO")).ExitCode);
        Assert.Equal(1, (await Run("add", "Bad item", "--item", "none")).ExitCode);
        Assert.Equal(1, (await Run("add", "Bad opt", "--unknown")).ExitCode);
        Assert.Equal(1, (await Run("add", "Missing val", "--due")).ExitCode);
    }

    [Fact]
    public async Task DoneAndUndoUpdateCompletionAndClearOnlyAutoTicked()
    {
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [{ "id": "default", "title": "Focus Todo" }],
              "todos": [
                {
                  "id": "t-auto",
                  "ref": "TODO-1",
                  "text": "自动勾选待办",
                  "done": false,
                  "createdAt": 100,
                  "custom": 1,
                  "botItem": { "botName": "小星", "itemNumber": 7, "status": "done", "autoTicked": true, "extraItem": "keep" }
                },
                {
                  "id": "t-plain",
                  "ref": "TODO-2",
                  "text": "普通绑定待办",
                  "done": true,
                  "doneAt": 200,
                  "createdAt": 110,
                  "botItem": { "botName": "CEO", "itemNumber": 3, "status": "in_progress" }
                }
              ],
              "refs": { "prefixes": {}, "next": { "TODO": 3 } }
            }
            """);

        var doneRes = await Run("done", "todo-1");
        Assert.Equal(0, doneRes.ExitCode);
        Assert.Equal("Done [x] TODO-1 自动勾选待办 (Focus Todo) [小星#7]\n", doneRes.Stdout);

        clock.Advance(TimeSpan.FromMinutes(5));
        var undoRes = await Run("done", "t-auto", "--undo", "--json");
        Assert.Equal(0, undoRes.ExitCode);
        var todo = JsonNode.Parse(undoRes.Stdout)!["todo"]!.AsObject();
        Assert.False((bool)todo["done"]!);
        Assert.False(todo.ContainsKey("doneAt"));
        Assert.Equal(1, (int)todo["custom"]!);
        var item = todo["botItem"]!.AsObject();
        Assert.False(item.ContainsKey("autoTicked"));
        Assert.Equal("done", (string)item["status"]!);
        Assert.Equal("keep", (string)item["extraItem"]!);

        var undoPlain = await Run("done", "TODO-2", "--undo");
        Assert.Equal(0, undoPlain.ExitCode);
        Assert.Equal("Reopened [ ] TODO-2 普通绑定待办 (Focus Todo) [CEO#3]\n", undoPlain.Stdout);

        Assert.Equal(1, (await Run("done")).ExitCode);
        Assert.Equal(1, (await Run("done", "TODO-1", "TODO-2")).ExitCode);
        Assert.Equal(1, (await Run("done", "NOPE-999")).ExitCode);
    }

    [Fact]
    public async Task MoveRequiresExistingCategoryAndPreservesRefProjectArchivedAndOrder()
    {
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [
                { "id": "default", "title": "Focus Todo" },
                { "id": "work", "title": "工作" },
                { "id": "life", "title": "生活" }
              ],
              "todos": [
                { "id": "t0", "ref": "TODO-1", "text": "首项", "done": false, "createdAt": 1 },
                { "id": "t1", "ref": "ORC-1", "text": "中项", "done": true, "doneAt": 5, "archivedAt": 9, "createdAt": 2, "project": "orca", "list": "work", "ext": "keep" },
                { "id": "t2", "ref": "TODO-2", "text": "末项", "done": false, "createdAt": 3 }
              ],
              "refs": { "prefixes": { "orca": "ORC" }, "next": { "ORC": 2, "TODO": 3 } }
            }
            """);

        var moved = await Run("move", "orc-1", "--category", "生活", "--json");
        Assert.Equal(0, moved.ExitCode);
        var movedRoot = JsonNode.Parse(moved.Stdout)!;
        Assert.Equal("life", (string)movedRoot["todo"]!["list"]!);
        Assert.Equal("ORC-1", (string)movedRoot["todo"]!["ref"]!);
        Assert.Equal("orca", (string)movedRoot["todo"]!["project"]!);
        Assert.Equal(9, (long)movedRoot["todo"]!["archivedAt"]!);
        Assert.Equal("keep", (string)movedRoot["todo"]!["ext"]!);
        Assert.Equal("life", (string)movedRoot["category"]!["id"]!);

        // Move back to default omits list on disk, outputs "default" in JSON, preserves order
        var back = await Run("move", "ORC-1", "--category", "default", "--json");
        Assert.Equal(0, back.ExitCode);
        Assert.Equal("default", (string)JsonNode.Parse(back.Stdout)!["todo"]!["list"]!);
        var disk = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!;
        Assert.Equal(["t0", "t1", "t2"], disk["todos"]!.AsArray().Select(n => (string)n!["id"]!));
        Assert.False(disk["todos"]![1]!.AsObject().ContainsKey("list"));

        var movedText = await Run("move", "ORC-1", "--category", "WORK");
        Assert.Equal(0, movedText.ExitCode);
        Assert.Equal("Moved [x] ORC-1 中项 (工作) @orca\n", movedText.Stdout);

        Assert.Equal(1, (await Run("move", "ORC-1")).ExitCode);
        Assert.Equal(1, (await Run("move", "ORC-1", "--category", "")).ExitCode);
        Assert.Equal(1, (await Run("move", "ORC-1", "--category", "火星")).ExitCode);
        Assert.Equal(1, (await Run("move", "NOPE-1", "--category", "work")).ExitCode);
        Assert.Equal(1, (await Run("move", "ORC-1", "TODO-1", "--category", "work")).ExitCode);
    }

    [Fact]
    public async Task UpdateModifiesAndClearsFieldsPreservingRefBotChatAndTagPrecedence()
    {
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [
                { "id": "default", "title": "Focus Todo" },
                { "id": "work", "title": "工作" }
              ],
              "todos": [
                {
                  "id": "t1",
                  "ref": "ORC-1",
                  "text": "原任务",
                  "done": false,
                  "createdAt": 100,
                  "project": "orca",
                  "priority": "high",
                  "due": "2026-12-31",
                  "tags": ["a", "b"],
                  "bot": { "name": "小星" },
                  "botChat": { "botName": "小星", "chatId": "c-1", "sentAt": 100, "extraChat": 9 },
                  "botItem": { "botName": "CEO", "itemNumber": 1 },
                  "ext": "keep"
                }
              ],
              "refs": { "prefixes": { "orca": "ORC" }, "next": { "ORC": 2 } }
            }
            """);

        // Empty update fails even with --json or --data-dir
        var empty = await Run("update", "ORC-1", "--json");
        Assert.Equal(1, empty.ExitCode);
        Assert.Equal("No update fields specified.", (string)JsonNode.Parse(empty.Stderr)!["error"]!);

        var upd1 = await Run(
            "update", "orc-1",
            "--text", "更新后任务",
            "--category", "WORK",
            "--priority", "urgent",
            "--due", "none",
            "--clear-tags",
            "--project", "none",
            "--bot", "副机管家",
            "--item", "CEO#280",
            "--json");
        Assert.Equal(0, upd1.ExitCode);
        var t1 = JsonNode.Parse(upd1.Stdout)!["todo"]!.AsObject();
        Assert.Equal("ORC-1", (string)t1["ref"]!);
        Assert.Equal("更新后任务", (string)t1["text"]!);
        Assert.Equal("work", (string)t1["list"]!);
        Assert.Equal("urgent", (string)t1["priority"]!);
        Assert.False(t1.ContainsKey("due"));
        Assert.False(t1.ContainsKey("tags"));
        Assert.False(t1.ContainsKey("project"));
        Assert.Equal("副机管家", (string)t1["bot"]!["name"]!);
        Assert.Equal("CEO", (string)t1["botItem"]!["botName"]!);
        Assert.Equal(280, (long)t1["botItem"]!["itemNumber"]!);
        Assert.Equal("c-1", (string)t1["botChat"]!["chatId"]!);
        Assert.Equal(9, (int)t1["botChat"]!["extraChat"]!);
        Assert.Equal("keep", (string)t1["ext"]!);

        // --tag takes precedence over --clear-tags
        var upd2 = await Run("update", "ORC-1", "--tag", "v2,release", "--clear-tags", "--json");
        Assert.Equal(0, upd2.ExitCode);
        var t2 = JsonNode.Parse(upd2.Stdout)!["todo"]!.AsObject();
        Assert.Equal(["v2", "release"], t2["tags"]!.AsArray().Select(n => (string)n!));

        // Clear remaining fields with none / "" and move back to default
        var upd3 = await Run(
            "update", "ORC-1",
            "--category", "default",
            "--priority", "none",
            "--bot", "",
            "--item", "none",
            "--json");
        Assert.Equal(0, upd3.ExitCode);
        var t3 = JsonNode.Parse(upd3.Stdout)!["todo"]!.AsObject();
        Assert.Equal("default", (string)t3["list"]!);
        Assert.False(t3.ContainsKey("priority"));
        Assert.False(t3.ContainsKey("bot"));
        Assert.False(t3.ContainsKey("botItem"));
        var disk = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!;
        Assert.False(disk["todos"]![0]!.AsObject().ContainsKey("list"));

        // Plain text output
        var updText = await Run("update", "ORC-1", "--due", "2027-01-15");
        Assert.Equal(0, updText.ExitCode);
        Assert.Equal("Updated [ ] ORC-1 更新后任务 (Focus Todo) due:2027-01-15 #v2 #release\n", updText.Stdout);

        // Validation errors
        Assert.Equal(1, (await Run("update", "ORC-1", "--text", "   ")).ExitCode);
        Assert.Equal(1, (await Run("update", "ORC-1", "--due", "2026-02-30")).ExitCode);
        Assert.Equal(1, (await Run("update", "ORC-1", "--priority", "bad")).ExitCode);
        Assert.Equal(1, (await Run("update", "ORC-1", "--item", "bad")).ExitCode);
        Assert.Equal(1, (await Run("update", "ORC-1", "--category", "火星")).ExitCode);
        Assert.Equal(1, (await Run("update", "NOPE-1", "--text", "x")).ExitCode);
        Assert.Equal(1, (await Run("update")).ExitCode);
    }

    [Fact]
    public async Task UpdatePreservesExistingBotAndItemMetadataWhenRebindingSameTarget()
    {
        const string seededStore = """
            {
              "schemaVersion": 1,
              "lists": [{ "id": "default", "title": "Focus Todo" }],
              "todos": [
                {
                  "id": "t1",
                  "ref": "TODO-1",
                  "text": "远端绑定任务",
                  "done": false,
                  "createdAt": 100,
                  "bot": { "name": "Sam", "id": "bot-1", "server": "office", "extraBot": 2 },
                  "botItem": {
                    "botName": "Sam",
                    "itemNumber": 5,
                    "uid": "item-1",
                    "botId": "bot-1",
                    "chatId": "chat-1",
                    "status": "needs_you",
                    "title": "Need decision",
                    "summary": "Pick A or B",
                    "detail": "Full detail",
                    "updatedAt": 1000,
                    "syncedAt": 2000,
                    "autoTicked": true,
                    "extraItem": 4
                  }
                }
              ],
              "refs": { "prefixes": {}, "next": { "TODO": 2 } }
            }
            """;
        await File.WriteAllTextAsync(paths.StoreFile, seededStore);

        // Same bot name & same item number: preserve all remote metadata & extensions
        var sameRes = await Run("update", "TODO-1", "--bot", "Sam", "--item", "Sam#5", "--json");
        Assert.Equal(0, sameRes.ExitCode);
        foreach (var todoNode in new[]
        {
            JsonNode.Parse(sameRes.Stdout)!["todo"]!.AsObject(),
            JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]![0]!.AsObject()
        })
        {
            var bot = todoNode["bot"]!.AsObject();
            Assert.Equal("Sam", (string)bot["name"]!);
            Assert.Equal("bot-1", (string)bot["id"]!);
            Assert.Equal("office", (string)bot["server"]!);
            Assert.Equal(2, (int)bot["extraBot"]!);

            var item = todoNode["botItem"]!.AsObject();
            Assert.Equal("Sam", (string)item["botName"]!);
            Assert.Equal(5, (long)item["itemNumber"]!);
            Assert.Equal("item-1", (string)item["uid"]!);
            Assert.Equal("bot-1", (string)item["botId"]!);
            Assert.Equal("chat-1", (string)item["chatId"]!);
            Assert.Equal("needs_you", (string)item["status"]!);
            Assert.Equal("Need decision", (string)item["title"]!);
            Assert.Equal("Pick A or B", (string)item["summary"]!);
            Assert.Equal("Full detail", (string)item["detail"]!);
            Assert.Equal(1000, (long)item["updatedAt"]!);
            Assert.Equal(2000, (long)item["syncedAt"]!);
            Assert.True((bool)item["autoTicked"]!);
            Assert.Equal(4, (int)item["extraItem"]!);
        }

        // Case-only difference updates name/botName while preserving remote identity & extensions
        var caseRes = await Run("update", "TODO-1", "--bot", "sam", "--item", "SAM#5", "--json");
        Assert.Equal(0, caseRes.ExitCode);
        foreach (var todoNode in new[]
        {
            JsonNode.Parse(caseRes.Stdout)!["todo"]!.AsObject(),
            JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]![0]!.AsObject()
        })
        {
            var bot = todoNode["bot"]!.AsObject();
            Assert.Equal("sam", (string)bot["name"]!);
            Assert.Equal("bot-1", (string)bot["id"]!);
            Assert.Equal("office", (string)bot["server"]!);
            Assert.Equal(2, (int)bot["extraBot"]!);

            var item = todoNode["botItem"]!.AsObject();
            Assert.Equal("SAM", (string)item["botName"]!);
            Assert.Equal(5, (long)item["itemNumber"]!);
            Assert.Equal("item-1", (string)item["uid"]!);
            Assert.Equal("needs_you", (string)item["status"]!);
            Assert.True((bool)item["autoTicked"]!);
            Assert.Equal(4, (int)item["extraItem"]!);
        }

        // Different item number or different bot replaces cleanly without leaking stale metadata
        var rebindNum = await Run("update", "TODO-1", "--bot", "Alice", "--item", "Sam#6", "--json");
        Assert.Equal(0, rebindNum.ExitCode);
        var rebindTodo = JsonNode.Parse(rebindNum.Stdout)!["todo"]!.AsObject();
        var newBot = rebindTodo["bot"]!.AsObject();
        Assert.Equal("Alice", (string)newBot["name"]!);
        Assert.False(newBot.ContainsKey("id"));
        Assert.False(newBot.ContainsKey("server"));
        Assert.False(newBot.ContainsKey("extraBot"));
        var newItem = rebindTodo["botItem"]!.AsObject();
        Assert.Equal("Sam", (string)newItem["botName"]!);
        Assert.Equal(6, (long)newItem["itemNumber"]!);
        Assert.False(newItem.ContainsKey("uid"));
        Assert.False(newItem.ContainsKey("status"));
        Assert.False(newItem.ContainsKey("autoTicked"));
        Assert.False(newItem.ContainsKey("extraItem"));

        // Different botName with same itemNumber also replaces cleanly
        await File.WriteAllTextAsync(paths.StoreFile, seededStore);
        var rebindBotName = await Run("update", "TODO-1", "--item", "Bob#5", "--json");
        Assert.Equal(0, rebindBotName.ExitCode);
        var bobItem = JsonNode.Parse(rebindBotName.Stdout)!["todo"]!["botItem"]!.AsObject();
        Assert.Equal("Bob", (string)bobItem["botName"]!);
        Assert.Equal(5, (long)bobItem["itemNumber"]!);
        Assert.False(bobItem.ContainsKey("uid"));
        Assert.False(bobItem.ContainsKey("extraItem"));

        // Explicit none/empty still clears
        var cleared = await Run("update", "TODO-1", "--bot", "none", "--item", "none", "--json");
        Assert.Equal(0, cleared.ExitCode);
        var clearedTodo = JsonNode.Parse(cleared.Stdout)!["todo"]!.AsObject();
        Assert.False(clearedTodo.ContainsKey("bot"));
        Assert.False(clearedTodo.ContainsKey("botItem"));
    }

    [Fact]
    public async Task PreservesUnknownFieldsAtAllLevelsAndRefusesNewerSchemaOrCorruptJson()
    {
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "rootExt": { "v": 1 },
              "lists": [
                { "id": "default", "title": "Focus Todo", "listExt": "L" },
                { "id": "work", "title": "工作" }
              ],
              "todos": [
                {
                  "id": "seed",
                  "ref": "TODO-1",
                  "text": "种子",
                  "done": false,
                  "createdAt": 10,
                  "todoExt": true,
                  "bot": { "name": "Sam", "botExt": 2 },
                  "botChat": { "botName": "Sam", "sentAt": 10, "chatExt": 3 },
                  "botItem": { "botName": "Sam", "itemNumber": 5, "itemExt": 4 }
                }
              ],
              "refs": { "prefixes": {}, "next": { "TODO": 2 }, "refsExt": "R" }
            }
            """);

        Assert.Equal(0, (await Run("add", "新增项")).ExitCode);
        Assert.Equal(0, (await Run("done", "TODO-1")).ExitCode);
        Assert.Equal(0, (await Run("move", "TODO-1", "--category", "work")).ExitCode);
        Assert.Equal(0, (await Run("update", "TODO-1", "--text", "种子改")).ExitCode);

        var disk = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!;
        Assert.Equal(1, (int)disk["rootExt"]!["v"]!);
        Assert.Equal("R", (string)disk["refs"]!["refsExt"]!);
        Assert.Equal("L", (string)disk["lists"]![0]!["listExt"]!);
        var seed = disk["todos"]![0]!;
        Assert.True((bool)seed["todoExt"]!);
        Assert.Equal(2, (int)seed["bot"]!["botExt"]!);
        Assert.Equal(3, (int)seed["botChat"]!["chatExt"]!);
        Assert.Equal(4, (int)seed["botItem"]!["itemExt"]!);

        // schemaVersion > 1 must fail read & write without modifying file
        const string futureRaw = """{"schemaVersion":2,"todos":[{"v2":true}]}""";
        await File.WriteAllTextAsync(paths.StoreFile, futureRaw);
        foreach (var cmd in new[]
        {
            new[] { "categories", "--json" },
            new[] { "list", "--json" },
            new[] { "add", "blocked", "--json" },
            new[] { "done", "TODO-1", "--json" },
            new[] { "move", "TODO-1", "--category", "default", "--json" },
            new[] { "update", "TODO-1", "--text", "x", "--json" }
        })
        {
            var res = await Run(cmd);
            Assert.Equal(1, res.ExitCode);
            Assert.Empty(res.Stdout);
            Assert.Contains("schemaVersion 2", (string)JsonNode.Parse(res.Stderr)!["error"]!);
            Assert.Equal(futureRaw, await File.ReadAllTextAsync(paths.StoreFile));
        }

        // Corrupt JSON must fail without modifying file
        const string corruptRaw = "{not-valid-json";
        await File.WriteAllTextAsync(paths.StoreFile, corruptRaw);
        var corruptList = await Run("list");
        Assert.Equal(1, corruptList.ExitCode);
        Assert.Empty(corruptList.Stdout);
        Assert.StartsWith("Error: ", corruptList.Stderr);
        var corruptAdd = await Run("add", "blocked");
        Assert.Equal(1, corruptAdd.ExitCode);
        Assert.Equal(corruptRaw, await File.ReadAllTextAsync(paths.StoreFile));
    }

    [Fact]
    public async Task DuplicateIdsInAnomalousStoreUpdateOnlyTargetedItemWithoutThrowing()
    {
        await File.WriteAllTextAsync(paths.StoreFile, """
            {
              "schemaVersion": 1,
              "lists": [
                { "id": "default", "title": "Focus Todo" },
                { "id": "work", "title": "工作" }
              ],
              "todos": [
                { "id": "dup", "ref": "TODO-1", "text": "重复ID第一条", "done": false, "createdAt": 100 },
                { "id": "dup", "ref": "TODO-2", "text": "重复ID第二条", "done": false, "createdAt": 200 }
              ],
              "refs": { "prefixes": {}, "next": { "TODO": 3 } }
            }
            """);

        var doneRes = await Run("done", "TODO-1", "--json");
        Assert.Equal(0, doneRes.ExitCode);
        Assert.Empty(doneRes.Stderr);
        var doneOut = JsonNode.Parse(doneRes.Stdout)!["todo"]!.AsObject();
        Assert.Equal("TODO-1", (string)doneOut["ref"]!);
        Assert.True((bool)doneOut["done"]!);
        var diskAfterDone = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]!.AsArray();
        Assert.True((bool)diskAfterDone[0]!["done"]!);
        Assert.False((bool)diskAfterDone[1]!["done"]!);

        var moveRes = await Run("move", "TODO-2", "--category", "work", "--json");
        Assert.Equal(0, moveRes.ExitCode);
        Assert.Empty(moveRes.Stderr);
        var moveOut = JsonNode.Parse(moveRes.Stdout)!["todo"]!.AsObject();
        Assert.Equal("TODO-2", (string)moveOut["ref"]!);
        Assert.Equal("work", (string)moveOut["list"]!);
        var diskAfterMove = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]!.AsArray();
        Assert.False(diskAfterMove[0]!.AsObject().ContainsKey("list"));
        Assert.Equal("work", (string)diskAfterMove[1]!["list"]!);

        var updRes = await Run("update", "TODO-1", "--text", "更新第一条", "--priority", "high", "--json");
        Assert.Equal(0, updRes.ExitCode);
        Assert.Empty(updRes.Stderr);
        var updOut = JsonNode.Parse(updRes.Stdout)!["todo"]!.AsObject();
        Assert.Equal("TODO-1", (string)updOut["ref"]!);
        Assert.Equal("更新第一条", (string)updOut["text"]!);
        Assert.Equal("high", (string)updOut["priority"]!);
        var diskAfterUpd = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]!.AsArray();
        Assert.Equal("更新第一条", (string)diskAfterUpd[0]!["text"]!);
        Assert.Equal("重复ID第二条", (string)diskAfterUpd[1]!["text"]!);

        var undoById = await Run("done", "dup", "--undo", "--json");
        Assert.Equal(0, undoById.ExitCode);
        Assert.Empty(undoById.Stderr);
        var undoOut = JsonNode.Parse(undoById.Stdout)!["todo"]!.AsObject();
        Assert.Equal("TODO-1", (string)undoOut["ref"]!);
        Assert.False((bool)undoOut["done"]!);
    }

    [Fact]
    public async Task LockContentionFailureFollowsErrorContract()
    {
        await using var lease = await StoreLock.AcquireAsync(paths);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var res = await CliApp.RunAsync(["add", "blocked-by-lock", "--json"], paths.Directory, clock, cts.Token);
        Assert.Equal(1, res.ExitCode);
        Assert.Empty(res.Stdout);
        Assert.False(string.IsNullOrWhiteSpace((string?)JsonNode.Parse(res.Stderr)!["error"]));
        Assert.False(File.Exists(paths.StoreFile));
    }
}
