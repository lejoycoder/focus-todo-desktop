using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace FocusTodo.Desktop.Views;

internal sealed class SliceVisualAsset(
    RenderTargetBitmap bitmap,
    StreamGeometry upperClip,
    StreamGeometry lowerClip,
    bool hasBottomHairline,
    double hairlineLeftInset,
    double hairlineRightInset) : IDisposable
{
    private int disposed;

    public RenderTargetBitmap Bitmap => bitmap;
    public StreamGeometry UpperClip => upperClip;
    public StreamGeometry LowerClip => lowerClip;
    public bool HasBottomHairline => hasBottomHairline;
    public double HairlineLeftInset => hairlineLeftInset;
    public double HairlineRightInset => hairlineRightInset;

    public static StreamGeometry BuildPolygonGeometry(IReadOnlyList<SlicePoint> points)
    {
        var geometry = new StreamGeometry();
        if (points.Count < 3) return geometry;
        using var ctx = geometry.Open();
        ctx.BeginFigure(new Point(points[0].X, points[0].Y), isFilled: true);
        for (int i = 1; i < points.Count; i++)
            ctx.LineTo(new Point(points[i].X, points[i].Y));
        ctx.EndFigure(isClosed: true);
        return geometry;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            bitmap.Dispose();
    }
}

public sealed class SliceOverlayControl : Control
{
    private SliceAnimationCoordinator? coordinator;
    private RightClickSlashRecognizer? slashRecognizer;
    private Func<bool>? isVisualAnimationEnabled;

    public double ScrollOffsetY { get; set; }

    internal void Bind(
        SliceAnimationCoordinator sliceCoordinator,
        RightClickSlashRecognizer recognizer,
        Func<bool>? visualAnimationEnabled = null)
    {
        coordinator = sliceCoordinator;
        slashRecognizer = recognizer;
        isVisualAnimationEnabled = visualAnimationEnabled;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (coordinator == null && slashRecognizer == null) return;
        if (isVisualAnimationEnabled != null && !isVisualAnimationEnabled()) return;

        bool isLight = ActualThemeVariant == ThemeVariant.Light;
        var accent = isLight ? Color.Parse("#2563EB") : Color.Parse("#4E8CFF");
        var brightAccent = isLight ? Color.Parse("#3B82F6") : Color.Parse("#93C5FD");
        var surfaceBg = isLight ? Color.Parse("#FFFFFF") : Color.Parse("#121419");
        var liftedBg = isLight ? Color.Parse("#F8FAFC") : Color.Parse("#161922");
        var hairlineColor = isLight ? Color.Parse("#140F172A") : Color.Parse("#12FFFFFF");

        if (coordinator != null && coordinator.ActiveSlices.Count > 0)
        {
            foreach (var slice in coordinator.ActiveSlices)
            {
                if (slice.Resource is not SliceVisualAsset asset) continue;
                var state = slice.CurrentState;
                if (state.Phase == SlicePhase.Completed) continue;

                double originX = slice.Bounds.X;
                double originY = slice.Bounds.Y + (slice.InitialScrollOffsetY - ScrollOffsetY);
                using var originPush = context.PushTransform(Matrix.CreateTranslation(originX, originY));

                DrawSliceHalf(
                    context, slice.Cut, asset, asset.UpperClip,
                    state.UpperOffsetX, state.UpperOffsetY, state.UpperRotationDeg, state.UpperOpacity,
                    state.CutEdgeGlow, state.Phase == SlicePhase.Split,
                    surfaceBg, liftedBg, hairlineColor, accent, isLight, drawBottomHairline: false);

                DrawSliceHalf(
                    context, slice.Cut, asset, asset.LowerClip,
                    state.LowerOffsetX, state.LowerOffsetY, state.LowerRotationDeg, state.LowerOpacity,
                    state.CutEdgeGlow, state.Phase == SlicePhase.Split,
                    surfaceBg, liftedBg, hairlineColor, accent, isLight, drawBottomHairline: asset.HasBottomHairline);

                if (state.SeamFlashOpacity > 0.01)
                    DrawSeamFlash(context, slice.Cut, state.SeamFlashOpacity, accent, brightAccent, isLight);

                if (state.BladeOpacity > 0.01)
                    DrawBladeLance(context, slice.Cut, state.BladeTailProgress, state.BladeProgress,
                        state.BladeOpacity, accent, brightAccent, isLight);

                if (state.Sparks.Count > 0)
                    DrawSparks(context, state.Sparks, accent, brightAccent, isLight);
            }
        }

        if (slashRecognizer != null)
        {
            var trail = slashRecognizer.GetTrailSnapshot();
            if (trail.Count >= 2)
                DrawSlashTrail(context, trail, slashRecognizer.IsTracking, accent, brightAccent, isLight);
        }
    }

