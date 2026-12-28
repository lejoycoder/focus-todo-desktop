namespace FocusTodo.Desktop;

public sealed class OrcaSyncScheduler(
    TimeProvider clock,
    Func<bool> isVisible,
    Func<bool> remindersEnabled,
    Func<Task> triggerSync) : IDisposable
{
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan HiddenReminderInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ActivationDedupeWindow = TimeSpan.FromSeconds(2);

    private readonly object gate = new();
    private ITimer? timer;
    private bool started;
    private bool disposed;
    private bool wasVisible;
    private bool wasReminders;
    private Task? activeTask;
    private DateTimeOffset lastTriggerUtc = DateTimeOffset.MinValue;

    private bool IsInFlightLocked => activeTask is { IsCompleted: false };

    public void Start()
    {
        bool triggerNow;
        lock (gate)
        {
            if (disposed || started) return;
            started = true;
            wasVisible = isVisible();
            wasReminders = remindersEnabled();
            triggerNow = wasVisible || wasReminders;
            if (!triggerNow) ArmTimerLocked(wasVisible, wasReminders);
        }
        if (triggerNow) TryTriggerSync();
    }

    public void NotifyStateChanged()
    {
        bool triggerNow = false;
        lock (gate)
        {
            if (disposed || !started) return;
            bool nowVisible = isVisible();
            bool nowReminders = remindersEnabled();
            bool wokeUp = !wasVisible && nowVisible;
            bool becameHidden = wasVisible && !nowVisible;
            bool remindersChanged = wasReminders != nowReminders;
            wasVisible = nowVisible;
            wasReminders = nowReminders;

            if (wokeUp)
            {
                CancelTimerLocked();
                triggerNow = true;
            }
            else if (becameHidden || (!nowVisible && remindersChanged))
            {
                if (!IsInFlightLocked) ArmTimerLocked(visible: false, nowReminders);
                else CancelTimerLocked();
            }
        }
        if (triggerNow) TryTriggerSync();
    }

    public void NotifyActivated()
    {
        lock (gate)
        {
            if (disposed || !started || !isVisible() || IsInFlightLocked) return;
            if (lastTriggerUtc != DateTimeOffset.MinValue &&
                clock.GetUtcNow() - lastTriggerUtc < ActivationDedupeWindow)
                return;
        }
        TryTriggerSync();
    }

    private void CancelTimerLocked()
    {
        timer?.Dispose();
        timer = null;
    }

    private void ArmTimerLocked(bool visible, bool reminders)
    {
        CancelTimerLocked();
        if (disposed) return;
        TimeSpan? interval = visible
            ? ActiveInterval
            : reminders ? HiddenReminderInterval : null;
        if (interval is not { } period) return;

        ITimer? created = null;
        created = clock.CreateTimer(_ => OnTick(created!), null, period, Timeout.InfiniteTimeSpan);
        timer = created;
    }

    private void OnTick(ITimer source)
    {
        lock (gate)
        {
            if (disposed || !ReferenceEquals(timer, source)) return;
            CancelTimerLocked();
            bool nowVisible = isVisible();
            bool nowReminders = remindersEnabled();
            wasVisible = nowVisible;
            wasReminders = nowReminders;
            if (!nowVisible && !nowReminders) return;
        }
        TryTriggerSync();
    }

    private void TryTriggerSync()
    {
        TaskCompletionSource placeholder;
        lock (gate)
        {
            if (disposed || IsInFlightLocked) return;
            CancelTimerLocked();
            placeholder = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            activeTask = placeholder.Task;
            lastTriggerUtc = clock.GetUtcNow();
        }

        Task task;
        try
        {
            task = triggerSync();
        }
        catch
        {
            lock (gate)
            {
                if (ReferenceEquals(activeTask, placeholder.Task)) activeTask = null;
                ArmCurrentStateLocked();
            }
            placeholder.TrySetResult();
            throw;
        }

        bool completedNow;
        lock (gate)
        {
            completedNow = task.IsCompleted;
            if (ReferenceEquals(activeTask, placeholder.Task))
                activeTask = completedNow ? null : task;
            if (completedNow) ArmCurrentStateLocked();
        }
        placeholder.TrySetResult();

        if (!completedNow)
        {
            _ = task.ContinueWith(_ => OnSyncCompleted(task), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private void OnSyncCompleted(Task completed)
    {
        lock (gate)
        {
            if (disposed) return;
            if (ReferenceEquals(activeTask, completed)) activeTask = null;
            if (!IsInFlightLocked) ArmCurrentStateLocked();
        }
    }

    private void ArmCurrentStateLocked()
    {
        if (disposed) return;
        wasVisible = isVisible();
        wasReminders = remindersEnabled();
        ArmTimerLocked(wasVisible, wasReminders);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            CancelTimerLocked();
        }
    }
}
