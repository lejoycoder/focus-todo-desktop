namespace FocusTodo.Desktop;

public readonly record struct TodoEnterFrame(
    double ExpandProgress,
    double OffsetY,
    double Opacity,
    double GlowOpacity,
    bool IsCompleted)
{
    public static readonly TodoEnterFrame Completed = new(1.0, 0.0, 1.0, 0.0, true);
}

public sealed class TodoEnterAnimationCoordinator(TimeProvider clock)
{
    public const double RevealDurationMs = 280.0;
    public const double GlowPeakMs = 120.0;
    public const double TotalDurationMs = 680.0;
    public const double InitialOffsetY = -8.0;

    private readonly Dictionary<string, long> startTimestamps = new(StringComparer.Ordinal);

    public bool HasActive => startTimestamps.Count > 0;
    public int ActiveCount => startTimestamps.Count;
    public IReadOnlyCollection<string> ActiveIds => startTimestamps.Keys;

    public static TodoEnterFrame Evaluate(double elapsedMs)
    {
        if (elapsedMs < 0.0) elapsedMs = 0.0;
        if (elapsedMs >= TotalDurationMs) return TodoEnterFrame.Completed;

        double revealU = Math.Clamp(elapsedMs / RevealDurationMs, 0.0, 1.0);
        double inv = 1.0 - revealU;
        double easeOut = 1.0 - inv * inv * inv;

        double expandProgress = easeOut;
        double offsetY = InitialOffsetY * (1.0 - easeOut);
        double opacity = easeOut;

        double glowOpacity;
        if (elapsedMs <= GlowPeakMs)
        {
            double rise = elapsedMs / GlowPeakMs;
            double riseInv = 1.0 - rise;
            glowOpacity = 1.0 - riseInv * riseInv;
        }
        else
        {
            double decay = Math.Clamp((elapsedMs - GlowPeakMs) / (TotalDurationMs - GlowPeakMs), 0.0, 1.0);
            glowOpacity = 1.0 - decay * decay * (3.0 - 2.0 * decay);
        }

        return new TodoEnterFrame(expandProgress, offsetY, opacity, glowOpacity, IsCompleted: false);
    }

    public void Start(string todoId)
    {
        if (string.IsNullOrWhiteSpace(todoId)) return;
        startTimestamps[todoId] = clock.GetTimestamp();
    }

    public bool Cancel(string todoId) =>
        !string.IsNullOrWhiteSpace(todoId) && startTimestamps.Remove(todoId);

    public void CancelAll() => startTimestamps.Clear();

    public bool IsActive(string todoId) =>
        !string.IsNullOrWhiteSpace(todoId) && startTimestamps.ContainsKey(todoId);

    public long CaptureTimestamp() => clock.GetTimestamp();

    public bool TrySample(string todoId, out TodoEnterFrame frame) =>
        TrySample(todoId, clock.GetTimestamp(), out frame);

    public bool TrySample(string todoId, long nowTimestamp, out TodoEnterFrame frame)
    {
        if (string.IsNullOrWhiteSpace(todoId) || !startTimestamps.TryGetValue(todoId, out var startTimestamp))
        {
            frame = TodoEnterFrame.Completed;
            return false;
        }

        double elapsedMs = Math.Max(0.0, clock.GetElapsedTime(startTimestamp, nowTimestamp).TotalMilliseconds);
        frame = Evaluate(elapsedMs);
        if (frame.IsCompleted)
        {
            startTimestamps.Remove(todoId);
            return false;
        }
        return true;
    }

    public bool Step() => Step(clock.GetTimestamp());

    public bool Step(long nowTimestamp)
    {
        if (startTimestamps.Count == 0) return false;

        List<string>? expired = null;
        foreach (var (id, startTimestamp) in startTimestamps)
        {
            double elapsedMs = Math.Max(0.0, clock.GetElapsedTime(startTimestamp, nowTimestamp).TotalMilliseconds);
            if (elapsedMs >= TotalDurationMs)
            {
                expired ??= [];
                expired.Add(id);
            }
        }

        if (expired != null)
        {
            for (int i = 0; i < expired.Count; i++)
                startTimestamps.Remove(expired[i]);
        }

        return startTimestamps.Count > 0;
    }
}
