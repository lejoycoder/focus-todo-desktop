namespace FocusTodo.Desktop;

public readonly record struct SlashRowTarget(
    string TodoId,
    SliceRect Bounds,
    bool IsDone,
    SliceRect? RowBounds = null)
{
    public SliceRect EffectiveRowBounds => RowBounds ?? Bounds;
}

public readonly record struct SlashHit(
    string TodoId,
    SlicePoint LocalAnchor,
    double Dx,
    double Dy,
    int SlashDirection);

public readonly record struct SlashTrailSample(SlicePoint Point, double Intensity);

public sealed class RightClickSlashRecognizer(TimeProvider clock)
{
    public const double MinTrailActivationDistance = 8.0;
    public const double MinInRowDistance = 42.0;
    public const double MinFullCrossDistance = 24.0;
    public const double TrailFadeDurationMs = 180.0;

    private enum BoxEdge { None, Left, Right, Top, Bottom }

    private sealed class RowAccumulation
    {
        public SlicePoint FirstEntry;
        public SlicePoint LastExit;
        public double TotalDistance;
        public BoxEdge EntryEdge;
        public BoxEdge ExitEdge;
    }

    private readonly Dictionary<string, RowAccumulation> rowStates = new(StringComparer.Ordinal);
    private readonly HashSet<string> triggeredIds = new(StringComparer.Ordinal);
    private readonly List<(SlicePoint Point, long Timestamp)> trail = [];

    private SlicePoint pressOrigin;
    private SlicePoint lastPoint;
    private bool trailActivated;

    public bool IsTracking { get; private set; }
    public bool HasVisibleTrail => trail.Count >= 2;
    public bool HasActiveOrFadingTrail => IsTracking || trail.Count > 0;

    public void Begin(SlicePoint start)
    {
        IsTracking = true;
        pressOrigin = start;
        lastPoint = start;
        trailActivated = false;
        rowStates.Clear();
        triggeredIds.Clear();
        trail.Clear();
    }

    public IReadOnlyList<SlashHit> Move(
        SlicePoint current,
        IReadOnlyList<SlashRowTarget> targets,
        SliceRect? viewportBounds = null)
    {
        if (!IsTracking) return [];

        var now = clock.GetTimestamp();
        var previous = lastPoint;
        lastPoint = current;

        PruneTrailCore(now);

        if (!trailActivated)
        {
            double distFromOrigin = Distance(pressOrigin, current);
            if (distFromOrigin >= MinTrailActivationDistance)
            {
                trailActivated = true;
                trail.Add((pressOrigin, now));
                trail.Add((current, now));
            }
        }
        else
        {
            if (trail.Count == 0)
                trail.Add((previous, now));
            if (Distance(trail[^1].Point, current) >= 1.5)
                trail.Add((current, now));
        }

        if (Distance(previous, current) < 1e-3 || targets.Count == 0)
            return [];

        var segStart = previous;
        var segEnd = current;
        if (viewportBounds is { } vp)
        {
            if (vp.Width <= 0 || vp.Height <= 0 ||
                !TryIntersectSegmentWithRect(previous, current, vp, out _, out _, out segStart, out segEnd, out _, out _) ||
                Distance(segStart, segEnd) < 1e-3)
            {
                return [];
            }
        }

        List<(double TOrder, SlashHit Hit)>? newlyHit = null;

        for (int i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.IsDone || triggeredIds.Contains(target.TodoId))
                continue;

            if (!TryIntersectSegmentWithRect(segStart, segEnd, target.Bounds,
                    out double tEnter, out _, out var entry, out var exit, out var enterEdge, out var exitEdge))
                continue;

            double segDist = Distance(entry, exit);
            if (!rowStates.TryGetValue(target.TodoId, out var acc))
            {
                acc = new RowAccumulation { FirstEntry = entry, LastExit = exit };
                rowStates[target.TodoId] = acc;
            }
            else
            {
                acc.LastExit = exit;
            }

            acc.TotalDistance += segDist;
            if (enterEdge != BoxEdge.None && acc.EntryEdge == BoxEdge.None)
                acc.EntryEdge = enterEdge;
            if (exitEdge != BoxEdge.None)
                acc.ExitEdge = exitEdge;

            bool fullCross = acc.EntryEdge != BoxEdge.None &&
                             acc.ExitEdge != BoxEdge.None &&
                             acc.EntryEdge != acc.ExitEdge;
            bool triggered = acc.TotalDistance >= MinInRowDistance ||
                             (fullCross && acc.TotalDistance >= MinFullCrossDistance);

            if (!triggered) continue;

            triggeredIds.Add(target.TodoId);

            double vx = acc.LastExit.X - acc.FirstEntry.X;
            double vy = acc.LastExit.Y - acc.FirstEntry.Y;
            if (double.Hypot(vx, vy) < 1e-2)
            {
                vx = segEnd.X - segStart.X;
                vy = segEnd.Y - segStart.Y;
            }
            int dir = vx < -1e-4 ? -1 : 1;
            var rowBounds = target.EffectiveRowBounds;
            var localAnchor = new SlicePoint(
                ((acc.FirstEntry.X + acc.LastExit.X) * 0.5) - rowBounds.X,
                ((acc.FirstEntry.Y + acc.LastExit.Y) * 0.5) - rowBounds.Y);

            newlyHit ??= [];
            newlyHit.Add((tEnter, new SlashHit(target.TodoId, localAnchor, vx, vy, dir)));
        }

