using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace FocusTodo.Tests;

public class CliProcessTests : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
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

    private static async Task<ProcessRun> ExecAsync(string? envStoreDir, params string[] args)
    {
        var exe = ResolveCliExecutable();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (envStoreDir != null)
            start.Environment["ORCA_FOCUS_TODO_DIR"] = envStoreDir;
        else
            start.Environment.Remove("ORCA_FOCUS_TODO_DIR");

        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        using var stdoutMs = new MemoryStream();
        using var stderrMs = new MemoryStream();
        var copyOut = process.StandardOutput.BaseStream.CopyToAsync(stdoutMs);
        var copyErr = process.StandardError.BaseStream.CopyToAsync(stderrMs);
        await Task.WhenAll(copyOut, copyErr, process.WaitForExitAsync());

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