    private static void DrawSliceHalf(
        DrawingContext context,
        SliceCutGeometry cut,
        SliceVisualAsset asset,
        StreamGeometry clip,
        double offsetX,
        double offsetY,
        double rotationDeg,
        double opacity,
        double cutEdgeGlow,
        bool isSplitting,
        Color surfaceBg,
        Color liftedBg,
        Color hairlineColor,
        Color accent,
        bool isLight,
        bool drawBottomHairline)
    {
        if (opacity <= 0.005) return;

        var destRect = new Rect(0, 0, cut.Width, cut.Height);
        var transform = BuildPivotTransform(cut.Anchor, offsetX, offsetY, rotationDeg);

        using var opacityPush = context.PushOpacity(opacity);
        using var transformPush = context.PushTransform(transform);
        using var clipPush = context.PushGeometryClip(clip);

        // Clean opaque ledger backing keeps sliding halves sharp over adjacent rows.
        context.FillRectangle(new SolidColorBrush(isSplitting ? liftedBg : surfaceBg), destRect);
        // Pass explicit PixelSize sourceRect: Avalonia 11.3 Bitmap.IImage.Draw forwards sourceRect directly in pixels
        // without scaling by Dpi/96, so DrawImage(bitmap, destRect) would crop HiDPI RenderTargetBitmaps to 1/scale.
        var sourceRect = new Rect(0, 0, asset.Bitmap.PixelSize.Width, asset.Bitmap.PixelSize.Height);
        context.DrawImage(asset.Bitmap, sourceRect, destRect);

        if (drawBottomHairline)
        {
            var y = cut.Height - 0.5;
            context.DrawLine(
                new Pen(new SolidColorBrush(hairlineColor), 1.0),
                new Point(asset.HairlineLeftInset, y),
                new Point(Math.Max(asset.HairlineLeftInset, cut.Width - asset.HairlineRightInset), y));
        }

        if (cutEdgeGlow > 0.01)
        {
            var p0 = new Point(cut.CutStart.X, cut.CutStart.Y);
            var p1 = new Point(cut.CutEnd.X, cut.CutEnd.Y);
            byte glowAlpha = ToByte((isLight ? 0.52 : 0.44) * cutEdgeGlow);
            byte coreAlpha = ToByte((isLight ? 0.80 : 0.78) * cutEdgeGlow);
            context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(glowAlpha, accent.R, accent.G, accent.B)), 2.6), p0, p1);
            context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(coreAlpha, 255, 255, 255)), 1.0), p0, p1);
        }
    }

    private static void DrawBladeLance(
        DrawingContext context,
        SliceCutGeometry cut,
        double tailT,
        double headT,
        double opacity,
        Color accent,
        Color brightAccent,
        bool isLight)
    {
        var tail = Lerp(cut.BladeStart, cut.BladeEnd, tailT);
        var head = Lerp(cut.BladeStart, cut.BladeEnd, headT);
        double dx = head.X - tail.X;
        double dy = head.Y - tail.Y;
        double len = double.Hypot(dx, dy);
        if (len < 2.0) return;

        double nx = -dy / len;
        double ny = dx / len;

        // Outer soft cobalt bloom lance
        DrawTaperedLance(context, tail, head, nx, ny, halfWidth: isLight ? 8.2 : 7.8,
            Color.FromArgb(ToByte((isLight ? 0.40 : 0.30) * opacity), accent.R, accent.G, accent.B));

        // Mid luminous cobalt-ice blade edge
        DrawTaperedLance(context, tail, head, nx, ny, halfWidth: isLight ? 4.2 : 3.8,
            Color.FromArgb(ToByte((isLight ? 0.78 : 0.64) * opacity), brightAccent.R, brightAccent.G, brightAccent.B));

        // Razor cold-white core
        DrawTaperedLance(context, tail, head, nx, ny, halfWidth: 1.55,
            Color.FromArgb(ToByte(0.96 * opacity), 255, 255, 255));

        // Sharp tip glint
        var headPt = new Point(head.X, head.Y);
        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(ToByte((isLight ? 0.48 : 0.42) * opacity), accent.R, accent.G, accent.B)),
            null, headPt, 8.0, 8.0);
        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(ToByte(0.95 * opacity), 255, 255, 255)),
            null, headPt, 2.8, 2.8);
    }

    private static void DrawTaperedLance(
        DrawingContext context,
        SlicePoint tail,
        SlicePoint head,
        double nx,
        double ny,
        double halfWidth,
        Color color)
    {
        var shoulder = new SlicePoint(
            tail.X + (head.X - tail.X) * 0.76,
            tail.Y + (head.Y - tail.Y) * 0.76);

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(tail.X, tail.Y), isFilled: true);
            ctx.LineTo(new Point(shoulder.X + nx * halfWidth, shoulder.Y + ny * halfWidth));
            ctx.LineTo(new Point(head.X, head.Y));
            ctx.LineTo(new Point(shoulder.X - nx * halfWidth, shoulder.Y - ny * halfWidth));
            ctx.EndFigure(isClosed: true);
        }
        context.DrawGeometry(new SolidColorBrush(color), null, geom);
    }

    private static void DrawSeamFlash(
        DrawingContext context,
        SliceCutGeometry cut,
        double intensity,
        Color accent,
        Color brightAccent,
        bool isLight)
    {
        double rad = cut.AngleDegrees * (Math.PI / 180.0);
        double ux = Math.Cos(rad) * cut.SlashDirection;
        double uy = Math.Sin(rad) * cut.SlashDirection;

        var p0 = new Point(cut.CutStart.X - ux * 10, cut.CutStart.Y - uy * 10);
        var p1 = new Point(cut.CutEnd.X + ux * 10, cut.CutEnd.Y + uy * 10);

        // Outer halo -> mid crisp accent -> razor white core
        context.DrawLine(
            new Pen(new SolidColorBrush(Color.FromArgb(ToByte((isLight ? 0.44 : 0.36) * intensity), accent.R, accent.G, accent.B)), 7.0, lineCap: PenLineCap.Round),
            p0, p1);
        context.DrawLine(
            new Pen(new SolidColorBrush(Color.FromArgb(ToByte((isLight ? 0.82 : 0.74) * intensity), brightAccent.R, brightAccent.G, brightAccent.B)), 2.8, lineCap: PenLineCap.Round),
            p0, p1);
        context.DrawLine(
            new Pen(new SolidColorBrush(Color.FromArgb(ToByte(0.98 * intensity), 255, 255, 255)), 1.25, lineCap: PenLineCap.Round),
            p0, p1);

        // Localized impact flare at cut center
        using var flareTransform = context.PushTransform(BuildPivotTransform(cut.Anchor, 0, 0, cut.AngleDegrees));
        var center = new Point(cut.Anchor.X, cut.Anchor.Y);
        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(ToByte((isLight ? 0.42 : 0.38) * intensity), accent.R, accent.G, accent.B)),
            null, center, 26.0, 5.5);
        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(ToByte(0.95 * intensity), 255, 255, 255)),
            null, center, 11.0, 1.9);
    }

    private static void DrawSparks(
        DrawingContext context,
        IReadOnlyList<SliceSpark> sparks,
        Color accent,
        Color brightAccent,
        bool isLight)
    {
        for (int i = 0; i < sparks.Count; i++)
        {
            var s = sparks[i];
            if (s.Opacity <= 0.02) continue;
            var center = new Point(s.X, s.Y);

            var haloColor = Color.FromArgb(ToByte((isLight ? 0.38 : 0.34) * s.Opacity), accent.R, accent.G, accent.B);
            context.DrawEllipse(new SolidColorBrush(haloColor), null, center, s.Size * 1.75, s.Size * 1.75);

            // Crisp diamond spark core
            double r = s.Size * 0.95;
            var diamond = new StreamGeometry();
            using (var ctx = diamond.Open())
            {
                ctx.BeginFigure(new Point(s.X, s.Y - r * 1.2), isFilled: true);
                ctx.LineTo(new Point(s.X + r * 0.9, s.Y));
                ctx.LineTo(new Point(s.X, s.Y + r * 1.2));
                ctx.LineTo(new Point(s.X - r * 0.9, s.Y));
                ctx.EndFigure(isClosed: true);
            }
            var coreColor = s.IsAccent
                ? Color.FromArgb(ToByte(0.92 * s.Opacity), brightAccent.R, brightAccent.G, brightAccent.B)
                : Color.FromArgb(ToByte(0.98 * s.Opacity), 255, 255, 255);
            context.DrawGeometry(new SolidColorBrush(coreColor), null, diamond);
        }
    }

    private static void DrawSlashTrail(
        DrawingContext context,
        IReadOnlyList<SlashTrailSample> samples,
        bool isTracking,
        Color accent,
        Color brightAccent,
        bool isLight)
    {
        for (int i = 1; i < samples.Count; i++)
        {
            var a = samples[i - 1];
            var b = samples[i];
            double k = Math.Clamp(b.Intensity, 0.0, 1.0);
            if (k <= 0.02) continue;

            var p0 = new Point(a.Point.X, a.Point.Y);
            var p1 = new Point(b.Point.X, b.Point.Y);

            context.DrawLine(
                new Pen(new SolidColorBrush(Color.FromArgb(ToByte((isLight ? 0.36 : 0.30) * k), accent.R, accent.G, accent.B)),
                    1.6 + 6.4 * k, lineCap: PenLineCap.Round),
                p0, p1);
            context.DrawLine(
                new Pen(new SolidColorBrush(Color.FromArgb(ToByte((isLight ? 0.72 : 0.62) * k), brightAccent.R, brightAccent.G, brightAccent.B)),
                    0.9 + 2.8 * k, lineCap: PenLineCap.Round),
                p0, p1);
            context.DrawLine(
                new Pen(new SolidColorBrush(Color.FromArgb(ToByte(0.95 * k), 255, 255, 255)),
                    0.5 + 1.35 * k, lineCap: PenLineCap.Round),
                p0, p1);
        }

        if (isTracking)
        {
            var tip = samples[^1];
            var pt = new Point(tip.Point.X, tip.Point.Y);
            context.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(ToByte(isLight ? 0.44 : 0.38), accent.R, accent.G, accent.B)),
                null, pt, 7.0, 7.0);
            context.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(245, 255, 255, 255)),
                null, pt, 2.5, 2.5);
        }
    }

    private static Matrix BuildPivotTransform(SlicePoint pivot, double offsetX, double offsetY, double rotationDeg)
    {
        double rad = rotationDeg * (Math.PI / 180.0);
        return Matrix.CreateTranslation(-pivot.X, -pivot.Y)
             * Matrix.CreateRotation(rad)
             * Matrix.CreateTranslation(pivot.X + offsetX, pivot.Y + offsetY);
    }

    private static SlicePoint Lerp(SlicePoint a, SlicePoint b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static byte ToByte(double unit) => (byte)Math.Clamp((int)Math.Round(unit * 255.0), 0, 255);
}
