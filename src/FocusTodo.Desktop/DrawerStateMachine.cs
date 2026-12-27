namespace FocusTodo.Desktop;

public enum DrawerState { Collapsed, Expanded, Pinned, WideWindow }

public sealed class DrawerStateMachine(TimeProvider clock, Action<Action>? dispatch = null) : IDisposable
{
    private ITimer? timer;
    private bool outside, blocked;

    public void SetInteraction(bool editing, bool popup)
    {
        blocked = editing || popup;
        if (blocked) Cancel();
        else if (outside && State == DrawerState.Expanded) Leave();
    }
    public DrawerState State { get; private set; }

    public bool Pinned { get; private set; }
    private bool wide;
    public event Action? Changed;

    private void Transition(DrawerState next)
    {
        Cancel();
        if (State == next) return;
        State = next;
        Changed?.Invoke();
    }

    public void Show() => Transition(wide ? DrawerState.WideWindow :
        Pinned ? DrawerState.Pinned : DrawerState.Expanded);

    public void ToggleVisibility()
    {
        if (State == DrawerState.Collapsed) Show();
        else Transition(DrawerState.Collapsed);
    }

    public void TogglePin()
    {
        wide = false;
        Pinned = !Pinned;
        Show();
        if (outside && !Pinned) Leave();
    }

    public void ToggleWide()
    {
        wide = !wide;
        Show();
    }

    public void Enter()
    {
        Cancel();
        outside = false;
        if (State == DrawerState.Collapsed) Show();
    }

    public void Leave()
    {
        Cancel();
        outside = true;
        if (blocked || State != DrawerState.Expanded) return;
        ITimer? pending = null;
        pending = clock.CreateTimer(_ =>
        {
            void Collapse()
            {
                if (timer == pending) Transition(DrawerState.Collapsed);
            }
            if (dispatch == null) Collapse();
            else dispatch(Collapse);
        }, null, TimeSpan.FromMilliseconds(350), Timeout.InfiniteTimeSpan);
        timer = pending;
    }

    private void Cancel()
    {
        timer?.Dispose();
        timer = null;
    }

    public void Dispose() => Cancel();
}