        if (newlyHit == null) return [];
        if (newlyHit.Count > 1)
            newlyHit.Sort((a, b) => a.TOrder.CompareTo(b.TOrder));

        var result = new SlashHit[newlyHit.Count];
        for (int i = 0; i < newlyHit.Count; i++)
            result[i] = newlyHit[i].Hit;
        return result;
    }

    public void End()
    {
        IsTracking = false;
        rowStates.Clear();
        triggeredIds.Clear();
        PruneTrail();
    }

    public void Cancel()
    {
        IsTracking = false;
        trailActivated = false;
        rowStates.Clear();
        triggeredIds.Clear();
        trail.Clear();
    }

    public void PruneTrail() => PruneTrailCore(clock.GetTimestamp());

    public IReadOnlyList<SlashTrailSample> GetTrailSnapshot()
    {
        var now = clock.GetTimestamp();
        PruneTrailCore(now);
        if (trail.Count < 2) return [];

        var samples = new SlashTrailSample[trail.Count];
        int last = trail.Count - 1;
        for (int i = 0; i < trail.Count; i++)
        {
            double ageMs = Math.Max(0, clock.GetElapsedTime(trail[i].Timestamp).TotalMilliseconds);
            double ageFactor = Math.Clamp(1.0 - ageMs / TrailFadeDurationMs, 0.0, 1.0);
            double positionFactor = last > 0 ? (double)i / last : 1.0;
            samples[i] = new SlashTrailSample(trail[i].Point, ageFactor * (0.25 + 0.75 * positionFactor));
        }
        return samples;
    }

    private void PruneTrailCore(long now)
    {
        int removeCount = 0;
        while (removeCount < trail.Count &&
               clock.GetElapsedTime(trail[removeCount].Timestamp, now).TotalMilliseconds >= TrailFadeDurationMs)
        {
            removeCount++;
        }
        if (removeCount > 0) trail.RemoveRange(0, removeCount);
        if (!IsTracking && trail.Count < 2) trail.Clear();
    }

    private static double Distance(SlicePoint a, SlicePoint b) => double.Hypot(b.X - a.X, b.Y - a.Y);

    private static bool TryIntersectSegmentWithRect(
        SlicePoint p0,
        SlicePoint p1,
        SliceRect rect,
        out double t0,
        out double t1,
        out SlicePoint entry,
        out SlicePoint exit,
        out BoxEdge enterEdge,
        out BoxEdge exitEdge)
    {
        t0 = 0.0;
        t1 = 1.0;
        enterEdge = BoxEdge.None;
        exitEdge = BoxEdge.None;
        entry = default;
        exit = default;

        double dx = p1.X - p0.X;
        double dy = p1.Y - p0.Y;

        if (!Clip(-dx, p0.X - rect.X, BoxEdge.Left, ref t0, ref t1, ref enterEdge, ref exitEdge)) return false;
        if (!Clip(dx, rect.Right - p0.X, BoxEdge.Right, ref t0, ref t1, ref enterEdge, ref exitEdge)) return false;
        if (!Clip(-dy, p0.Y - rect.Y, BoxEdge.Top, ref t0, ref t1, ref enterEdge, ref exitEdge)) return false;
        if (!Clip(dy, rect.Bottom - p0.Y, BoxEdge.Bottom, ref t0, ref t1, ref enterEdge, ref exitEdge)) return false;

        entry = new SlicePoint(p0.X + dx * t0, p0.Y + dy * t0);
        exit = new SlicePoint(p0.X + dx * t1, p0.Y + dy * t1);
        return true;

        static bool Clip(double p, double q, BoxEdge edge, ref double tEnter, ref double tExit,
            ref BoxEdge hitEnter, ref BoxEdge hitExit)
        {
            if (Math.Abs(p) < 1e-9) return q >= 0;
            double r = q / p;
            if (p < 0)
            {
                if (r > tExit) return false;
                if (r > tEnter)
                {
                    tEnter = r;
                    hitEnter = edge;
                }
            }
            else
            {
                if (r < tEnter) return false;
                if (r < tExit)
                {
                    tExit = r;
                    hitExit = edge;
                }
            }
            return true;
        }
    }
}
