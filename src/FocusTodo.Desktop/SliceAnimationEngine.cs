namespace FocusTodo.Desktop;

public readonly record struct SlicePoint(double X, double Y);

public readonly record struct SliceRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

public enum SlicePhase
{
    Slash,
    HitStop,
    Split,
    Completed
}

public readonly record struct SliceSpark(
    double X,
    double Y,
    double Size,
    double Opacity,
    bool IsAccent);

public sealed record SliceCutGeometry(
    double Width,
    double Height,
    SlicePoint Anchor,
    double AngleDegrees,
    int SlashDirection,
    SlicePoint CutStart,
    SlicePoint CutEnd,
    SlicePoint BladeStart,
    SlicePoint BladeEnd,
    IReadOnlyList<SlicePoint> UpperClip,
    IReadOnlyList<SlicePoint> LowerClip,
    int SparkSeed);

public sealed record SliceFrameState(
    SlicePhase Phase,
    double BladeProgress,
    double BladeTailProgress,
    double BladeOpacity,
    double SeamFlashOpacity,
    double CutEdgeGlow,
    double UpperOffsetX,
    double UpperOffsetY,
    double UpperRotationDeg,
    double UpperOpacity,
    double LowerOffsetX,
    double LowerOffsetY,
    double LowerRotationDeg,
    double LowerOpacity,
    double SlotHeight,
    IReadOnlyList<SliceSpark> Sparks);

public sealed class ActiveSlice
{
    private readonly IDisposable? resource;
    private int disposed;

    internal ActiveSlice(
        string todoId,
        SliceRect bounds,
        IReadOnlyList<string> followingOpenIds,
        double initialScrollOffsetY,
        SliceCutGeometry cut,
        long startTimestamp,
        IDisposable? resource)
    {
        TodoId = todoId;
        Bounds = bounds;
        FollowingOpenIds = followingOpenIds;
        InitialScrollOffsetY = initialScrollOffsetY;
        Cut = cut;
        StartTimestamp = startTimestamp;
        this.resource = resource;
    }

    public string TodoId { get; }
    public SliceRect Bounds { get; }
    public IReadOnlyList<string> FollowingOpenIds { get; }
    public double InitialScrollOffsetY { get; }
    public SliceCutGeometry Cut { get; }
    public long StartTimestamp { get; }
    public IDisposable? Resource => Volatile.Read(ref disposed) == 0 ? resource : null;
    public SliceFrameState CurrentState { get; internal set; } = null!;

    internal void DisposeResource()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            resource?.Dispose();
    }
}

public static class SliceAnimationEngine
{
    public const double SlashDurationMs = 90.0;
    public const double HitStopEndMs = 138.0;
    public const double SlotCollapseStartMs = 215.0;
    public const double SlotCollapseEndMs = 430.0;
    public const double TotalDurationMs = 440.0;
    public const double MaxCutAngleDegrees = 28.0;
    public const double ComboWindowMs = 1500.0;
    public const double ComboFadeStartMs = 1150.0;
    private const double BladeOverhang = 26.0;

    private static readonly double[] AutoCenterAngles = [-7.8, -6.2, -9.2, 6.8, -7.0, 8.4];

