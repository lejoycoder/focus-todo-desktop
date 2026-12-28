using System.Security.Cryptography;
using System.Text;

namespace FocusTodo.Desktop.Platform;

public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle wakeEvent;
    private readonly RegisteredWaitHandle waitRegistration;
    private int disposed;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle wakeEvent, Action onWake)
    {
        this.mutex = mutex;
        this.wakeEvent = wakeEvent;
        waitRegistration = ThreadPool.RegisterWaitForSingleObject(
            wakeEvent,
            (_, timedOut) =>
            {
                if (!timedOut && Volatile.Read(ref disposed) == 0) onWake();
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public static SingleInstanceGuard? TryAcquire(string dataDirectory, Action onWake)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var normalized = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        var mutexName = $"Local\\FocusTodoDesktop_{hash}_Mutex";
        var eventName = $"Local\\FocusTodoDesktop_{hash}_Wake";

        var mutex = new Mutex(initiallyOwned: true, mutexName, out var created);
        if (!created)
        {
            mutex.Dispose();
            try
            {
                using var existing = EventWaitHandle.OpenExisting(eventName);
                existing.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        var wake = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        return new SingleInstanceGuard(mutex, wake, onWake);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        waitRegistration.Unregister(null);
        wakeEvent.Dispose();
        try { mutex.ReleaseMutex(); }
        catch (ApplicationException) { }
        mutex.Dispose();
    }
}

public sealed class WakeSignalBuffer
{
    private readonly object gate = new();
    private Action? handler;
    private bool pending;

    public void Signal()
    {
        Action? target;
        lock (gate)
        {
            target = handler;
            if (target == null)
            {
                pending = true;
                return;
            }
        }
        target();
    }

    public void Bind(Action onWake)
    {
        bool replay;
        lock (gate)
        {
            handler = onWake;
            replay = pending;
            pending = false;
        }
        if (replay) onWake();
    }
}
