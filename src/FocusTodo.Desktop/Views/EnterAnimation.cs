using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

internal sealed class EnterClipDecorator : Decorator
{
    private double expandProgress = 1.0;

    public EnterClipDecorator()
    {
        Name = "EnterRowHost";
        ClipToBounds = true;
    }

    public double ExpandProgress
    {
        get => expandProgress;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (clamped >= 1.0)
            {
                bool changed = expandProgress < 1.0;
                expandProgress = 1.0;
                if (!double.IsNaN(Height))
                {
                    Height = double.NaN;
                    changed = true;
                }
                if (Clip != null)
                {
                    Clip = null;
                    changed = true;
                }
                if (changed)
                {
                    InvalidateMeasure();
                    InvalidateArrange();
                }
                return;
            }
            if (Math.Abs(expandProgress - clamped) < 1e-6) return;
            expandProgress = clamped;
            InvalidateMeasure();
        }
    }

    public double NaturalHeight { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child == null) return default;
        Child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var desired = Child.DesiredSize;
        NaturalHeight = desired.Height;
        double height = expandProgress >= 1.0 ? desired.Height : desired.Height * expandProgress;
        return new Size(desired.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child == null) return finalSize;
        double childHeight = Math.Max(finalSize.Height, Child.DesiredSize.Height);
        Child.Arrange(new Rect(0, 0, finalSize.Width, childHeight));
        if (expandProgress < 1.0 && finalSize.Width > 0 && finalSize.Height > 0)
        {
            double radius = Math.Min(8.0, finalSize.Height * 0.5);
            Clip = new RectangleGeometry(new Rect(0, 0, finalSize.Width, finalSize.Height), radius, radius);
        }
        else if (Clip != null)
        {
            Clip = null;
        }
        return finalSize;
    }
}

public partial class MainView
{
    private const double AutoScrollBottomPadding = 14.0;
    private const double AutoScrollTopPadding = 12.0;

    private sealed class EnterRowBinding(
        string todoId,
        EnterClipDecorator host,
        Border card,
        TranslateTransform transform,
        SolidColorBrush glowBrush,
        double peakGlowAlpha)
    {
        public string TodoId { get; } = todoId;
        public EnterClipDecorator Host { get; } = host;
        public Border Card { get; } = card;
        public TranslateTransform Transform { get; } = transform;
        public SolidColorBrush GlowBrush { get; } = glowBrush;
        public double PeakGlowAlpha { get; } = peakGlowAlpha;
    }

    private TodoEnterAnimationCoordinator? enterCoordinator;
    private DispatcherTimer? enterTimer;
    private readonly Dictionary<string, EnterRowBinding> activeEnterRows = new(StringComparer.Ordinal);
    private bool expandingGroupForInteractiveAdd;
    private string? pendingScrollTodoId;
    private double? lastAutoScrollTargetY;
    private bool scrollPostScheduled;

    public int ActiveEnterAnimationCount => enterCoordinator?.ActiveCount ?? 0;
    public bool IsEnterAnimationActive(string todoId) => enterCoordinator?.IsActive(todoId) == true;
    internal bool IsEnterTimerRunning => enterTimer?.IsEnabled == true;

