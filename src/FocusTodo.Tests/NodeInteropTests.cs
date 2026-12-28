using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace FocusTodo.Tests;

public class NodeInteropTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-cli-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);

    private Task<JsonNode> Cli(params string[] args) => RunCliAsync(paths.Directory, args);

    internal static async Task<JsonNode> RunCliAsync(string dataDirectory, params string[] args)
    {
        var cli = Environment.GetEnvironmentVariable("FOCUS_TODO_CLI")
            ?? @"D:\Codes\githubProject\orca-focus-todo\bin\focus-todo.mjs";
        var start = new ProcessStartInfo("node")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dataDirectory,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["ORCA_FOCUS_TODO_DIR"] = dataDirectory;
        start.ArgumentList.Add(Path.GetFullPath(cli));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.ArgumentList.Add("--json");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await errors);
        return JsonNode.Parse(await output)!;
    }

    [Fact]
    public async Task NodeAndDesktopRoundTripEveryV1Field()
    {
        var fromNode = (await Cli("add", "节点", "--bot", "Sam", "--item", "Sam#13", "--tag", "one,two",
            "--due", "2026-12-31", "--priority", "urgent", "--project", "simpleTodo"))["todo"]!;
        var repo = new FocusTodoStoreRepository(paths);
        var store = await repo.ReadAsync();
        var nodeTodo = Assert.Single(store.Todos);
        Assert.Equal("ST-1", nodeTodo.Ref);
        Assert.Equal("节点", nodeTodo.Text);
        Assert.Equal(13, nodeTodo.BotItem!.ItemNumber);
        var desktop = new Todo("desktop", "图钉", 100)
        {
            Project = "SimpleTodo",
            Done = true,
            DoneAt = 200,
            ArchivedAt = 300,
            List = "work",
            Color = "aqua",
            Priority = "low",
            Tags = ["x"],
            Due = "2026-12-01",
            Bot = new("Sam", "b", "s"),
            BotChat = new("Sam", 101)
            {
                BotId = "b",
                ChatId = "c",
                Title = "T",
                Server = "s",
                MessageId = "m",
                AutoBindSuppressed = true
            },
            BotItem = new("Sam", 42)
            {
                Uid = "u",
                BotId = "b",
                ChatId = "c",
                Status = "done",
                Title = "I",
                Summary = "short",
                Detail = "long",
                UpdatedAt = 170,
                SyncedAt = 180,
                AutoTicked = true
            }
        };
        var saved = await repo.SaveAsync(store, store with
        {
            Lists = [.. store.Lists, new("work", "Work", "SimpleTodo")],
            Todos = [nodeTodo, desktop]
        });
        var expected = JsonNode.Parse("""
          {"id":"desktop","text":"图钉","createdAt":100,"ref":"ST-2","done":true,"project":"SimpleTodo",
           "doneAt":200,"archivedAt":300,"list":"work","color":"aqua","priority":"low","tags":["x"],"due":"2026-12-01",
           "bot":{"name":"Sam","id":"b","server":"s"},
           "botChat":{"botName":"Sam","sentAt":101,"botId":"b","chatId":"c","title":"T","server":"s","messageId":"m","autoBindSuppressed":true},
           "botItem":{"botName":"Sam","itemNumber":42,"uid":"u","botId":"b","chatId":"c","status":"done","title":"I",
                      "summary":"short","detail":"long","updatedAt":170,"syncedAt":180,"autoTicked":true}}
          """);
        Assert.True(JsonNode.DeepEquals(expected, (await Cli("list", "--archived"))["todos"]![0]));
        Assert.True(JsonNode.DeepEquals(fromNode, (await Cli("list"))["todos"]![0]));
        await Cli("done", "st-1");
        var reloaded = await repo.ReadAsync();
        Assert.True(reloaded.Todos[0].Done);
        Assert.NotNull(reloaded.Todos[0].DoneAt);
        Assert.Equal("SimpleTodo", reloaded.Lists[1].Project);
        Assert.Equal(3, reloaded.Refs.Next["ST"]);
        var edited = await repo.SaveAsync(saved, saved with { Todos = [nodeTodo with { Text = "改" }, saved.Todos[1]] });
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(File.ReadAllText(paths.StoreFile))!["todos"]![1]));
        Assert.Equal("改", (string?)(await Cli("list", "--done"))["todos"]![0]!["text"]);
        Assert.Equal(reloaded.Todos[0].DoneAt, edited.Todos[0].DoneAt);
    }

    [Fact]
    public async Task ConcurrentNodeAndDesktopWritersShareOneSeries()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();
        var nodes = Enumerable.Range(1, 5).Select(i => Cli("add", $"node-{i}")).ToArray();
        var writes = Enumerable.Range(1, 15).Select(i =>
            repo.SaveAsync(empty, empty with { Todos = [new($"desktop-{i}", "desk")] }));
        await Task.WhenAll(nodes.Cast<Task>().Concat(writes));
        var result = await repo.ReadAsync();
        Assert.Equal(20, result.Todos.Count);
        Assert.Equal(20, result.Todos.DistinctBy(t => t.Ref).Count());
        Assert.Equal(21, result.Refs.Next["TODO"]);
        Assert.Single(Directory.GetFiles(paths.Directory));
    }

    [Fact]
    public async Task DesktopObservesCliWriteWithoutManualRefresh()
    {
        var vm = new Desktop.MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        var updated = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, _) =>
        {
            if (vm.Open.FirstOrDefault() is { } item) updated.TrySetResult(item.Text);
        };
        await using var watch = vm.Watch(action => action(), error => updated.TrySetException(error));
        await Cli("add", "外部写入");
        Assert.Equal("外部写入", await updated.Task.WaitAsync(TimeSpan.FromSeconds(8)));
    }
}
