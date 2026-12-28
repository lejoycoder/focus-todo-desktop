using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace FocusTodo.Tests;

public class CliProcessTests : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(30);
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-native-cli-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);

    private static string ResolveCliExecutable()
    {
        var name = OperatingSystem.IsWindows() ? "focus-todo.exe" : "focus-todo";
        var local = Path.Combine(AppContext.BaseDirectory, name);
        Assert.True(File.Exists(local), $"Expected built CLI executable at {local}");
        return local;
    }

    private sealed record ProcessRun(int ExitCode, byte[] RawStdout, byte[] RawStderr, string Stdout, string Stderr);

    private static Task<ProcessRun> ExecAsync(string? envStoreDir, params string[] args) =>
        ExecInDirAsync(workingDirectory: null, envStoreDir, args);

    private static async Task<ProcessRun> ExecInDirAsync(string? workingDirectory, string? envStoreDir, params string[] args)
    {
        var exe = ResolveCliExecutable();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (workingDirectory != null)
            start.WorkingDirectory = workingDirectory;
        if (envStoreDir != null)
            start.Environment["ORCA_FOCUS_TODO_DIR"] = envStoreDir;
        else
            start.Environment.Remove("ORCA_FOCUS_TODO_DIR");

        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        using var stdoutMs = new MemoryStream();
        using var stderrMs = new MemoryStream();
        using var cts = new CancellationTokenSource(ProcessTimeout);
        try
        {
            var copyOut = process.StandardOutput.BaseStream.CopyToAsync(stdoutMs, cts.Token);
            var copyErr = process.StandardError.BaseStream.CopyToAsync(stderrMs, cts.Token);
            await Task.WhenAll(copyOut, copyErr, process.WaitForExitAsync(cts.Token));
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort cleanup when terminating a hung child process.
            }
            throw new TimeoutException($"CLI process timed out after {ProcessTimeout.TotalSeconds:0}s: {string.Join(' ', args)}");
        }

        var rawOut = stdoutMs.ToArray();
        var rawErr = stderrMs.ToArray();
        return new ProcessRun(
            process.ExitCode,
            rawOut,
            rawErr,
            StrictUtf8NoBom.GetString(rawOut),
            StrictUtf8NoBom.GetString(rawErr));
    }

    private static void AssertNoUtf8Bom(byte[] bytes)
    {
        if (bytes.Length >= 3)
            Assert.False(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "Output must not start with UTF-8 BOM.");
    }

    [Fact]
    public async Task ProcessUtf8WithoutBomLfOnlyExitCodesAndDataDirIsolation()
    {
        var envDir = Path.Combine(paths.Directory, "env-store");
        var overrideDir = Path.Combine(paths.Directory, "override-store");
        Directory.CreateDirectory(envDir);
        Directory.CreateDirectory(overrideDir);

        // Help
        var help = await ExecAsync(envDir, "--help");
        Assert.Equal(0, help.ExitCode);
        AssertNoUtf8Bom(help.RawStdout);
        Assert.Empty(help.RawStderr);
        Assert.Contains("--bot", help.Stdout);
        Assert.Contains("--data-dir", help.Stdout);
        Assert.DoesNotContain("--project", help.Stdout);
        Assert.DoesNotContain("\r", help.Stdout);

        // Write via ORCA_FOCUS_TODO_DIR with Chinese text
        var addEnv = await ExecAsync(envDir, "add", "完成激光标定方案", "--bot", "小星", "--priority", "high", "--json");
        Assert.Equal(0, addEnv.ExitCode);
        AssertNoUtf8Bom(addEnv.RawStdout);
        Assert.Empty(addEnv.RawStderr);
        Assert.DoesNotContain("\r", addEnv.Stdout);
        Assert.DoesNotContain("\\u", addEnv.Stdout);
        Assert.Contains("完成激光标定方案", addEnv.Stdout);
        Assert.Contains("小星", addEnv.Stdout);
        Assert.Equal("default", (string)JsonNode.Parse(addEnv.Stdout)!["todo"]!["list"]!);

        // Write via --data-dir overriding ORCA_FOCUS_TODO_DIR (both leading --data-dir= and trailing --data-dir)
        var addOverride = await ExecAsync(envDir, $"--data-dir={overrideDir}", "add", "独立目录中文待办", "--json");
        Assert.Equal(0, addOverride.ExitCode);
        AssertNoUtf8Bom(addOverride.RawStdout);

        var listEnv = await ExecAsync(envDir, "list", "--json");
        Assert.Equal(["完成激光标定方案"], JsonNode.Parse(listEnv.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["text"]!));

        var listOverride = await ExecAsync(envDir, "list", "--data-dir", overrideDir, "--json");
        Assert.Equal(["独立目录中文待办"], JsonNode.Parse(listOverride.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["text"]!));

        // Plain error & JSON error contracts
        var plainErr = await ExecAsync(envDir, "move", "TODO-1", "--category", "不存在分类");
        Assert.Equal(1, plainErr.ExitCode);
        Assert.Empty(plainErr.RawStdout);
        AssertNoUtf8Bom(plainErr.RawStderr);
        Assert.DoesNotContain("\r", plainErr.Stderr);
        Assert.StartsWith("Error: Category \"不存在分类\" not found.", plainErr.Stderr);
        Assert.EndsWith("\n", plainErr.Stderr);

        var jsonErr = await ExecAsync(envDir, "move", "TODO-1", "--category", "不存在分类", "--json");
        Assert.Equal(1, jsonErr.ExitCode);
        Assert.Empty(jsonErr.RawStdout);
        AssertNoUtf8Bom(jsonErr.RawStderr);
        Assert.DoesNotContain("\r", jsonErr.Stderr);
        Assert.DoesNotContain("\\u", jsonErr.Stderr);
        Assert.EndsWith("\n", jsonErr.Stderr);
        Assert.DoesNotContain("\n", jsonErr.Stderr.TrimEnd('\n'));
        Assert.Contains("不存在分类", (string)JsonNode.Parse(jsonErr.Stderr)!["error"]!);
    }

    [Fact]
    public async Task ProcessValueOptionsRejectStandaloneSeparatorAndFallbackEmptyDataDir()
    {
        var workDir = Path.Combine(paths.Directory, "cwd");
        var envDir = Path.Combine(paths.Directory, "env-store");
        var overrideDir = Path.Combine(paths.Directory, "override-store");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(envDir);
        Directory.CreateDirectory(overrideDir);

        await File.WriteAllTextAsync(Path.Combine(envDir, "store.json"),
            """{"schemaVersion":1,"todos":[{"id":"env-1","ref":"TODO-1","text":"环境目录待办"}]}""");
        await File.WriteAllTextAsync(Path.Combine(overrideDir, "store.json"),
            """{"schemaVersion":1,"todos":[{"id":"ovr-1","ref":"TODO-1","text":"覆盖目录待办"}]}""");

        // Standalone `--` must never be swallowed as value for --data-dir or --bot
        var dataDirSep = await ExecInDirAsync(workDir, envDir, "add", "--json", "--data-dir", "--", "task from separator");
        Assert.Equal(1, dataDirSep.ExitCode);
        Assert.Empty(dataDirSep.RawStdout);
        AssertNoUtf8Bom(dataDirSep.RawStderr);
        Assert.Equal("Missing value for --data-dir.", (string)JsonNode.Parse(dataDirSep.Stderr)!["error"]!);
        Assert.False(Directory.Exists(Path.Combine(workDir, "--")));
        Assert.Empty(Directory.GetFileSystemEntries(workDir));

        var botSepHelp = await ExecInDirAsync(workDir, envDir, "add", "--json", "--bot", "--", "--help");
        Assert.Equal(1, botSepHelp.ExitCode);
        Assert.Empty(botSepHelp.RawStdout);
        AssertNoUtf8Bom(botSepHelp.RawStderr);
        Assert.Equal("Missing value for --bot.", (string)JsonNode.Parse(botSepHelp.Stderr)!["error"]!);

        // Confirm envDir was untouched by both failed commands
        var envCheck = await ExecInDirAsync(workDir, envDir, "list", "--data-dir=", "--json");
        Assert.Equal(0, envCheck.ExitCode);
        Assert.Empty(envCheck.RawStderr);
        Assert.Equal(["env-1"], JsonNode.Parse(envCheck.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        // Leading empty --data-dir= overridden by trailing valid --data-dir (last-wins)
        var lastWinsValid = await ExecInDirAsync(workDir, envDir, "--data-dir=", "list", "--data-dir", overrideDir, "--json");
        Assert.Equal(0, lastWinsValid.ExitCode);
        Assert.Empty(lastWinsValid.RawStderr);
        Assert.Equal(["ovr-1"], JsonNode.Parse(lastWinsValid.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));

        // Leading valid --data-dir cleared by trailing empty --data-dir= -> symmetric fallback to ORCA_FOCUS_TODO_DIR
        var lastWinsFallback = await ExecInDirAsync(workDir, envDir, "--data-dir", overrideDir, "list", "--data-dir=", "--json");
        Assert.Equal(0, lastWinsFallback.ExitCode);
        Assert.Empty(lastWinsFallback.RawStderr);
        Assert.Equal(["env-1"], JsonNode.Parse(lastWinsFallback.Stdout)!["todos"]!.AsArray().Select(n => (string)n!["id"]!));
    }

    [Fact]
    public async Task ProcessUpdatePreservesSameBindingMetadataAndSupportsRebindClear()
    {
        await File.WriteAllTextAsync(paths.StoreFile, """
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
                  "botItem": { "botName": "Sam", "itemNumber": 5, "uid": "item-1", "status": "needs_you", "autoTicked": true, "extraItem": 4 }
                }
              ],
              "refs": { "prefixes": {}, "next": { "TODO": 2 } }
            }
            """);

        var same = await ExecAsync(paths.Directory, "update", "TODO-1", "--bot", "Sam", "--item", "Sam#5", "--json");
        Assert.Equal(0, same.ExitCode);
        var outTodo = JsonNode.Parse(same.Stdout)!["todo"]!.AsObject();
        var diskTodo = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]![0]!.AsObject();
        foreach (var node in new[] { outTodo, diskTodo })
        {
            Assert.Equal("bot-1", (string)node["bot"]!["id"]!);
            Assert.Equal("office", (string)node["bot"]!["server"]!);
            Assert.Equal(2, (int)node["bot"]!["extraBot"]!);
            Assert.Equal("item-1", (string)node["botItem"]!["uid"]!);
            Assert.Equal("needs_you", (string)node["botItem"]!["status"]!);
            Assert.True((bool)node["botItem"]!["autoTicked"]!);
            Assert.Equal(4, (int)node["botItem"]!["extraItem"]!);
        }

        var rebind = await ExecAsync(paths.Directory, "update", "TODO-1", "--bot", "Alice", "--item", "Alice#9", "--json");
        Assert.Equal(0, rebind.ExitCode);
        var rebindDisk = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]![0]!.AsObject();
        Assert.Equal("Alice", (string)rebindDisk["bot"]!["name"]!);
        Assert.False(rebindDisk["bot"]!.AsObject().ContainsKey("id"));
        Assert.Equal("Alice", (string)rebindDisk["botItem"]!["botName"]!);
        Assert.Equal(9, (long)rebindDisk["botItem"]!["itemNumber"]!);
        Assert.False(rebindDisk["botItem"]!.AsObject().ContainsKey("uid"));

        var clear = await ExecAsync(paths.Directory, "update", "TODO-1", "--bot", "", "--item", "none", "--json");
        Assert.Equal(0, clear.ExitCode);
        var clearedDisk = JsonNode.Parse(await File.ReadAllTextAsync(paths.StoreFile))!["todos"]![0]!.AsObject();
        Assert.False(clearedDisk.ContainsKey("bot"));
        Assert.False(clearedDisk.ContainsKey("botItem"));
    }

    [Fact]
    public async Task ProcessJsonEmitsRawUtf8BytesForSupplementaryCjkAndEmoji()
    {
        const string cjkExtB = "\U00020000"; // 𠀀 -> F0 A0 80 80
        const string emoji = "\U0001F680";   // 🚀 -> F0 9F 9A 80
        const string literalEscape = @"\uD840\uDC00";
        byte[] extBBytes = [0xF0, 0xA0, 0x80, 0x80];
        byte[] emojiBytes = [0xF0, 0x9F, 0x9A, 0x80];

        var addExt = await ExecAsync(paths.Directory, "add", $"{cjkExtB}字 \"引用\" {emoji}", "--bot", "Sam", "--json");
        Assert.Equal(0, addExt.ExitCode);
        AssertNoUtf8Bom(addExt.RawStdout);
        Assert.True(addExt.RawStdout.AsSpan().IndexOf(extBBytes) >= 0, "Expected raw UTF-8 bytes F0 A0 80 80 in add stdout.");
        Assert.True(addExt.RawStdout.AsSpan().IndexOf(emojiBytes) >= 0, "Expected raw UTF-8 bytes F0 9F 9A 80 in add stdout.");
        Assert.DoesNotContain(@"\uD840\uDC00", addExt.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\uD83D\uDE80", addExt.Stdout, StringComparison.OrdinalIgnoreCase);

        var addLiteral = await ExecAsync(paths.Directory, "add", $"字面{literalEscape}", "--bot", "Sam", "--json");
        Assert.Equal(0, addLiteral.ExitCode);
        Assert.Equal($"字面{literalEscape}", (string)JsonNode.Parse(addLiteral.Stdout)!["todo"]!["text"]!);

        var list = await ExecAsync(paths.Directory, "list", "--bot", "Sam", "--json");
        Assert.Equal(0, list.ExitCode);
        AssertNoUtf8Bom(list.RawStdout);
        Assert.True(list.RawStdout.AsSpan().IndexOf(extBBytes) >= 0, "Expected raw UTF-8 bytes F0 A0 80 80 in list stdout.");
        Assert.True(list.RawStdout.AsSpan().IndexOf(emojiBytes) >= 0, "Expected raw UTF-8 bytes F0 9F 9A 80 in list stdout.");
        var todos = JsonNode.Parse(list.Stdout)!["todos"]!.AsArray();
        Assert.Equal($"{cjkExtB}字 \"引用\" {emoji}", (string)todos[0]!["text"]!);
        Assert.Equal($"字面{literalEscape}", (string)todos[1]!["text"]!);

        // Raw bytes on disk also contain raw UTF-8 F0 A0 80 80 and F0 9F 9A 80
        var diskBytes = await File.ReadAllBytesAsync(paths.StoreFile);
        Assert.True(diskBytes.AsSpan().IndexOf(extBBytes) >= 0, "Expected raw UTF-8 bytes F0 A0 80 80 in store.json.");
        Assert.True(diskBytes.AsSpan().IndexOf(emojiBytes) >= 0, "Expected raw UTF-8 bytes F0 9F 9A 80 in store.json.");

        // Compact JSON error on stderr also emits raw UTF-8 bytes without surrogate escape
        var err = await ExecAsync(paths.Directory, "move", "TODO-1", "--category", $"{cjkExtB}不存在", "--json");
        Assert.Equal(1, err.ExitCode);
        Assert.Empty(err.RawStdout);
        AssertNoUtf8Bom(err.RawStderr);
        Assert.True(err.RawStderr.AsSpan().IndexOf(extBBytes) >= 0, "Expected raw UTF-8 bytes F0 A0 80 80 in JSON stderr.");
        Assert.DoesNotContain(@"\uD840\uDC00", err.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"{cjkExtB}不存在", (string)JsonNode.Parse(err.Stderr)!["error"]!);
    }

    [Fact]
    public async Task TenConcurrentCliProcessesAndCoreWritersShareLockWithZeroLossOrLeaks()
    {
        var repo = new FocusTodoStoreRepository(paths);
        var empty = await repo.ReadAsync();

        var cliTasks = Enumerable.Range(1, 10)
            .Select(i => ExecAsync(paths.Directory, "add", $"并发CLI-{i}", "--priority", "medium", "--json"))
            .ToArray();
        var coreTasks = Enumerable.Range(1, 10)
            .Select(i => repo.SaveAsync(empty, empty with { Todos = [new($"core-{i}", $"并发Core-{i}")] }))
            .ToArray();

        await Task.WhenAll(cliTasks.Cast<Task>().Concat(coreTasks));

        foreach (var cli in cliTasks)
        {
            var res = await cli;
            Assert.True(res.ExitCode == 0, res.Stderr);
            Assert.Empty(res.Stderr);
        }

        var result = await repo.ReadAsync();
        Assert.Equal(20, result.Todos.Count);
        Assert.Equal(20, result.Todos.DistinctBy(t => t.Id).Count());
        Assert.Equal(20, result.Todos.DistinctBy(t => t.Ref).Count());
        Assert.Equal(21, result.Refs.Next["TODO"]);
        Assert.Equal([paths.StoreFile], Directory.GetFiles(paths.Directory));
    }

    [Fact]
    public async Task DesktopMainViewModelAndWatcherObserveNativeCliWriteInRealTime()
    {
        var vm = new Desktop.MainViewModel(paths, TimeProvider.System);
        await vm.LoadAsync();
        var updated = new TaskCompletionSource<Todo>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, _) =>
        {
            if (vm.Open.FirstOrDefault() is { } item) updated.TrySetResult(item);
        };
        await using var watch = vm.Watch(action => action(), error => updated.TrySetException(error));

        var add = await ExecAsync(paths.Directory, "add", "原生CLI实时联动", "--bot", "小星");
        Assert.True(add.ExitCode == 0, add.Stderr);

        var observed = await updated.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("原生CLI实时联动", observed.Text);
        Assert.Equal("小星", observed.Bot?.Name);
    }

    [Fact]
    public async Task NativeCliAndLegacyNodeCliInteroperateSeamlessly()
    {
        // 1. Native CLI adds a rich Chinese todo
        var nativeAdd = await ExecAsync(
            paths.Directory,
            "add", "原生写入项",
            "--bot", "小星",
            "--item", "CEO#42",
            "--priority", "high",
            "--due", "2026-12-31",
            "--tag", "laser,interop",
            "--project", "orca",
            "--json");
        Assert.True(nativeAdd.ExitCode == 0, nativeAdd.Stderr);
        var nativeTodo = JsonNode.Parse(nativeAdd.Stdout)!["todo"]!;
        Assert.Equal("ORC-1", (string)nativeTodo["ref"]!);

        // 2. Legacy Node CLI reads it identically and adds a second todo
        var nodeList1 = await NodeInteropTests.RunCliAsync(paths.Directory, "list");
        Assert.True(JsonNode.DeepEquals(nativeTodo, nodeList1["todos"]![0]));

        var nodeAdd = await NodeInteropTests.RunCliAsync(paths.Directory, "add", "旧版Node写入项", "--bot", "Sam");
        Assert.Equal("TODO-1", (string)nodeAdd["todo"]!["ref"]!);

        // 3. Native CLI reads both in exact storage order with explicit "list": "default"
        var nativeList = await ExecAsync(paths.Directory, "list", "--json");
        Assert.True(nativeList.ExitCode == 0, nativeList.Stderr);
        var todos = JsonNode.Parse(nativeList.Stdout)!["todos"]!.AsArray();
        Assert.Equal(["ORC-1", "TODO-1"], todos.Select(t => (string)t!["ref"]!));
        Assert.All(todos, t => Assert.Equal("default", (string)t!["list"]!));

        // 4. Legacy Node marks ORC-1 done, native CLI updates it and reopens it
        await NodeInteropTests.RunCliAsync(paths.Directory, "done", "orc-1");
        var nativeDoneList = await ExecAsync(paths.Directory, "list", "--done", "--json");
        Assert.Equal(["ORC-1"], JsonNode.Parse(nativeDoneList.Stdout)!["todos"]!.AsArray().Select(t => (string)t!["ref"]!));

        var nativeUpd = await ExecAsync(
            paths.Directory,
            "update", "ORC-1",
            "--text", "双端互通更新",
            "--priority", "urgent",
            "--due", "none",
            "--json");
        Assert.True(nativeUpd.ExitCode == 0, nativeUpd.Stderr);

        var nodeDone = await NodeInteropTests.RunCliAsync(paths.Directory, "list", "--done");
        var nodeSeen = nodeDone["todos"]![0]!.AsObject();
        Assert.Equal("双端互通更新", (string)nodeSeen["text"]!);
        Assert.Equal("urgent", (string)nodeSeen["priority"]!);
        Assert.False(nodeSeen.ContainsKey("due"));
        Assert.Equal("ORC-1", (string)nodeSeen["ref"]!);

        var nativeUndo = await ExecAsync(paths.Directory, "done", "ORC-1", "--undo", "--json");
        Assert.True(nativeUndo.ExitCode == 0, nativeUndo.Stderr);

        var nodeCats = await NodeInteropTests.RunCliAsync(paths.Directory, "categories");
        Assert.Equal(2, (int)nodeCats["categories"]![0]!["openCount"]!);
        Assert.Equal(2, (int)nodeCats["categories"]![0]!["totalCount"]!);
    }
}
