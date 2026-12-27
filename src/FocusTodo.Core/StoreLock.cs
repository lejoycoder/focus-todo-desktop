using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace FocusTodo.Core;

/// <summary>Shared lease protocol used by the Orca worker and Node CLI.</summary>
public sealed class StoreLock : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string file;
    private readonly SemaphoreSlim gate;
    private readonly string token = $"{Environment.ProcessId}:{Guid.NewGuid():N}";
    private readonly TimeProvider clock;
    private ITimer? renewal;
    private string Guard => file + ".takeover";

    private StoreLock(StorePaths paths, TimeProvider clock)
    {
        file = Path.GetFullPath(paths.LockFile);
        gate = Gates.GetOrAdd(file, _ => new SemaphoreSlim(1, 1));
        this.clock = clock;
    }

    public static async Task<StoreLock> AcquireAsync(StorePaths paths, TimeProvider? clock = null,
        CancellationToken token = default)
    {
        var lease = new StoreLock(paths, clock ?? TimeProvider.System);
        await lease.gate.WaitAsync(token);
        try
        {
            Directory.CreateDirectory(paths.Directory);
            var timer = Stopwatch.StartNew();
            while (!lease.TryCreate())
            {
                if (timer.ElapsedMilliseconds >= 10_000)
                    throw new TimeoutException($"Timed out waiting for {lease.file}");
                await Task.Delay(Random.Shared.Next(10, 35), token);
            }
            var period = TimeSpan.FromMilliseconds(1250);
            lease.renewal = lease.clock.CreateTimer(_ => lease.Renew(), null, period, period);
            return lease;
        }
        catch
        {
            lease.gate.Release();
            throw;
        }
    }

    private static bool Contention(Exception e) =>
        e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xffff) is 17 or 32 or 33 or 80 or 183;

    private bool TryCreate()
    {
        FileStream stream;
        try { stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
        catch (Exception e) when (Contention(e))
        {
            try
            {
                var observed = File.GetLastWriteTimeUtc(file);
                if (Age(observed) >= 5000)
                {
                    var raw = File.ReadAllText(file);
                    Guarded(() =>
                    {
                        if (File.ReadAllText(file) == raw && File.GetLastWriteTimeUtc(file) == observed
                            && Age(observed) >= 5000) File.Delete(file);
                    });
                }
            }
            catch (Exception race) when (race is FileNotFoundException || Contention(race)) { }
            return false;
        }
        try
        {
            using (stream) stream.Write(Encoding.UTF8.GetBytes(token + "\n"));
            return true;
        }
        catch
        {
            File.Delete(file);
            throw;
        }
    }

    private double Age(DateTime timestamp) => (clock.GetUtcNow().UtcDateTime - timestamp).TotalMilliseconds;

    private bool Guarded(Action action)
    {
        try { File.Open(Guard, FileMode.CreateNew, FileAccess.Write, FileShare.Read).Dispose(); }
        catch (Exception e) when (Contention(e))
        {
            var info = new FileInfo(Guard);
            if (info.Exists && Age(info.LastWriteTimeUtc) >= 30_000) File.Delete(Guard);
            return false;
        }
        try { action(); }
        finally { File.Delete(Guard); }
        return true;
    }

    private bool OwnsFile() => File.ReadAllText(file).Trim() == token;

    private void Renew()
    {
        try
        {
            if (OwnsFile()) File.SetLastWriteTimeUtc(file, clock.GetUtcNow().UtcDateTime);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        var timer = Interlocked.Exchange(ref renewal, null);
        if (timer == null) return;
        try
        {
            await timer.DisposeAsync();
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 10_000)
            {
                try
                {
                    if (Guarded(() => { if (OwnsFile()) File.Delete(file); })) return;
                }
                catch (FileNotFoundException) { return; }
                catch (Exception e) when (Contention(e)) { }
                await Task.Delay(Random.Shared.Next(10, 35));
            }
        }
        finally { gate.Release(); }
    }
}