    public static SliceCutGeometry CreateCenterCut(double width, double height, int sequenceIndex = 0)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        int idx = Math.Abs(sequenceIndex) % AutoCenterAngles.Length;
        double angle = AutoCenterAngles[idx];
        var anchor = new SlicePoint(width * 0.5, height * 0.5);
        return BuildCutGeometry(width, height, anchor, angle, slashDirection: 1, sparkSeed: sequenceIndex + 17);
    }

    public static SliceCutGeometry CreateGestureCut(
        double width,
        double height,
        SlicePoint localAnchor,
        double dx,
        double dy,
        int sparkSeed = 0)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);

        int direction = dx < -1e-4 ? -1 : 1;
        double rawAngleDeg;
        if (Math.Abs(dx) < 1e-4)
        {
            rawAngleDeg = dy >= 0 ? 90.0 : -90.0;
        }
        else
        {
            rawAngleDeg = Math.Atan(dy / dx) * (180.0 / Math.PI);
        }
        double clampedAngle = Math.Clamp(rawAngleDeg, -MaxCutAngleDegrees, MaxCutAngleDegrees);

        // Keep anchor safely inside the middle band so both clipped halves stay visually substantial.
        var clampedAnchor = new SlicePoint(
            Math.Clamp(localAnchor.X, width * 0.2, width * 0.8),
            Math.Clamp(localAnchor.Y, height * 0.28, height * 0.72));

        int seed = sparkSeed != 0
            ? sparkSeed
            : HashCode.Combine((int)Math.Round(clampedAnchor.X), (int)Math.Round(clampedAnchor.Y), (int)Math.Round(clampedAngle * 10));
        return BuildCutGeometry(width, height, clampedAnchor, clampedAngle, direction, seed);
    }

    private static SliceCutGeometry BuildCutGeometry(
        double width,
        double height,
        SlicePoint anchor,
        double angleDeg,
        int slashDirection,
        int sparkSeed)
    {
        double rad = angleDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);

        SlicePoint[] rect =
        [
            new(0, 0),
            new(width, 0),
            new(width, height),
            new(0, height)
        ];

        var upper = ClipPolygonHalfPlane(rect, anchor, cos, sin, keepUpper: true);
        var lower = ClipPolygonHalfPlane(rect, anchor, cos, sin, keepUpper: false);

        var (pMin, pMax) = IntersectLineWithRect(anchor, cos, sin, width, height);
        var cutStart = slashDirection >= 0 ? pMin : pMax;
        var cutEnd = slashDirection >= 0 ? pMax : pMin;

        double dirX = cos * slashDirection;
        double dirY = sin * slashDirection;
        var bladeStart = new SlicePoint(cutStart.X - dirX * BladeOverhang, cutStart.Y - dirY * BladeOverhang);
        var bladeEnd = new SlicePoint(cutEnd.X + dirX * BladeOverhang, cutEnd.Y + dirY * BladeOverhang);

        return new SliceCutGeometry(
            width,
            height,
            anchor,
            angleDeg,
            slashDirection,
            cutStart,
            cutEnd,
            bladeStart,
            bladeEnd,
            upper,
            lower,
            sparkSeed);
    }

    private static (SlicePoint PMin, SlicePoint PMax) IntersectLineWithRect(
        SlicePoint anchor,
        double cos,
        double sin,
        double width,
        double height)
    {
        double tMin = double.NegativeInfinity;
        double tMax = double.PositiveInfinity;

        static void ClipAxis(double origin, double dir, double minVal, double maxVal, ref double t0, ref double t1)
        {
            if (Math.Abs(dir) < 1e-9) return;
            double a = (minVal - origin) / dir;
            double b = (maxVal - origin) / dir;
            if (a > b) (a, b) = (b, a);
            t0 = Math.Max(t0, a);
            t1 = Math.Min(t1, b);
        }

        ClipAxis(anchor.X, cos, 0, width, ref tMin, ref tMax);
        ClipAxis(anchor.Y, sin, 0, height, ref tMin, ref tMax);

        if (!double.IsFinite(tMin) || !double.IsFinite(tMax) || tMin > tMax)
            return (new SlicePoint(0, anchor.Y), new SlicePoint(width, anchor.Y));

        return (
            new SlicePoint(Math.Clamp(anchor.X + tMin * cos, 0, width), Math.Clamp(anchor.Y + tMin * sin, 0, height)),
            new SlicePoint(Math.Clamp(anchor.X + tMax * cos, 0, width), Math.Clamp(anchor.Y + tMax * sin, 0, height))
        );
    }

    private static IReadOnlyList<SlicePoint> ClipPolygonHalfPlane(
        IReadOnlyList<SlicePoint> polygon,
        SlicePoint anchor,
        double cos,
        double sin,
        bool keepUpper)
    {
        double SignedDist(SlicePoint p) => -(p.X - anchor.X) * sin + (p.Y - anchor.Y) * cos;
        bool Inside(double d) => keepUpper ? d <= 1e-6 : d >= -1e-6;

        var output = new List<SlicePoint>(polygon.Count + 2);
        for (int i = 0; i < polygon.Count; i++)
        {
            var prev = polygon[(i + polygon.Count - 1) % polygon.Count];
            var curr = polygon[i];
            double dPrev = SignedDist(prev);
            double dCurr = SignedDist(curr);
            bool prevIn = Inside(dPrev);
            bool currIn = Inside(dCurr);

            if (currIn)
            {
                if (!prevIn) output.Add(IntersectSegment(prev, curr, dPrev, dCurr));
                output.Add(curr);
            }
            else if (prevIn)
            {
                output.Add(IntersectSegment(prev, curr, dPrev, dCurr));
            }
        }
        return output;
    }

    private static SlicePoint IntersectSegment(SlicePoint a, SlicePoint b, double da, double db)
    {
        double denom = da - db;
        double t = Math.Abs(denom) < 1e-9 ? 0.5 : Math.Clamp(da / denom, 0.0, 1.0);
        return new SlicePoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    public static SliceFrameState Evaluate(SliceCutGeometry cut, double elapsedMs)
    {
        if (elapsedMs < 0) elapsedMs = 0;

        if (elapsedMs >= TotalDurationMs)
        {
            return new SliceFrameState(
                SlicePhase.Completed,
                BladeProgress: 1,
                BladeTailProgress: 1,
                BladeOpacity: 0,
                SeamFlashOpacity: 0,
                CutEdgeGlow: 0,
                UpperOffsetX: 0,
                UpperOffsetY: 0,
                UpperRotationDeg: 0,
                UpperOpacity: 0,
                LowerOffsetX: 0,
                LowerOffsetY: 0,
                LowerRotationDeg: 0,
                LowerOpacity: 0,
                SlotHeight: 0,
                Sparks: []);
        }

        if (elapsedMs < SlashDurationMs)
        {
            double u = elapsedMs / SlashDurationMs;
            double head = 1.0 - Math.Pow(1.0 - u, 2.6);
            double tail = Math.Max(0.0, Math.Pow(u, 1.8) * 0.72);
            double bladeOpacity = u < 0.12 ? u / 0.12 : 1.0;
            double seam = u > 0.55 ? (u - 0.55) / 0.45 * 0.65 : 0.0;

            return new SliceFrameState(
                SlicePhase.Slash,
                BladeProgress: head,
                BladeTailProgress: tail,
                BladeOpacity: bladeOpacity,
                SeamFlashOpacity: seam,
                CutEdgeGlow: seam * 0.6,
                UpperOffsetX: 0,
                UpperOffsetY: 0,
                UpperRotationDeg: 0,
                UpperOpacity: 1.0,
                LowerOffsetX: 0,
                LowerOffsetY: 0,
                LowerRotationDeg: 0,
                LowerOpacity: 1.0,
                SlotHeight: cut.Height,
                Sparks: []);
        }

        if (elapsedMs < HitStopEndMs)
        {
            double h = (elapsedMs - SlashDurationMs) / (HitStopEndMs - SlashDurationMs);
            double bladeFade = Math.Max(0.0, 1.0 - h * 1.35);
            double seamFlash = 1.0 - 0.22 * h;
            var sparks = EvaluateSparks(cut, elapsedMs - SlashDurationMs);

            return new SliceFrameState(
                SlicePhase.HitStop,
                BladeProgress: 1.0,
                BladeTailProgress: 0.72 + 0.28 * h,
                BladeOpacity: bladeFade,
                SeamFlashOpacity: seamFlash,
                CutEdgeGlow: 0.95,
                UpperOffsetX: 0,
                UpperOffsetY: 0,
                UpperRotationDeg: 0,
                UpperOpacity: 1.0,
                LowerOffsetX: 0,
                LowerOffsetY: 0,
                LowerRotationDeg: 0,
                LowerOpacity: 1.0,
                SlotHeight: cut.Height,
                Sparks: sparks);
        }

        double splitT = Math.Clamp((elapsedMs - HitStopEndMs) / (TotalDurationMs - HitStopEndMs), 0.0, 1.0);
        double easeOut = 1.0 - Math.Pow(1.0 - splitT, 3.0);
        double gravity = splitT * splitT;

        double rad = cut.AngleDegrees * (Math.PI / 180.0);
        double tx = Math.Cos(rad);
        double ty = Math.Sin(rad);
        double nUpX = ty;
        double nUpY = -tx;
        double nDownX = -ty;
        double nDownY = tx;
        double dir = cut.SlashDirection;

        double upperX = dir * tx * 13.5 * easeOut + nUpX * 7.8 * easeOut;
        double upperY = dir * ty * 13.5 * easeOut + nUpY * 7.8 * easeOut;
        double upperRot = -dir * 1.7 * easeOut;
        double upperOpacity = 1.0 - SmoothStep(0.22, 0.96, splitT);

        double lowerX = -dir * tx * 20.0 * easeOut + nDownX * 10.2 * easeOut;
        double lowerY = -dir * ty * 20.0 * easeOut + nDownY * 10.2 * easeOut + 22.0 * gravity;
        double lowerRot = dir * 2.9 * easeOut;
        double lowerOpacity = 1.0 - SmoothStep(0.14, 1.0, splitT);

        double collapseT = Math.Clamp((elapsedMs - SlotCollapseStartMs) / (SlotCollapseEndMs - SlotCollapseStartMs), 0.0, 1.0);
        double collapseEase = 1.0 - Math.Pow(1.0 - collapseT, 3.0);
        double slotHeight = Math.Max(0.0, cut.Height * (1.0 - collapseEase));

        double seamResidue = Math.Max(0.0, 1.0 - splitT * 5.0) * 0.55;
        double cutEdgeGlow = Math.Max(0.0, 1.0 - splitT * 2.3) * 0.78;
        var splitSparks = EvaluateSparks(cut, elapsedMs - SlashDurationMs);

        return new SliceFrameState(
            SlicePhase.Split,
            BladeProgress: 1.0,
            BladeTailProgress: 1.0,
            BladeOpacity: 0.0,
            SeamFlashOpacity: seamResidue,
            CutEdgeGlow: cutEdgeGlow,
            UpperOffsetX: upperX,
            UpperOffsetY: upperY,
            UpperRotationDeg: upperRot,
            UpperOpacity: upperOpacity,
            LowerOffsetX: lowerX,
            LowerOffsetY: lowerY,
            LowerRotationDeg: lowerRot,
            LowerOpacity: lowerOpacity,
            SlotHeight: slotHeight,
            Sparks: splitSparks);
    }

    private static IReadOnlyList<SliceSpark> EvaluateSparks(SliceCutGeometry cut, double sparkAgeMs)
    {
        const double sparkLifetimeMs = 240.0;
        if (sparkAgeMs < 0 || sparkAgeMs >= sparkLifetimeMs) return [];

        double t = sparkAgeMs / sparkLifetimeMs;
        double travel = 1.0 - Math.Pow(1.0 - t, 2.6);
        double opacity = 1.0 - SmoothStep(0.25, 1.0, t);

        double rad = cut.AngleDegrees * (Math.PI / 180.0);
        double tx = Math.Cos(rad) * cut.SlashDirection;
        double ty = Math.Sin(rad) * cut.SlashDirection;
        double nx = -ty;
        double ny = tx;

        const int count = 8;
        var sparks = new List<SliceSpark>(count);
        for (int i = 0; i < count; i++)
        {
            double h1 = HashUnit(cut.SparkSeed, i * 3 + 1);
            double h2 = HashUnit(cut.SparkSeed, i * 3 + 2);
            double h3 = HashUnit(cut.SparkSeed, i * 3 + 3);

            double along = 0.14 + 0.72 * ((i + 0.25 + h1 * 0.5) / count);
            double ox = cut.CutStart.X + (cut.CutEnd.X - cut.CutStart.X) * along;
            double oy = cut.CutStart.Y + (cut.CutEnd.Y - cut.CutStart.Y) * along;

            double side = (i % 2 == 0) ? 1.0 : -1.0;
            double speedTangent = 16.0 + h2 * 38.0;
            double speedNormal = (8.0 + h3 * 22.0) * side;

            double x = ox + (tx * speedTangent + nx * speedNormal) * travel;
            double y = oy + (ty * speedTangent + ny * speedNormal) * travel + 5.0 * t * t;
            double size = (1.1 + h1 * 1.1) * (1.0 - 0.35 * t);

            sparks.Add(new SliceSpark(x, y, size, opacity * (0.75 + 0.25 * h2), IsAccent: i % 2 == 1));
        }
        return sparks;
    }

    private static double HashUnit(int seed, int salt)
    {
        unchecked
        {
            uint x = (uint)(seed * 73856093 ^ salt * 19349663 ^ 0x5BD1E995);
            x ^= x >> 15;
            x *= 0x2C1B3C6D;
            x ^= x >> 12;
            return (x & 0xFFFF) / 65535.0;
        }
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }
}

