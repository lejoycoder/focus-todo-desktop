using System.Runtime;
using System.Runtime.InteropServices;

namespace FocusTodo.Desktop;

public sealed class HiddenMemoryTrimmer(
    TimeProvider clock,
    Action? trimAction = null,
    TimeSpan? debounceDelay = null,
    Action<Action>? scheduleBackground = null) : IDisposable
{
    public static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromSeconds(8);

    private readonly object gate = new();
    private readonly TimeSpan delay = debounceDelay ?? DefaultDebounceDelay;
    private readonly Action trim = trimAction ?? TrimCurrentProcessMemory;
    private readonly Action<Action> runBackground = scheduleBackground ?? (work => _ = Task.Run(work));
    private ITimer? pendingTimer;
    private bool hidden;
    private bool disposed;
    private int trimming;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(
        nint hProcess,
        nint dwMinimumWorkingSetSize,
        nint dwMaximumWorkingSetSize);

    public static void TrimCurrentProcessMemory()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (OperatingSystem.IsWindows())
                SetProcessWorkingSetSize(GetCurrentProcess(), (nint)(-1), (nint)(-1));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
        }
    }

    public void NotifyHidden()
    {
        lock (gate)
        {
            if (disposed) return;
            hidden = true;
            CancelPendingLocked();
            ITimer? created = null;
            created = clock.CreateTimer(_ => OnTimerElapsed(created!), null, delay, Timeout.InfiniteTimeSpan);
            pendingTimer = created;
        }
    }

    public void NotifyVisible()
    {
        lock (gate)
        {
            hidden = false;
            CancelPendingLocked();
        }
    }

    private void OnTimerElapsed(ITimer source)
    {
        lock (gate)
        {
            if (disposed || !hidden || !ReferenceEquals(pendingTimer, source)) return;
            CancelPendingLocked();
        }

        if (Interlocked.CompareExchange(ref trimming, 1, 0) != 0) return;

        try
        {
            runBackground(() =>
            {
                try
                {
                    bool stillHidden;
                    lock (gate) stillHidden = !disposed && hidden;
                    if (!stillHidden) return;
                    trim();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.WriteLine(ex);
                }
                finally
                {
                    Volatile.Write(ref trimming, 0);
                }
            });
        }
        catch (Exception ex)
        {
            Volatile.Write(ref trimming, 0);
            System.Diagnostics.Trace.WriteLine(ex);
        }
    }

    private void CancelPendingLocked()
    {
        pendingTimer?.Dispose();
        pendingTimer = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            hidden = false;
            CancelPendingLocked();
        }
    }
}
