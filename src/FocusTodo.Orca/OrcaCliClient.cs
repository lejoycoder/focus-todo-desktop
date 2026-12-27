using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace FocusTodo.Orca;

public interface IProcessRunner
{
    Task<string> RunAsync(ProcessStartInfo info, CancellationToken token);
}

public sealed class ProcessRunner : IProcessRunner
{
    private static async Task<string> ReadAsync(Stream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (await stream.ReadAsync(chunk, token) is int count && count > 0)
        {
            if (buffer.Length + count > 16 * 1024 * 1024) throw new OrcaException("Orca 输出超过 16 MB");
            buffer.Write(chunk, 0, count);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public async Task<string> RunAsync(ProcessStartInfo info, CancellationToken token)
    {
        using var process = Process.Start(info) ?? throw new OrcaException("无法启动 Orca CLI");
        try
        {
            var stdout = ReadAsync(process.StandardOutput.BaseStream, token);
            var stderr = ReadAsync(process.StandardError.BaseStream, token);
            // Fail immediately on overflow even if the other pipe is still open.
            var first = await Task.WhenAny(stdout, stderr);
            await first;
            await Task.WhenAll(stdout, stderr);
            await process.WaitForExitAsync(token);
            if (string.IsNullOrWhiteSpace(await stdout)) throw new OrcaException("Orca 无响应，请检查是否运行 " + await stderr);
            return await stdout;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                await process.WaitForExitAsync();
            }
        }
    }
}

public sealed class OrcaException(string message) : Exception(message);

public sealed class OrcaCliClient(IProcessRunner runner, TimeProvider? clock = null)
{
    internal CancellationToken Stopping { get; private init; }
    public OrcaCliClient WithCancellation(CancellationToken token) => new(runner, clock) { Stopping = token };

    public Task<JsonNode?> CallAsync(params string[] args) => Task.Run(async () =>
    {
        var seconds = args switch
        {
            ["bot", "item", "show", ..] => 6,
            ["bot", "list", ..] or ["bot", "chats", "--bot", ..] or ["bot", "item", "list", ..] => 8,
            _ => 20
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds), clock ?? TimeProvider.System);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Stopping, timeout.Token);
        // Give the runner time to release file handles, even when shutdown interrupts a send.
        using var grace = Stopping.Register(() => timeout.CancelAfter(TimeSpan.FromSeconds(1)));
        try
        {
            var info = new ProcessStartInfo("orca")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (OperatingSystem.IsWindows())
            {
                void Fill(string key, Environment.SpecialFolder folder)
                {
                    if (!info.Environment.TryGetValue(key, out var path) || string.IsNullOrWhiteSpace(path))
                        info.Environment[key] = Environment.GetFolderPath(folder);
                }
                Fill("APPDATA", Environment.SpecialFolder.ApplicationData);
                Fill("LOCALAPPDATA", Environment.SpecialFolder.LocalApplicationData);
                var exe = Path.Combine(info.Environment["LOCALAPPDATA"]!, @"Programs\orca\resources\bin\orca.exe");
                if (File.Exists(exe)) info.FileName = exe;
            }
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.ArgumentList.Add("--json");
            linked.Token.ThrowIfCancellationRequested();
            var result = JsonNode.Parse(await runner.RunAsync(info, linked.Token).WaitAsync(timeout.Token)) as JsonObject;
            Stopping.ThrowIfCancellationRequested();
            if (result?["ok"].Flag() == true) return result["result"];
            var error = result?["error"] as JsonObject;
            throw new OrcaException($"{error?["code"]} {error?["message"] ?? "Orca CLI 调用失败"}".Trim());
        }
        catch (OperationCanceledException) when (Stopping.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new OrcaException($"Orca 请求超时（{seconds} 秒）"); }
        catch (System.Text.Json.JsonException) { throw new OrcaException("Orca 返回的 JSON 无效"); }
        catch (OrcaException) { throw; }
        catch (Exception ex) { throw new OrcaException("无法连接 Orca，请确认已安装并运行。 " + ex.Message); }
    }, Stopping);
}