    private void SetupEnterEffects(TimeProvider clock)
    {
        enterCoordinator = new TodoEnterAnimationCoordinator(clock);
        enterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(8) };
        enterTimer.Tick += (_, _) => StepEnterAnimation();
        Scroller.ScrollChanged += (_, e) =>
        {
            if (pendingScrollTodoId == null || Math.Abs(e.OffsetDelta.Y) <= 0.5) return;
            if (lastAutoScrollTargetY is { } targetY && Math.Abs(Scroller.Offset.Y - targetY) <= 1.5)
            {
                lastAutoScrollTargetY = null;
                return;
            }
            pendingScrollTodoId = null;
            lastAutoScrollTargetY = null;
        };
    }

    private void EnsureEnterTimerRunning()
    {
        if (enterTimer != null && !enterTimer.IsEnabled && enterCoordinator?.HasActive == true)
            enterTimer.Start();
    }

    private (SolidColorBrush Brush, double PeakAlpha) CreateEnterGlowBrush()
    {
        var peak = Paint("EnterGlowBg") as ISolidColorBrush;
        var color = peak?.Color ?? Color.FromArgb(0x38, 0x4E, 0x8C, 0xFF);
        double peakAlpha = color.A / 255.0;
        return (new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B), 0.0), peakAlpha);
    }

    private static void ApplyEnterFrame(EnterRowBinding binding, TodoEnterFrame frame)
    {
        binding.Host.ExpandProgress = frame.ExpandProgress;
        binding.Host.Height = double.NaN;
        binding.Transform.Y = frame.OffsetY;
        binding.Card.Opacity = frame.Opacity;
        if (frame.GlowOpacity > 0.001)
        {
            binding.GlowBrush.Opacity = binding.PeakGlowAlpha * Math.Clamp(frame.GlowOpacity, 0.0, 1.0);
            if (!ReferenceEquals(binding.Card.Background, binding.GlowBrush))
                binding.Card.Background = binding.GlowBrush;
        }
        else if (ReferenceEquals(binding.Card.Background, binding.GlowBrush))
        {
            binding.Card.ClearValue(Border.BackgroundProperty);
        }
    }

    private static void ResetEnterVisuals(EnterRowBinding binding)
    {
        binding.Host.ExpandProgress = 1.0;
        binding.Host.Height = double.NaN;
        binding.Host.ClipToBounds = false;
        binding.Host.Clip = null;
        binding.Card.RenderTransform = null;
        binding.Card.Opacity = 1.0;
        binding.Card.ClearValue(Border.BackgroundProperty);
    }

    private void BeginEnterRenderPass(HashSet<string>? visibleOpenIds)
    {
        activeEnterRows.Clear();
        if (enterCoordinator == null || !enterCoordinator.HasActive) return;

        if (visibleOpenIds == null)
        {
            enterCoordinator.CancelAll();
            enterTimer?.Stop();
            return;
        }

        List<string>? missing = null;
        foreach (var id in enterCoordinator.ActiveIds)
        {
            if (!visibleOpenIds.Contains(id))
            {
                missing ??= [];
                missing.Add(id);
            }
        }
        if (missing != null)
        {
            for (int i = 0; i < missing.Count; i++)
                enterCoordinator.Cancel(missing[i]);
        }

        if (!enterCoordinator.HasActive)
            enterTimer?.Stop();
    }

    private Control WrapEnterRowIfActive(Todo todo, Border card)
    {
        if (enterCoordinator == null || !enterCoordinator.TrySample(todo.Id, out var frame))
            return card;

        var transform = new TranslateTransform(0.0, frame.OffsetY);
        card.RenderTransform = transform;
        var (glowBrush, peakAlpha) = CreateEnterGlowBrush();
        var host = new EnterClipDecorator { Child = card };
        var binding = new EnterRowBinding(todo.Id, host, card, transform, glowBrush, peakAlpha);
        ApplyEnterFrame(binding, frame);
        activeEnterRows[todo.Id] = binding;
        return host;
    }

    private void OnInteractiveTodoAdded(string todoId)
    {
        if (string.IsNullOrWhiteSpace(todoId)) return;
        if (vm.ArchivedOnly || vm.ActiveSmartView == SmartView.TodayDone) return;
        if (!vm.Open.Any(t => string.Equals(t.Id, todoId, StringComparison.Ordinal))) return;

        bool animate = !MotionPreference.PrefersReducedMotion && enterCoordinator != null;
        if (animate)
            enterCoordinator!.Start(todoId);

        bool groupExpanded = false;
        if (vm.IsGroupedByCategory)
        {
            var section = vm.OpenGroups.FirstOrDefault(g =>
                g.Items.Any(t => string.Equals(t.Id, todoId, StringComparison.Ordinal)));
            if (section != null && vm.IsGroupCollapsed(section.GroupKey))
            {
                expandingGroupForInteractiveAdd = true;
                try { groupExpanded = vm.ExpandGroup(section.GroupKey); }
                finally { expandingGroupForInteractiveAdd = false; }
            }
        }

        if (animate)
        {
            if (!groupExpanded) Render();
            EnsureEnterTimerRunning();
        }

        ScheduleScrollNewTodoIntoView(todoId);
    }

    public void StepEnterAnimation()
    {
        if (enterCoordinator == null) return;

        long now = enterCoordinator.CaptureTimestamp();

        if (activeEnterRows.Count > 0)
        {
            List<string>? finished = null;
            foreach (var (id, binding) in activeEnterRows)
            {
                if (enterCoordinator.TrySample(id, now, out var frame))
                {
                    ApplyEnterFrame(binding, frame);
                }
                else
                {
                    ResetEnterVisuals(binding);
                    finished ??= [];
                    finished.Add(id);
                }
            }
            if (finished != null)
            {
                for (int i = 0; i < finished.Count; i++)
                    activeEnterRows.Remove(finished[i]);
            }
        }

        bool stillActive = enterCoordinator.Step(now);
        if (!stillActive)
            enterTimer?.Stop();

        if (pendingScrollTodoId != null)
            TryScrollPendingTodoIntoView(forceLayout: true);
    }

    private void CancelEnterForTodo(string todoId, bool forceLayout = false)
    {
        if (string.IsNullOrWhiteSpace(todoId)) return;
        enterCoordinator?.Cancel(todoId);
        if (string.Equals(pendingScrollTodoId, todoId, StringComparison.Ordinal))
        {
            pendingScrollTodoId = null;
            lastAutoScrollTargetY = null;
        }

        if (activeEnterRows.Remove(todoId, out var binding))
        {
            ResetEnterVisuals(binding);
            if (forceLayout)
            {
                binding.Host.InvalidateMeasure();
                (TopLevel.GetTopLevel(this) as Layoutable)?.UpdateLayout();
            }
        }

        if (enterCoordinator == null || !enterCoordinator.HasActive)
            enterTimer?.Stop();
    }

    internal void CancelAllEnterEffects()
    {
        pendingScrollTodoId = null;
        lastAutoScrollTargetY = null;
        enterTimer?.Stop();
        enterCoordinator?.CancelAll();
        if (activeEnterRows.Count > 0)
        {
            foreach (var binding in activeEnterRows.Values)
                ResetEnterVisuals(binding);
            activeEnterRows.Clear();
        }
    }

    private void DisposeEnterEffects() => CancelAllEnterEffects();

    private void ScheduleScrollNewTodoIntoView(string todoId)
    {
        pendingScrollTodoId = todoId;
        lastAutoScrollTargetY = null;
        if (!this.IsAttachedToVisualTree()) return;

        TryScrollPendingTodoIntoView(forceLayout: true);
        if (pendingScrollTodoId == null || scrollPostScheduled) return;

        scrollPostScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            scrollPostScheduled = false;
            if (pendingScrollTodoId != null && this.IsAttachedToVisualTree())
                TryScrollPendingTodoIntoView(forceLayout: true);
        }, DispatcherPriority.Loaded);
    }

    private Control? FindOpenRowContainer(string todoId, out double naturalHeight)
    {
        naturalHeight = 0.0;
        if (activeEnterRows.TryGetValue(todoId, out var binding))
        {
            naturalHeight = Math.Max(binding.Host.Bounds.Height, binding.Host.NaturalHeight);
            return binding.Host;
        }

        foreach (var child in Cards.Children)
        {
            if (TryExtractTodoCard(child, out var card, out var todo) &&
                string.Equals(todo.Id, todoId, StringComparison.Ordinal))
            {
                naturalHeight = child is EnterClipDecorator host
                    ? Math.Max(host.Bounds.Height, host.NaturalHeight)
                    : card.Bounds.Height;
                return child;
            }
        }
        return null;
    }

    private bool HasExpandingEnterRow()
    {
        foreach (var binding in activeEnterRows.Values)
        {
            if (binding.Host.ExpandProgress < 1.0)
                return true;
        }
        return false;
    }

    private void TryScrollPendingTodoIntoView(bool forceLayout)
    {
        if (pendingScrollTodoId == null || !this.IsAttachedToVisualTree()) return;

        if (forceLayout)
            (TopLevel.GetTopLevel(this) as Layoutable)?.UpdateLayout();

        var targetId = pendingScrollTodoId;
        if (targetId == null || !this.IsAttachedToVisualTree()) return;

        var rowControl = FindOpenRowContainer(targetId, out double effectiveHeight);
        if (rowControl == null)
        {
            pendingScrollTodoId = null;
            lastAutoScrollTargetY = null;
            return;
        }

        double viewportHeight = Scroller.Viewport.Height > 1 ? Scroller.Viewport.Height : Scroller.Bounds.Height;
        if (viewportHeight <= 1) return;

        var origin = rowControl.TranslatePoint(new Point(0, 0), Scroller);
        if (origin is not { } topLeft) return;

        double toastOverlap = 0.0;
        var toast = UpdateToastBar.IsVisible ? UpdateToastBar : ToastBar;
        if (toast.IsVisible)
        {
            if (toast.TranslatePoint(new Point(0, 0), Scroller) is { } toastTop && toastTop.Y < viewportHeight)
                toastOverlap = Math.Max(0.0, viewportHeight - toastTop.Y);
            else
                toastOverlap = (toast.Bounds.Height > 1 ? toast.Bounds.Height : 36.0) + toast.Margin.Bottom;
        }

        double unobstructedBottom = Math.Max(1.0, viewportHeight - toastOverlap);
        double paddedBottom = Math.Max(AutoScrollTopPadding + 1.0, unobstructedBottom - AutoScrollBottomPadding);
        double rowTop = topLeft.Y;
        double currentHeight = Math.Max(rowControl.Bounds.Height, effectiveHeight);
        double rowBottom = rowTop + currentHeight;

        bool anyRowExpanding = HasExpandingEnterRow();

        double deltaY = 0.0;
        if (rowTop < 0.0)
        {
            deltaY = rowTop - AutoScrollTopPadding;
        }
        else if (rowBottom > unobstructedBottom)
        {
            deltaY = currentHeight > paddedBottom
                ? rowTop - AutoScrollTopPadding
                : rowBottom - paddedBottom;
        }

        if (Math.Abs(deltaY) > 0.5)
        {
            double maxOffset = Scroller.ScrollBarMaximum.Y;
            double nextY = Math.Clamp(Scroller.Offset.Y + deltaY, 0.0, maxOffset);
            if (Math.Abs(nextY - Scroller.Offset.Y) > 0.5)
            {
                lastAutoScrollTargetY = nextY;
                Scroller.Offset = new Vector(Scroller.Offset.X, nextY);
            }
        }

        if (!anyRowExpanding)
        {
            pendingScrollTodoId = null;
            lastAutoScrollTargetY = null;
        }
    }
}
