using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FocusTodo.Orca;

public interface IProcessRunner
{
    Task<string> RunAsync(ProcessStartInfo info, CancellationToken token);

    async Task<JsonDocument> RunJsonAsync(ProcessStartInfo info, CancellationToken token)
    {
        var output = await RunAsync(info, token);
        if (string.IsNullOrWhiteSpace(output))
            throw new OrcaException("Orca 无响应，请检查是否运行");
        try { return JsonDocument.Parse(output); }
        catch (JsonException) { throw new OrcaException("Orca 返回的 JSON 无效"); }
    }
}

public sealed class ProcessRunner : IProcessRunner
{
    private const int MaxOutputBytes = 16 * 1024 * 1024;
    private const int MaxStderrChars = 64 * 1024;

    private sealed class BoundedUtf8Stream(Stream inner, int maxBytes) : Stream
    {
        private long totalBytes;
        public bool HasNonWhitespace { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private void Track(ReadOnlySpan<byte> span)
        {
            totalBytes += span.Length;
            if (totalBytes > maxBytes) throw new OrcaException("Orca 输出超过 16 MB");
            if (HasNonWhitespace) return;
            foreach (var b in span)
            {
                if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                {
                    HasNonWhitespace = true;
                    break;
                }
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            if (read > 0) Track(buffer.AsSpan(offset, read));
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            if (read > 0) Track(buffer[..read]);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken);
            if (read > 0) Track(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private static async Task<string> ReadTextAsync(Stream stream, int maxBytes, int maxChars, CancellationToken token)
    {
        using var bounded = new BoundedUtf8Stream(stream, maxBytes);
        using var reader = new StreamReader(bounded, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        var builder = new StringBuilder();
        var chunk = new char[4096];
        while (await reader.ReadAsync(chunk.AsMemory(), token) is int count && count > 0)
        {
            if (builder.Length < maxChars)
                builder.Append(chunk, 0, Math.Min(count, maxChars - builder.Length));
        }
        return builder.ToString();
    }

    private static async Task<JsonDocument?> ParseStdoutAsync(
        BoundedUtf8Stream stdoutStream, CancellationToken token)
    {
        try
        {
            return await JsonDocument.ParseAsync(stdoutStream, cancellationToken: token);
        }
        catch (JsonException)
        {
            // Drain any remaining stdout within the cap so the child process does not block on a full pipe.
            var discard = new byte[4096];
            while (await stdoutStream.ReadAsync(discard.AsMemory(), token) > 0) { }
            return null;
        }
    }

    public async Task<string> RunAsync(ProcessStartInfo info, CancellationToken token)
    {
        using var process = Process.Start(info) ?? throw new OrcaException("无法启动 Orca CLI");
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<string>? stdout = null;
        Task<string>? stderr = null;
        try
        {
            stdout = ReadTextAsync(process.StandardOutput.BaseStream, MaxOutputBytes, MaxOutputBytes, readCts.Token);
            stderr = ReadTextAsync(process.StandardError.BaseStream, MaxOutputBytes, MaxStderrChars, readCts.Token);
            // Fail immediately on overflow even if the other pipe is still open.
            var first = await Task.WhenAny(stdout, stderr);
            await first;
            await Task.WhenAll(stdout, stderr);
            await process.WaitForExitAsync(token);
            var output = await stdout;
            if (string.IsNullOrWhiteSpace(output)) throw new OrcaException("Orca 无响应，请检查是否运行 " + await stderr);
            return output;
        }
        finally
        {
            readCts.Cancel();
            if (!process.HasExited)
            {
                process.Kill(true);
                await process.WaitForExitAsync();
            }
            if (stdout != null)
            {
                try { await stdout; }
                catch { /* Observe canceled/faulted read task before disposing process pipes. */ }
            }
            if (stderr != null)
            {
                try { await stderr; }
                catch { /* Observe canceled/faulted read task before disposing process pipes. */ }
            }
        }
    }

    public async Task<JsonDocument> RunJsonAsync(ProcessStartInfo info, CancellationToken token)
    {
        using var process = Process.Start(info) ?? throw new OrcaException("无法启动 Orca CLI");
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var stdoutStream = new BoundedUtf8Stream(process.StandardOutput.BaseStream, MaxOutputBytes);
        Task<JsonDocument?>? stdoutTask = null;
        Task<string>? stderrTask = null;
        JsonDocument? doc = null;
        bool transferred = false;
        try
        {
            stdoutTask = ParseStdoutAsync(stdoutStream, readCts.Token);
            stderrTask = ReadTextAsync(process.StandardError.BaseStream, MaxOutputBytes, MaxStderrChars, readCts.Token);
            // Fail immediately on overflow or cancellation even if the other pipe is still open.
            var first = await Task.WhenAny(stdoutTask, stderrTask);
            await first;
            doc = await stdoutTask;
            var err = (await stderrTask).Trim();
            await process.WaitForExitAsync(token);
            var exitCode = process.ExitCode;

            if (doc == null)
            {
                var suffix = err.Length > 0 ? " " + err : "";
                if (!stdoutStream.HasNonWhitespace)
                {
                    throw new OrcaException(exitCode != 0
                        ? $"Orca 无响应（退出码 {exitCode}），请检查是否运行{suffix}"
                        : $"Orca 无响应，请检查是否运行{suffix}");
                }
                throw new OrcaException(exitCode != 0
                    ? $"Orca 返回的 JSON 无效（退出码 {exitCode}）{suffix}"
                    : "Orca 返回的 JSON 无效");
            }

            if (exitCode != 0)
            {
                bool structuredError = doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("ok", out var okProp) &&
                    okProp.ValueKind == JsonValueKind.False;
                if (!structuredError)
                {
                    var suffix = err.Length > 0 ? " " + err : "";
                    throw new OrcaException($"Orca CLI 退出异常（退出码 {exitCode}）{suffix}");
                }
            }

            transferred = true;
            return doc;
        }
        finally
        {
            if (!transferred)
                readCts.Cancel();
            if (!process.HasExited)
            {
                process.Kill(true);
                await process.WaitForExitAsync();
            }
            if (stdoutTask != null)
            {
                try
                {
                    var lingeringDoc = await stdoutTask;
                    if (!transferred) lingeringDoc?.Dispose();
                }
                catch { /* Observe canceled/faulted read task before disposing stdoutStream. */ }
            }
            if (!transferred)
                doc?.Dispose();
            if (stderrTask != null)
            {
                try { await stderrTask; }
                catch { /* Observe canceled/faulted read task before disposing process pipes. */ }
            }
        }
    }
}

public sealed class OrcaException(string message) : Exception(message);

public sealed class OrcaCliClient(IProcessRunner runner, TimeProvider? clock = null)
{
    internal CancellationToken Stopping { get; private init; }
    public OrcaCliClient WithCancellation(CancellationToken token) => new(runner, clock) { Stopping = token };

    private static JsonNode? ToJsonNode(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => null,
        JsonValueKind.Object => JsonObject.Create(element.Clone()),
        JsonValueKind.Array => JsonArray.Create(element.Clone()),
        _ => JsonValue.Create(element.Clone())
    };

    public Task<JsonNode?> CallAsync(params string[] args) => CallAsync(ToJsonNode, args);

    public Task<T> CallAsync<T>(Func<JsonElement, T> map, params string[] args) => Task.Run(async () =>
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
            using var doc = await runner.RunJsonAsync(info, linked.Token).WaitAsync(timeout.Token);
            Stopping.ThrowIfCancellationRequested();
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.Prop("ok").Flag())
                return map(root.Prop("result"));
            var error = root.Prop("error");
            throw new OrcaException($"{error.Prop("code").Word()} {error.Prop("message").Word() ?? "Orca CLI 调用失败"}".Trim());
        }
        catch (OperationCanceledException) when (Stopping.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new OrcaException($"Orca 请求超时（{seconds} 秒）"); }
        catch (JsonException) { throw new OrcaException("Orca 返回的 JSON 无效"); }
        catch (OrcaException) { throw; }
        catch (Exception ex) { throw new OrcaException("无法连接 Orca，请确认已安装并运行。 " + ex.Message); }
    }, Stopping);
}
