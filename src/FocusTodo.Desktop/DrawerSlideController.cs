namespace FocusTodo.Desktop;

public enum DrawerSlidePhase
{
    Hidden,
    Expanding,
    Expanded,
    Collapsing
}

public readonly record struct DrawerSlideFrame(
    DrawerSlidePhase Phase,
    double Progress,
    double OffsetX,
    double Opacity,
    bool IsWindowVisible);

public sealed class DrawerSlideController(TimeProvider clock, Action? onCollapseCompleted = null)
{
    public const double ExpandDurationMs = 260.0;
    public const double CollapseDurationMs = 200.0;
    private const double ProgressEpsilon = 1e-6;

    private DrawerSlidePhase phase = DrawerSlidePhase.Hidden;
    private double startProgress;
    private double targetProgress;
    private double durationMs;
    private long startTimestamp;

    public DrawerSlidePhase Phase => phase;
    public double Progress { get; private set; }
    public bool IsAnimating => phase is DrawerSlidePhase.Expanding or DrawerSlidePhase.Collapsing;
    public bool IsWindowVisible => phase != DrawerSlidePhase.Hidden;

    public static double EaseOutCubic(double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        double inv = 1.0 - clamped;
        return 1.0 - inv * inv * inv;
    }

    public static double EaseInOutCubic(double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        if (clamped < 0.5)
            return 4.0 * clamped * clamped * clamped;
        double k = -2.0 * clamped + 2.0;
        return 1.0 - k * k * k * 0.5;
    }

    public static double ComputeOpacity(double progress)
    {
        double p = Math.Clamp(progress, 0.0, 1.0);
        return p * (2.0 - p);
    }

    public static double ComputeOffsetX(double drawerWidth, double progress)
    {
        double width = double.IsFinite(drawerWidth) && drawerWidth > 0 ? drawerWidth : 0.0;
        double p = Math.Clamp(progress, 0.0, 1.0);
        return width * (1.0 - p);
    }

    public void BeginExpand(bool prefersReducedMotion = false)
    {
        SampleCurrentProgress();
        if (prefersReducedMotion)
        {
            phase = DrawerSlidePhase.Expanded;
            Progress = 1.0;
            startProgress = 1.0;
            targetProgress = 1.0;
            durationMs = 0.0;
            return;
        }
        if (phase is DrawerSlidePhase.Expanded or DrawerSlidePhase.Expanding)
            return;

        double remaining = 1.0 - Progress;
        if (remaining <= ProgressEpsilon)
        {
            phase = DrawerSlidePhase.Expanded;
            Progress = 1.0;
            durationMs = 0.0;
            return;
        }

        startProgress = Progress;
        targetProgress = 1.0;
        durationMs = ExpandDurationMs * remaining;
        startTimestamp = clock.GetTimestamp();
        phase = DrawerSlidePhase.Expanding;
    }

    public void BeginCollapse(bool prefersReducedMotion = false)
    {
        SampleCurrentProgress();
        if (phase == DrawerSlidePhase.Hidden)
            return;
        if (prefersReducedMotion)
        {
            phase = DrawerSlidePhase.Hidden;
            Progress = 0.0;
            startProgress = 0.0;
            targetProgress = 0.0;
            durationMs = 0.0;
            onCollapseCompleted?.Invoke();
            return;
        }
        if (phase == DrawerSlidePhase.Collapsing)
            return;

        double remaining = Progress;
        if (remaining <= ProgressEpsilon)
        {
            phase = DrawerSlidePhase.Hidden;
            Progress = 0.0;
            durationMs = 0.0;
            onCollapseCompleted?.Invoke();
            return;
        }

        startProgress = Progress;
        targetProgress = 0.0;
        durationMs = CollapseDurationMs * remaining;
        startTimestamp = clock.GetTimestamp();
        phase = DrawerSlidePhase.Collapsing;
    }

    public void SnapTo(bool visible)
    {
        phase = visible ? DrawerSlidePhase.Expanded : DrawerSlidePhase.Hidden;
        Progress = visible ? 1.0 : 0.0;
        startProgress = Progress;
        targetProgress = Progress;
        durationMs = 0.0;
    }

    public bool Tick()
    {
        if (!IsAnimating) return false;

        double elapsedMs = Math.Max(0.0, clock.GetElapsedTime(startTimestamp).TotalMilliseconds);
        double u = durationMs <= 0.0 ? 1.0 : Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);
        double eased = phase == DrawerSlidePhase.Expanding ? EaseOutCubic(u) : EaseInOutCubic(u);
        Progress = Math.Clamp(startProgress + (targetProgress - startProgress) * eased, 0.0, 1.0);

        if (u >= 1.0)
        {
            bool finishedCollapse = phase == DrawerSlidePhase.Collapsing;
            phase = finishedCollapse ? DrawerSlidePhase.Hidden : DrawerSlidePhase.Expanded;
            Progress = targetProgress;
            durationMs = 0.0;
            if (finishedCollapse)
                onCollapseCompleted?.Invoke();
            return true;
        }
        return false;
    }

    public DrawerSlideFrame Evaluate(double drawerWidth)
    {
        double p = Progress;
        return new DrawerSlideFrame(
            phase,
            p,
            ComputeOffsetX(drawerWidth, p),
            ComputeOpacity(p),
            IsWindowVisible);
    }

    private void SampleCurrentProgress()
    {
        if (!IsAnimating) return;
        double elapsedMs = Math.Max(0.0, clock.GetElapsedTime(startTimestamp).TotalMilliseconds);
        double u = durationMs <= 0.0 ? 1.0 : Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);
        double eased = phase == DrawerSlidePhase.Expanding ? EaseOutCubic(u) : EaseInOutCubic(u);
        Progress = Math.Clamp(startProgress + (targetProgress - startProgress) * eased, 0.0, 1.0);
    }
}