public sealed class SliceAnimationCoordinator(TimeProvider clock) : IDisposable
{
    private readonly List<ActiveSlice> slices = [];
    private int sequenceCounter;
    private long? lastComboStamp;
    private int comboCount;
    private bool disposed;

    public IReadOnlyList<ActiveSlice> ActiveSlices => slices;
    public int ComboCount => comboCount;
    public double ComboOpacity { get; private set; }
    public bool ComboVisible => comboCount >= 2 && ComboOpacity > 0.005;
    public bool HasActiveEffects => slices.Count > 0 || ComboVisible;

    public bool HasActiveSlice(string todoId)
    {
        for (int i = 0; i < slices.Count; i++)
            if (string.Equals(slices[i].TodoId, todoId, StringComparison.Ordinal))
                return true;
        return false;
    }

    public int NextSequenceIndex() => ++sequenceCounter;

    public bool TryStartSlice(
        string todoId,
        SliceRect bounds,
        IReadOnlyList<string> followingOpenIds,
        double initialScrollOffsetY,
        SliceCutGeometry cut,
        IDisposable? resource,
        bool animationEnabled,
        bool prefersReducedMotion)
    {
        if (disposed || !animationEnabled || prefersReducedMotion)
        {
            resource?.Dispose();
            return false;
        }

        var now = clock.GetTimestamp();

        // Update combo window
        if (lastComboStamp is { } prev && clock.GetElapsedTime(prev).TotalMilliseconds <= SliceAnimationEngine.ComboWindowMs)
            comboCount++;
        else
            comboCount = 1;
        lastComboStamp = now;
        ComboOpacity = comboCount >= 2 ? 1.0 : 0.0;

        var slice = new ActiveSlice(todoId, bounds, followingOpenIds, initialScrollOffsetY, cut, now, resource)
        {
            CurrentState = SliceAnimationEngine.Evaluate(cut, 0)
        };
        slices.Add(slice);
        return true;
    }

