using System.Diagnostics;

namespace FocusTodo.Tests;

public class PublishScriptTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("focus-publish-sec-");
    private readonly List<string> createdJunctions = [];

    public void Dispose()
    {
        for (int i = createdJunctions.Count - 1; i >= 0; i--)
        {
            var junction = createdJunctions[i];
            if (Directory.Exists(junction))
                Directory.Delete(junction, recursive: false);
        }
        if (root.Exists)
            root.Delete(recursive: true);
    }

    private static string ResolvePublishScript()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var script = Path.Combine(dir.FullName, "scripts", "publish.ps1");
            if (File.Exists(Path.Combine(dir.FullName, "FocusTodo.sln")) && File.Exists(script))
                return script;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Could not locate scripts/publish.ps1 from test base directory.");
    }

    private void CreateJunction(string linkPath, string targetPath)
    {
        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(linkPath);
        start.ArgumentList.Add(targetPath);

        using var proc = Process.Start(start)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(10_000), "mklink /J timed out");
        Assert.True(proc.ExitCode == 0, $"mklink /J failed ({proc.ExitCode}): {stdout} {stderr}");
        createdJunctions.Add(linkPath);
    }

    private static (int ExitCode, string Stdout, string Stderr) RunPwsh(params string[] args)
    {
        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var proc = Process.Start(start)!;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        Assert.True(proc.WaitForExit(30_000), "pwsh process timed out");
        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    [Fact]
    public void PublishScriptRefusesRuntimesJunctionOutsideOutputDir()
    {
        if (!OperatingSystem.IsWindows()) return;

        var publishDir = Directory.CreateDirectory(Path.Combine(root.FullName, "publish")).FullName;
        var externalTarget = Directory.CreateDirectory(Path.Combine(root.FullName, "junction-target")).FullName;
        var externalLinuxDir = Directory.CreateDirectory(Path.Combine(externalTarget, "linux-x64")).FullName;
        var marker = Path.Combine(externalLinuxDir, "outside-publish-marker.txt");
        File.WriteAllText(marker, "must-not-be-deleted");

        CreateJunction(Path.Combine(publishDir, "runtimes"), externalTarget);

        var (exitCode, stdout, stderr) = RunPwsh("-File", ResolvePublishScript(), "-OutputDir", publishDir);

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(marker), $"External marker was deleted! stdout={stdout} stderr={stderr}");
        Assert.Contains("reparse", stderr + stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PublishScriptRefusesChildRuntimeJunctionOutsideOutputDir()
    {
        if (!OperatingSystem.IsWindows()) return;

        var publishDir = Directory.CreateDirectory(Path.Combine(root.FullName, "publish-child")).FullName;
        var runtimesDir = Directory.CreateDirectory(Path.Combine(publishDir, "runtimes")).FullName;
        var externalTarget = Directory.CreateDirectory(Path.Combine(root.FullName, "child-target")).FullName;
        var marker = Path.Combine(externalTarget, "outside-marker.txt");
        File.WriteAllText(marker, "keep");

        CreateJunction(Path.Combine(runtimesDir, "linux-x64"), externalTarget);

        var (exitCode, stdout, stderr) = RunPwsh("-File", ResolvePublishScript(), "-OutputDir", publishDir);

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(marker), $"External marker was deleted! stdout={stdout} stderr={stderr}");
        Assert.Contains("reparse", stderr + stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PublishScriptRefusesNestedJunctionInsideStaleRuntimeDir()
    {
        if (!OperatingSystem.IsWindows()) return;

        var publishDir = Directory.CreateDirectory(Path.Combine(root.FullName, "publish-nested")).FullName;
        var staleLinuxDir = Directory.CreateDirectory(Path.Combine(publishDir, "runtimes", "linux-x64")).FullName;
        var externalTarget = Directory.CreateDirectory(Path.Combine(root.FullName, "nested-target")).FullName;
        var marker = Path.Combine(externalTarget, "outside-marker.txt");
        File.WriteAllText(marker, "keep");

        CreateJunction(Path.Combine(staleLinuxDir, "native"), externalTarget);

        var (exitCode, stdout, stderr) = RunPwsh("-File", ResolvePublishScript(), "-OutputDir", publishDir);

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(marker), $"External marker was deleted! stdout={stdout} stderr={stderr}");
        Assert.Contains("reparse", stderr + stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PublishScriptRefusesOutputDirJunction()
    {
        if (!OperatingSystem.IsWindows()) return;

        var externalTarget = Directory.CreateDirectory(Path.Combine(root.FullName, "output-target")).FullName;
        var externalLinuxDir = Directory.CreateDirectory(Path.Combine(externalTarget, "runtimes", "linux-x64")).FullName;
        var marker = Path.Combine(externalLinuxDir, "outside-marker.txt");
        File.WriteAllText(marker, "keep");

        var junctionOutput = Path.Combine(root.FullName, "publish-link");
        CreateJunction(junctionOutput, externalTarget);

        var (exitCode, stdout, stderr) = RunPwsh("-File", ResolvePublishScript(), "-OutputDir", junctionOutput);

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(marker), $"External marker was deleted! stdout={stdout} stderr={stderr}");
        Assert.Contains("reparse", stderr + stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PublishScriptRefusesAncestorJunctionInOutputDir()
    {
        if (!OperatingSystem.IsWindows()) return;

        var stagingDir = Directory.CreateDirectory(Path.Combine(root.FullName, "staging")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(root.FullName, "outside")).FullName;
        var outsidePublishDir = Directory.CreateDirectory(Path.Combine(outsideDir, "publish")).FullName;
        var outsideLinuxDir = Directory.CreateDirectory(Path.Combine(outsidePublishDir, "runtimes", "linux-x64")).FullName;
        var marker = Path.Combine(outsideLinuxDir, "keep.txt");
        File.WriteAllText(marker, "keep");

        var aliasJunction = Path.Combine(stagingDir, "alias");
        CreateJunction(aliasJunction, outsideDir);

        var outputViaAncestorJunction = Path.Combine(aliasJunction, "publish");

        var (exitCode, stdout, stderr) = RunPwsh("-File", ResolvePublishScript(), "-OutputDir", outputViaAncestorJunction);

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(marker), $"External marker was deleted! stdout={stdout} stderr={stderr}");
        Assert.False(File.Exists(Path.Combine(outsidePublishDir, "FocusTodo.Desktop.exe")), "Must not publish artifacts through ancestor junction.");
        Assert.False(File.Exists(Path.Combine(outsidePublishDir, "focus-todo.exe")), "Must not publish CLI through ancestor junction.");
        Assert.Contains("reparse", stderr + stdout, StringComparison.OrdinalIgnoreCase);

        // Also verify direct cleanup entrypoint rejects the ancestor junction path.
        var escapedScript = ResolvePublishScript().Replace("'", "''");
        var escapedOutput = outputViaAncestorJunction.Replace("'", "''");
        var (cleanExit, cleanOut, cleanErr) = RunPwsh("-Command", $". '{escapedScript}'; Remove-StalePublishRuntimes -Destination '{escapedOutput}'");

        Assert.NotEqual(0, cleanExit);
        Assert.True(File.Exists(marker), $"External marker was deleted by Remove-StalePublishRuntimes! stdout={cleanOut} stderr={cleanErr}");
        Assert.Contains("reparse", cleanErr + cleanOut, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PublishScriptSafelyDeletesNormalNonWinX64RuntimesAndRemovesEmptyRuntimesDir()
    {
        var script = ResolvePublishScript();

        // Case 1: keep win-x64, remove linux-x64 and osx-arm64.
        var publishDir = Directory.CreateDirectory(Path.Combine(root.FullName, "publish-normal")).FullName;
        var winFile = Path.Combine(publishDir, "runtimes", "win-x64", "native", "keep.dll");
        var linuxFile = Path.Combine(publishDir, "runtimes", "linux-x64", "native", "stale.so");
        var osxFile = Path.Combine(publishDir, "runtimes", "osx-arm64", "native", "stale.dylib");
        Directory.CreateDirectory(Path.GetDirectoryName(winFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(linuxFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(osxFile)!);
        File.WriteAllText(winFile, "win");
        File.WriteAllText(linuxFile, "linux");
        File.WriteAllText(osxFile, "osx");

        var escapedScript = script.Replace("'", "''");
        var escapedDir = publishDir.Replace("'", "''");
        var (exit1, stdout1, stderr1) = RunPwsh("-Command", $". '{escapedScript}'; Remove-StalePublishRuntimes -Destination '{escapedDir}'");

        Assert.True(exit1 == 0, $"Expected cleanup to succeed: stdout={stdout1} stderr={stderr1}");
        Assert.True(File.Exists(winFile), "win-x64 file should be preserved.");
        Assert.False(Directory.Exists(Path.Combine(publishDir, "runtimes", "linux-x64")));
        Assert.False(Directory.Exists(Path.Combine(publishDir, "runtimes", "osx-arm64")));

        // Case 2: when only non-win-x64 runtimes exist, remove them and the empty runtimes folder.
        var emptyCaseDir = Directory.CreateDirectory(Path.Combine(root.FullName, "publish-empty-rt")).FullName;
        var onlyLinux = Path.Combine(emptyCaseDir, "runtimes", "linux-x64", "stale.so");
        Directory.CreateDirectory(Path.GetDirectoryName(onlyLinux)!);
        File.WriteAllText(onlyLinux, "linux");

        var escapedEmpty = emptyCaseDir.Replace("'", "''");
        var (exit2, stdout2, stderr2) = RunPwsh("-Command", $". '{escapedScript}'; Remove-StalePublishRuntimes -Destination '{escapedEmpty}'");

        Assert.True(exit2 == 0, $"Expected empty-runtimes cleanup to succeed: stdout={stdout2} stderr={stderr2}");
        Assert.False(Directory.Exists(Path.Combine(emptyCaseDir, "runtimes")));
    }

    [Fact]
    public void PublishScriptRemovesStaleUrsaAndLucideDllsWhilePreservingSemiAndSharedDlls()
    {
        var script = ResolvePublishScript();
        var publishDir = Directory.CreateDirectory(Path.Combine(root.FullName, "publish-stale-deps")).FullName;

        string[] stale =
        [
            "Lucide.Avalonia.dll",
            "Ursa.dll",
            "Ursa.Themes.Semi.dll",
            "Irihi.Avalonia.Shared.Contracts.dll"
        ];
        string[] keep =
        [
            "Semi.Avalonia.dll",
            "Irihi.Avalonia.Shared.dll",
            "FocusTodo.Core.dll"
        ];

        foreach (var name in stale.Concat(keep))
            File.WriteAllText(Path.Combine(publishDir, name), name);

        var escapedScript = script.Replace("'", "''");
        var escapedDir = publishDir.Replace("'", "''");
        var (exit, stdout, stderr) = RunPwsh("-Command", $". '{escapedScript}'; Remove-StalePublishArtifacts -Destination '{escapedDir}'");

        Assert.True(exit == 0, $"Expected stale artifact cleanup to succeed: stdout={stdout} stderr={stderr}");
        foreach (var name in stale)
            Assert.False(File.Exists(Path.Combine(publishDir, name)), $"Expected stale {name} to be removed.");
        foreach (var name in keep)
            Assert.True(File.Exists(Path.Combine(publishDir, name)), $"Expected {name} to be preserved.");
    }
}
