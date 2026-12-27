using System.Threading.Channels;

namespace FocusTodo.Core;

public sealed class StoreFileWatcher : IAsyncDisposable
{
    private readonly FocusTodoStoreRepository repository;
    private readonly Action<FocusTodoStore> onChange;
    private readonly Action<Exception> onError;
    private readonly FileSystemWatcher watcher;
    private readonly Timer debounce;
    private readonly SemaphoreSlim refresh = new(1, 1);
    private readonly Channel<bool> pending = Channel.CreateBounded<bool>(1);
    private readonly Task loop;
    private volatile string signature;

    public StoreFileWatcher(FocusTodoStoreRepository repository, FocusTodoStore initial,
        Action<FocusTodoStore> onChange, Action<Exception> onError)
    {
        this.repository = repository;
        this.onChange = onChange;
        this.onError = onError;
        signature = StoreJson.Serialize(initial);
        var directory = repository.Paths.Directory;
        Directory.CreateDirectory(directory);
        watcher = new FileSystemWatcher(directory, "store.json");
        debounce = new Timer(_ => pending.Writer.TryWrite(true));
        watcher.Created += Schedule;
        watcher.Changed += Schedule;
        watcher.Deleted += Schedule;
        watcher.Renamed += Schedule;
        watcher.Error += (_, e) => { onError(e.GetException()); pending.Writer.TryWrite(true); };
        repository.Written += MarkWritten;
        watcher.EnableRaisingEvents = true;
        // The desktop lifetime joins this loop on the UI thread during shutdown.
        loop = Task.Run(RunAsync);
    }

    private void Schedule(object sender, FileSystemEventArgs args) => debounce.Change(80, Timeout.Infinite);
    private void MarkWritten(string value) => signature = value;

    private async Task RunAsync()
    {
        await foreach (var _ in pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { await RefreshAsync().ConfigureAwait(false); }
            catch (Exception e) { onError(e); }
        }
    }

    public async Task RefreshAsync()
    {
        await refresh.WaitAsync().ConfigureAwait(false);
        try
        {
            var store = await repository.ReadAsync().ConfigureAwait(false);
            var next = StoreJson.Serialize(store);
            if (next == signature) return;
            signature = next;
            onChange(store);
        }
        finally { refresh.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        watcher.Dispose();
        await debounce.DisposeAsync().ConfigureAwait(false);
        pending.Writer.TryComplete();
        await loop.ConfigureAwait(false);
        repository.Written -= MarkWritten;
    }
}