    public bool Tick()
    {
        if (disposed) return false;
        bool removedAny = false;

        for (int i = slices.Count - 1; i >= 0; i--)
        {
            var slice = slices[i];
            double elapsedMs = Math.Max(0, clock.GetElapsedTime(slice.StartTimestamp).TotalMilliseconds);
            var state = SliceAnimationEngine.Evaluate(slice.Cut, elapsedMs);
            slice.CurrentState = state;
            if (state.Phase == SlicePhase.Completed)
            {
                slice.DisposeResource();
                slices.RemoveAt(i);
                removedAny = true;
            }
        }

        if (lastComboStamp is { } stamp)
        {
            double comboAgeMs = Math.Max(0, clock.GetElapsedTime(stamp).TotalMilliseconds);
            if (comboAgeMs >= SliceAnimationEngine.ComboWindowMs)
            {
                comboCount = 0;
                lastComboStamp = null;
                ComboOpacity = 0.0;
            }
            else if (comboCount >= 2)
            {
                if (comboAgeMs <= SliceAnimationEngine.ComboFadeStartMs)
                    ComboOpacity = 1.0;
                else
                    ComboOpacity = Math.Clamp(
                        1.0 - (comboAgeMs - SliceAnimationEngine.ComboFadeStartMs) /
                        (SliceAnimationEngine.ComboWindowMs - SliceAnimationEngine.ComboFadeStartMs),
                        0.0, 1.0);
            }
            else
            {
                ComboOpacity = 0.0;
            }
        }

        return removedAny;
    }

    public bool CancelSlice(string todoId)
    {
        int removed = 0;
        for (int i = slices.Count - 1; i >= 0; i--)
        {
            if (string.Equals(slices[i].TodoId, todoId, StringComparison.Ordinal))
            {
                slices[i].DisposeResource();
                slices.RemoveAt(i);
                removed++;
            }
        }
        if (removed == 0) return false;

        if (comboCount > 0)
        {
            comboCount = Math.Max(0, comboCount - removed);
            if (comboCount < 2)
            {
                ComboOpacity = 0.0;
                if (comboCount == 0) lastComboStamp = null;
            }
        }
        return true;
    }

    public void CancelAll()
    {
        for (int i = slices.Count - 1; i >= 0; i--)
            slices[i].DisposeResource();
        slices.Clear();
        comboCount = 0;
        lastComboStamp = null;
        ComboOpacity = 0.0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CancelAll();
    }
}
