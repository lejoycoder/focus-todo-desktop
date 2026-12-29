namespace FocusTodo.Desktop;

public enum ToastKind
{
    Normal,
    Undo,
    Error
}

public sealed class ToastDismissController(TimeProvider clock, Action? onDismiss = null)
{
    public const int NormalDurationMs = 3000;
    public const int UndoDurationMs = 5000;
    public const int ErrorDurationMs = 4000;

    private bool active;
    private bool hovered;
    private ToastKind kind;
    private TimeSpan remaining;
    private long resumeTimestamp;

    public bool IsActive => active;
    public bool IsHovered => hovered;
    public ToastKind Kind => kind;

    public TimeSpan Remaining
    {
        get
        {
            if (!active) return TimeSpan.Zero;
            if (hovered) return remaining;
            var elapsed = clock.GetElapsedTime(resumeTimestamp);
            if (elapsed <= TimeSpan.Zero) return remaining;
            var left = remaining - elapsed;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    public static TimeSpan DurationFor(ToastKind kind) => kind switch
    {
        ToastKind.Undo => TimeSpan.FromMilliseconds(UndoDurationMs),
        ToastKind.Error => TimeSpan.FromMilliseconds(ErrorDurationMs),
        _ => TimeSpan.FromMilliseconds(NormalDurationMs)
    };

    public void Show(ToastKind kind)
    {
        if (!active) hovered = false;
        this.kind = kind;
        remaining = DurationFor(kind);
        active = true;
        if (!hovered)
            resumeTimestamp = clock.GetTimestamp();
    }

    public void OnPointerEntered()
    {
        if (!active || hovered) return;
        var elapsed = clock.GetElapsedTime(resumeTimestamp);
        if (elapsed > TimeSpan.Zero)
            remaining = remaining > elapsed ? remaining - elapsed : TimeSpan.Zero;
        hovered = true;
    }

    public void OnPointerExited()
    {
        if (!active || !hovered) return;
        hovered = false;
        resumeTimestamp = clock.GetTimestamp();
    }

    public void Dismiss()
    {
        active = false;
        hovered = false;
        remaining = TimeSpan.Zero;
    }

    public bool Tick()
    {
        if (!active || hovered) return false;
        var elapsed = clock.GetElapsedTime(resumeTimestamp);
        if (elapsed < remaining) return false;

        active = false;
        hovered = false;
        remaining = TimeSpan.Zero;
        onDismiss?.Invoke();
        return true;
    }
}
