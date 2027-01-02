using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Core;
using FocusTodo.Desktop.Views;

namespace FocusTodo.Desktop;

public sealed class DrawerShell : IDisposable
{
    public const double DesktopMinWidth = 860;
    public const double DesktopMinHeight = 580;
    public const double EdgeHandleRestWidth = 6;
    public const double EdgeHandleHoverWidth = 10;
    public const double EdgeHandleHeight = 68;
    public const double EdgeHandleHoverHeight = 76;
    public const int EdgeHoverExpandDelayMs = 110;

    public readonly record struct DrawerGeometry(
        double Width,
        double Height,
        PixelPoint Position,
        double MinWidth,
        double MaxWidth);

    public readonly record struct EdgeHandleGeometry(
        double Width,
        double Height,
        PixelPoint Position,
        int PhysicalWidth,
        int PhysicalHeight);

    private static readonly TimeSpan TrayDoubleClickGuard = TimeSpan.FromMilliseconds(500);
    private readonly MainViewModel vm;
    private readonly DrawerStateMachine drawer;
    private readonly TimeProvider clock;
    private readonly DrawerSlideController slideController;
    private readonly HiddenMemoryTrimmer memoryTrimmer;
    private readonly bool ownsMemoryTrimmer;
    private readonly DispatcherTimer slideTimer = new() { Interval = TimeSpan.FromMilliseconds(8) };
    private readonly object saveLock = new();
    private readonly HashSet<Task> pendingSaves = [];
    private readonly TranslateTransform drawerTranslate = new();
    private readonly Grid contentGrid;
    private readonly Grid drawerHost;
    private readonly Border drawerHotZone;
    private readonly Border drawerSurface;
    private Point? lastDrawerPointerPos;
    private Point? collapsePointerAnchor;
    private bool suppressSurfaceReentryUntilExit;
    private long? lastTrayRestoreStamp;
    private readonly Ellipse dot = new()
    {
        Width = 4,
        Height = 4,
        Fill = Brush.Parse("#FBBF24"),
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly Border edgeGripBar = new()
    {
        Width = 2,
        Height = 20,
        CornerRadius = new(1),
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly Border edgePill;
    private readonly IDisposable? edgeWin32Hook;
    private ITimer? edgeHoverTimer;
    private bool edgeHovered;
    private bool applyingEdgeBounds;
    private bool edgeRealignScheduled;
    private readonly Border grip = new()
    {
        Width = 6, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left,
        Cursor = new Cursor(StandardCursorType.SizeWestEast)
    };
    private readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private DrawerState previous;
    private bool? configuredForDrawer;
    private bool applying;
    private bool settling;
    private bool draggingGrip;
    private int? draggedDrawerWidth;
    private int transitionVersion;
    private bool disposed;
    private bool effectivelyVisible;

    public bool IsEffectivelyVisible => Volatile.Read(ref effectivelyVisible);
    public event Action<bool>? VisibilityChanged;

    private void SetEffectivelyVisible(bool visible)
    {
        bool changed = Volatile.Read(ref effectivelyVisible) != visible;
        Volatile.Write(ref effectivelyVisible, visible);
        if (visible) memoryTrimmer.NotifyVisible();
        else memoryTrimmer.NotifyHidden();
        if (changed) VisibilityChanged?.Invoke(visible);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint pt);

    public Window Edge { get; } = new()
    {
        MinWidth = 1,
        MinHeight = 1,
        Width = EdgeHandleRestWidth,
        MaxWidth = EdgeHandleRestWidth,
        Height = EdgeHandleHeight,
        MaxHeight = EdgeHandleHeight,
        ShowInTaskbar = false,
        Topmost = true,
        ShowActivated = false,
        SystemDecorations = SystemDecorations.None,
        CanResize = false,
        Background = Brushes.Transparent,
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent]
    };

    public Window Main { get; } = new() { Title = "Focus Todo", ShowActivated = false };
    public MainView View { get; }
    public Border DrawerSurface => drawerSurface;
    public Platform.IMotionPreference MotionPreference { get; set; }
    public DrawerSlidePhase SlidePhase => slideController.Phase;
    public double SlideProgress => slideController.Progress;
    public DrawerSlideFrame CurrentSlideFrame => slideController.Evaluate(EffectiveDrawerWidth());

    public DrawerShell(
        MainViewModel vm,
        DrawerStateMachine drawer,
        TimeProvider? clock = null,
        Platform.IMotionPreference? motionPreference = null,
        HiddenMemoryTrimmer? memoryTrimmer = null)
    {
        this.vm = vm;
        this.drawer = drawer;
        this.clock = clock ?? drawer.Clock;
        MotionPreference = motionPreference ?? new Platform.WindowsMotionPreference();
        ownsMemoryTrimmer = memoryTrimmer == null;
        this.memoryTrimmer = memoryTrimmer ?? new HiddenMemoryTrimmer(this.clock);
        slideController = new DrawerSlideController(this.clock, OnSlideCollapseCompleted);
        slideTimer.Tick += (_, _) => StepSlideAnimation();

        var indicatorStack = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { dot, edgeGripBar }
        };
        edgePill = new Border
        {
            Name = "EdgeHandlePill",
            Width = EdgeHandleRestWidth,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new(6, 0, 0, 6),
            BorderThickness = new(1, 1, 0, 1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = indicatorStack
        };
        Edge.Content = edgePill;
        edgeWin32Hook = Platform.EdgeHandleWin32.Attach(Edge, ScheduleEdgeRealign);
        dot.IsVisible = vm.NeedsCount != 0;
        UpdateEdgeVisual();

        vm.PropertyChanged += OnModelChanged;
        Edge.PointerEntered += (_, _) => OnEdgePointerEntered();
        Edge.PointerExited += (_, _) => OnEdgePointerExited();
        Edge.PointerPressed += (_, _) =>
        {
            CancelEdgeHoverTimer();
            SetEdgeHovered(false);
            drawer.Enter();
        };
        Edge.ScalingChanged += (_, _) =>
        {
            if (disposed || !Edge.IsVisible || applyingEdgeBounds) return;
            ApplyEdgeGeometry();
            ScheduleEdgeRealign();
        };
        Edge.PositionChanged += (_, _) =>
        {
            if (disposed || !Edge.IsVisible || applyingEdgeBounds) return;
            if (IsEdgeGeometryDrifted())
                ScheduleEdgeRealign();
        };
        Edge.SizeChanged += (_, _) =>
        {
            if (disposed || !Edge.IsVisible || applyingEdgeBounds) return;
            if (IsEdgeGeometryDrifted())
                ScheduleEdgeRealign();
        };
        try { Main.Icon = Platform.DesktopIntegration.CreateAppIcon(); }
        catch { /* Headless or platform without bitmap icon support. */ }
        View = new MainView(vm, drawer, this.clock);
        contentGrid = new Grid { Children = { View, grip } };
        drawerHotZone = new Border
        {
            Name = "DrawerEdgeHotZone",
            Width = EdgeHandleHoverWidth,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
            IsVisible = false
        };
        drawerSurface = new Border
        {
            Name = "DrawerSurface",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RenderTransform = drawerTranslate
        };
        drawerSurface.Bind(Border.BackgroundProperty, drawerSurface.GetResourceObservable("BgCanvas"));
        drawerSurface.Bind(Border.BorderBrushProperty, drawerSurface.GetResourceObservable("PopoverBorder"));
        drawerHost = new Grid
        {
            Name = "DrawerHost",
            ClipToBounds = true,
            Background = null,
            Children = { drawerHotZone, drawerSurface }
        };
        Main.Content = contentGrid;
        drawerSurface.PointerEntered += (_, e) => OnDrawerPointerEntered(e);
        drawerSurface.PointerExited += (_, _) => OnDrawerSurfacePointerExited();
        drawerSurface.AddHandler(InputElement.PointerPressedEvent, OnDrawerSurfacePointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        drawerHotZone.PointerEntered += (_, e) => OnDrawerPointerEntered(e);
        drawerHotZone.PointerExited += (_, _) => OnDrawerHotZonePointerExited();
        drawerHotZone.PointerPressed += (_, _) => OnDrawerHotZonePressed();
        Main.AddHandler(InputElement.PointerMovedEvent, OnMainPointerMoved,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        Main.PointerExited += (_, _) => OnMainPointerExited();

        bool useWin32Cursor = false;
        double grabOffsetPx = 0;
        int dragRightEdgePx = 0;
        double dragScale = 1.0;

        grip.PointerPressed += (_, e) =>
        {
            if (previous is not (DrawerState.Expanded or DrawerState.Pinned)) return;
            draggingGrip = true;
            var screen = Screen;
            dragRightEdgePx = screen.WorkingArea.Right;
            dragScale = screen.Scaling > 0 && double.IsFinite(screen.Scaling) ? screen.Scaling : 1.0;
            if (TryGetWin32CursorX(out var cursorX))
            {
                useWin32Cursor = true;
                grabOffsetPx = cursorX - Main.Position.X;
            }
            else
            {
                useWin32Cursor = false;
                grabOffsetPx = e.GetPosition(Main).X * dragScale;
            }
            e.Pointer.Capture(grip);
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!draggingGrip || e.Pointer.Captured != grip) return;
            double cursorX = useWin32Cursor && TryGetWin32CursorX(out var win32X)
                ? win32X
                : Main.Position.X + e.GetPosition(Main).X * dragScale;
            var desiredWidth = (dragRightEdgePx - (cursorX - grabOffsetPx)) / dragScale;
            ResizeDrawer(desiredWidth);
        };
        grip.PointerReleased += (_, e) =>
        {
            draggingGrip = false;
            if (e.Pointer.Captured == grip) e.Pointer.Capture(null);
            if (draggedDrawerWidth != null) ScheduleSave();
        };
        grip.PointerCaptureLost += (_, _) => draggingGrip = false;

        Main.SizeChanged += (_, _) => ScheduleDesktopGeometrySave();
        Main.PositionChanged += (_, _) => ScheduleDesktopGeometrySave();
        Main.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Window.OffScreenMarginProperty)
                View.UpdateWindowChrome(Main.WindowState, Main.OffScreenMargin);
            if (e.Property == Window.WindowStateProperty && !disposed)
            {
                if (Main.WindowState == WindowState.Minimized)
                    SetEffectivelyVisible(false);
                else if (drawer.State != DrawerState.Collapsed)
                    SetEffectivelyVisible(true);
            }
        };
        save.Tick += async (_, _) => await RememberAsync();
    }

    private bool TryGetWin32CursorX(out int x)
    {
        if (OperatingSystem.IsWindows() &&
            Main.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle &&
            handle.Handle != 0 &&
            GetCursorPos(out var pt))
        {
            x = pt.X;
            return true;
        }
        x = 0;
        return false;
    }

    public static DrawerGeometry ComputeDrawerGeometry(
        double requestedWidth,
        PixelRect workingArea,
        double scaling,
        bool fallbackNonPositiveToDefault = true)
    {
        var safeScale = scaling > 0 && double.IsFinite(scaling) ? scaling : 1.0;
        var availableWidth = Math.Max(1, workingArea.Width / safeScale);
        var availableHeight = Math.Max(1, workingArea.Height / safeScale);
        var minWidth = Math.Min(DesktopSettings.MinDrawerWidth, availableWidth);
        var maxWidth = Math.Max(minWidth, Math.Min(DesktopSettings.MaxDrawerWidth, availableWidth));
        double target;
        if (!double.IsFinite(requestedWidth))
            target = DesktopSettings.DefaultDrawerWidth;
        else if (requestedWidth <= 0 && fallbackNonPositiveToDefault)
            target = DesktopSettings.DefaultDrawerWidth;
        else
            target = requestedWidth;
        var width = Math.Clamp(Math.Round(target), minWidth, maxWidth);
        var physicalWidth = (int)Math.Round(width * safeScale);
        var position = new PixelPoint(workingArea.Right - physicalWidth, workingArea.Y);
        return new DrawerGeometry(width, availableHeight, position, minWidth, maxWidth);
    }

    public static EdgeHandleGeometry ComputeEdgeHandleGeometry(
        bool hovered,
        PixelRect workingArea,
        double scaling)
    {
        var safeScale = scaling > 0 && double.IsFinite(scaling) ? scaling : 1.0;
        var width = hovered ? EdgeHandleHoverWidth : EdgeHandleRestWidth;
        var height = hovered ? EdgeHandleHoverHeight : EdgeHandleHeight;
        var physicalWidth = Math.Max(1, (int)Math.Round(width * safeScale));
        var physicalHeight = Math.Max(1, (int)Math.Round(height * safeScale));
        var position = new PixelPoint(
            workingArea.Right - physicalWidth,
            workingArea.Y + (workingArea.Height - physicalHeight) / 2);
        return new EdgeHandleGeometry(width, height, position, physicalWidth, physicalHeight);
    }

    public void SetEdgeHovered(bool hovered)
    {
        if (disposed || edgeHovered == hovered) return;
        edgeHovered = hovered;
        UpdateEdgeVisual();
        ApplyEdgeGeometry();
    }

    private void OnEdgePointerEntered()
    {
        if (disposed || previous != DrawerState.Collapsed || drawer.IsDesktopMode) return;
        SetEdgeHovered(true);
        CancelEdgeHoverTimer();
        ITimer? pending = null;
        pending = clock.CreateTimer(_ =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (disposed || edgeHoverTimer != pending) return;
                CancelEdgeHoverTimer();
                if (previous == DrawerState.Collapsed && !drawer.IsDesktopMode)
                    drawer.Enter();
            });
        }, null, TimeSpan.FromMilliseconds(EdgeHoverExpandDelayMs), Timeout.InfiniteTimeSpan);
        edgeHoverTimer = pending;
    }

    private void OnEdgePointerExited()
    {
        CancelEdgeHoverTimer();
        SetEdgeHovered(false);
    }

    private void CancelEdgeHoverTimer()
    {
        edgeHoverTimer?.Dispose();
        edgeHoverTimer = null;
    }

    private void UpdateEdgeVisual()
    {
        bool light = vm.Settings.Theme == "light";
        edgePill.Width = edgeHovered ? EdgeHandleHoverWidth : EdgeHandleRestWidth;
        edgeGripBar.Height = edgeHovered ? 26 : 20;
        if (edgeHovered)
        {
            edgePill.Background = Brush.Parse(light ? "#F02563EB" : "#EB4E8CFF");
            edgePill.BorderBrush = Brush.Parse("#88FFFFFF");
            edgeGripBar.Background = Brush.Parse("#F5FFFFFF");
        }
        else if (light)
        {
            edgePill.Background = Brush.Parse("#D62B4570");
            edgePill.BorderBrush = Brush.Parse("#55FFFFFF");
            edgeGripBar.Background = Brush.Parse("#D9FFFFFF");
        }
        else
        {
            edgePill.Background = Brush.Parse("#D91E2A3D");
            edgePill.BorderBrush = Brush.Parse("#785E9EFF");
            edgeGripBar.Background = Brush.Parse("#C49FC4FF");
        }
    }

    private double EffectiveEdgeScaling(Screen screen)
    {
        var scale = Edge.RenderScaling;
        if (scale > 0 && double.IsFinite(scale)) return scale;
        return screen.Scaling > 0 && double.IsFinite(screen.Scaling) ? screen.Scaling : 1.0;
    }

    private bool IsEdgeGeometryDrifted()
    {
        var screen = Screen;
        var geo = ComputeEdgeHandleGeometry(edgeHovered, screen.WorkingArea, EffectiveEdgeScaling(screen));
        if (Math.Abs(Edge.Width - geo.Width) > 0.5 || Math.Abs(Edge.Height - geo.Height) > 0.5)
            return true;
        if (Edge.Position != geo.Position)
            return true;
        if (Platform.EdgeHandleWin32.TryGetNativeRect(Edge, out var rect))
        {
            if (rect.Left != geo.Position.X ||
                rect.Top != geo.Position.Y ||
                rect.Right != geo.Position.X + geo.PhysicalWidth ||
                rect.Bottom != geo.Position.Y + geo.PhysicalHeight)
                return true;
        }
        return false;
    }

    private void ScheduleEdgeRealign()
    {
        if (disposed || edgeRealignScheduled) return;
        edgeRealignScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            edgeRealignScheduled = false;
            if (disposed || previous != DrawerState.Collapsed || drawer.IsDesktopMode || !Edge.IsVisible)
                return;
            if (IsEdgeGeometryDrifted())
                ApplyEdgeGeometry();
        }, DispatcherPriority.Background);
    }

    private EdgeHandleGeometry ApplyEdgeGeometry()
    {
        var screen = Screen;
        var geo = ComputeEdgeHandleGeometry(edgeHovered, screen.WorkingArea, EffectiveEdgeScaling(screen));
        applyingEdgeBounds = true;
        try
        {
            edgePill.Width = geo.Width;
            Edge.MinWidth = 1;
            Edge.MinHeight = 1;
            Edge.MaxWidth = double.PositiveInfinity;
            Edge.MaxHeight = double.PositiveInfinity;
            Edge.Width = geo.Width;
            Edge.Height = geo.Height;
            Edge.MaxWidth = geo.Width;
            Edge.MaxHeight = geo.Height;
            // Avalonia Win32's Position setter re-queries the monitor DPI, overwriting the
            // scale from WM_DPICHANGED. SetWindowPos already moves and sizes the HWND together.
            if (edgeWin32Hook == null) Edge.Position = geo.Position;
            Platform.EdgeHandleWin32.EnforceNativeBounds(Edge, geo.Position, geo.PhysicalWidth, geo.PhysicalHeight);
        }
        finally
        {
            applyingEdgeBounds = false;
        }
        return geo;
    }

    private void HideEdge()
    {
        CancelEdgeHoverTimer();
        if (edgeHovered)
        {
            edgeHovered = false;
            UpdateEdgeVisual();
        }
        Edge.Hide();
    }

    private void ShowEdge()
    {
        CancelEdgeHoverTimer();
        edgeHovered = false;
        UpdateEdgeVisual();
        var edgeGeo = ApplyEdgeGeometry();
        Edge.Show();
        // Re-assert exact slim Win32 bounds after Show() so SetWindowPlacement cannot stretch or drift Edge.
        Platform.EdgeHandleWin32.EnforceNativeBounds(
            Edge, edgeGeo.Position, edgeGeo.PhysicalWidth, edgeGeo.PhysicalHeight);
    }

    private static bool IsSamePointerPosition(Point a, Point b) =>
        Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5;

    private static bool IsVisualHit(Visual? source, Visual target) =>
        source != null && (ReferenceEquals(source, target) || source.GetVisualAncestors().Contains(target));

    private void ClearCollapsePointerSuppression()
    {
        collapsePointerAnchor = null;
        suppressSurfaceReentryUntilExit = false;
    }

    private void OnDrawerPointerEntered(PointerEventArgs e)
    {
        if (disposed || drawer.IsDesktopMode) return;
        // Sliding DrawerSurface away from a stationary cursor synthesizes PointerEntered on DrawerEdgeHotZone;
        // during collapse, only a real PointerMoved or PointerPressed should reverse back to Expanding.
        if (slideController.Phase == DrawerSlidePhase.Collapsing) return;
        lastDrawerPointerPos = e.GetPosition(Main);
        drawer.Enter();
    }

    private void OnDrawerSurfacePointerExited()
    {
        if (disposed || drawer.IsDesktopMode) return;
        if (slideController.Phase == DrawerSlidePhase.Collapsing)
        {
            suppressSurfaceReentryUntilExit = false;
            return;
        }
        OnDrawerPointerExited();
    }

    private void OnDrawerHotZonePointerExited()
    {
        if (disposed || drawer.IsDesktopMode) return;
        if (slideController.Phase == DrawerSlidePhase.Collapsing) return;
        OnDrawerPointerExited();
    }

    private void OnDrawerPointerExited()
    {
        if (drawerSurface.IsPointerOver || drawerHotZone.IsPointerOver) return;
        lastDrawerPointerPos = null;
        drawer.Leave();
    }

    private void OnMainPointerExited()
    {
        if (disposed || drawer.IsDesktopMode) return;
        lastDrawerPointerPos = null;
        if (slideController.Phase == DrawerSlidePhase.Collapsing)
            ClearCollapsePointerSuppression();
    }

    private void OnMainPointerMoved(object? sender, PointerEventArgs e)
    {
        if (disposed || drawer.IsDesktopMode) return;
        var pos = e.GetPosition(Main);
        var source = e.Source as Visual;
        bool hitHotZone = IsVisualHit(source, drawerHotZone);
        bool hitSurface = !hitHotZone && IsVisualHit(source, drawerSurface);
        lastDrawerPointerPos = hitHotZone || hitSurface ? pos : null;

        if (slideController.Phase != DrawerSlidePhase.Collapsing) return;
        if (collapsePointerAnchor is { } anchor && IsSamePointerPosition(pos, anchor)) return;

        if (hitSurface && suppressSurfaceReentryUntilExit)
        {
            collapsePointerAnchor = pos;
            return;
        }

        collapsePointerAnchor = null;
        if (hitHotZone || hitSurface)
            drawer.Enter();
    }

    private void OnDrawerSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (disposed || drawer.IsDesktopMode) return;
        if (drawer.State != DrawerState.Collapsed) return;
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(true)?.Name == "DrawerHideButton")
            return;
        drawer.Enter();
    }

    private void OnDrawerHotZonePressed()
    {
        if (disposed || drawer.IsDesktopMode) return;
        drawer.Enter();
    }

    private double EffectiveDrawerWidth() =>
        double.IsFinite(Main.Width) && Main.Width > 0 ? Main.Width : vm.Settings.DrawerWidth;

    private void EnsureSlideTimerRunning()
    {
        if (!disposed && !slideTimer.IsEnabled)
            slideTimer.Start();
    }

    private void StopSlideTimer() => slideTimer.Stop();

    private void ApplySlideFrame()
    {
        var frame = slideController.Evaluate(EffectiveDrawerWidth());
        drawerTranslate.X = frame.OffsetX;
        drawerSurface.Opacity = frame.Opacity;
    }

    public void StepSlideAnimation()
    {
        if (disposed) return;
        slideController.Tick();
        if (disposed) return;
        ApplySlideFrame();
        if (!slideController.IsAnimating)
            StopSlideTimer();
    }

    private void OnSlideCollapseCompleted()
    {
        StopSlideTimer();
        ClearCollapsePointerSuppression();
        lastDrawerPointerPos = null;
        if (disposed || drawer.State != DrawerState.Collapsed || drawer.IsDesktopMode)
            return;
        Main.Hide();
        ShowEdge();
        SetEffectivelyVisible(false);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(vm.NeedsCount)) dot.IsVisible = vm.NeedsCount != 0;
        else if (e.PropertyName == nameof(vm.Settings))
        {
            drawer.CollapseDelayMs = vm.Settings.DrawerCollapseDelayMs;
            UpdateEdgeVisual();
        }
    }

    public void Start(string? mode = null)
    {
        drawer.CollapseDelayMs = vm.Settings.DrawerCollapseDelayMs;
        drawer.InitializePin(vm.Settings.Pinned);
        var effective = mode ?? vm.Settings.DefaultWindowMode;
        if (effective == "expanded") drawer.ShowDrawer();
        else if (effective == "drawer")
        {
            if (vm.Settings.Pinned) drawer.ShowDrawer();
        }
        else drawer.ShowDesktop();
        drawer.Changed += Apply;
        ApplyState(isInitial: true);
    }

    public void ShowDesktopAndActivate()
    {
        drawer.ShowDesktop();
        RestoreAndActivate();
    }

    public void ToggleDesktopAndDrawer()
    {
        if (drawer.State == DrawerState.Collapsed)
        {
            if (drawer.IsDesktopMode) drawer.ShowDrawer();
            else drawer.ShowDesktop();
        }
        else
        {
            drawer.ToggleWide();
        }
        RestoreAndActivate();
    }

    public void RestoreAndActivate()
    {
        SetEffectivelyVisible(true);
        if (drawer.State == DrawerState.Collapsed) drawer.Show();
        if (Main.WindowState == WindowState.Minimized) Main.WindowState = WindowState.Normal;
        if (!Main.IsVisible) Main.Show();
        Main.Activate();
    }

    public void HandleTrayClick()
    {
        if (drawer.State == DrawerState.Collapsed || !Main.IsVisible || Main.WindowState == WindowState.Minimized)
        {
            RestoreAndActivate();
            lastTrayRestoreStamp = clock.GetTimestamp();
            return;
        }
        if (lastTrayRestoreStamp is { } restored && clock.GetElapsedTime(restored) < TrayDoubleClickGuard)
        {
            RestoreAndActivate();
            return;
        }
        if (drawer.IsDesktopMode)
        {
            if (Main.IsActive)
            {
                lastTrayRestoreStamp = null;
                drawer.HideToTray();
            }
            else
            {
                RestoreAndActivate();
                lastTrayRestoreStamp = clock.GetTimestamp();
            }
        }
        else
        {
            lastTrayRestoreStamp = null;
            drawer.ToggleVisibility();
        }
    }

    public void ToggleFromHotkey()
    {
        if (drawer.State == DrawerState.Collapsed || !Main.IsVisible || Main.WindowState == WindowState.Minimized)
            RestoreAndActivate();
        else
            drawer.ToggleVisibility();
    }

    public void ResizeDrawer(double width)
    {
        if (disposed || previous is not (DrawerState.Expanded or DrawerState.Pinned)) return;
        if (!double.IsFinite(width)) return;
        var geo = Dock(width, fallbackNonPositiveToDefault: false);
        if (slideController.IsAnimating) ApplySlideFrame();
        draggedDrawerWidth = DesktopSettings.ClampInteractiveDrawerWidth(geo.Width);
        ScheduleSave();
    }

    private void ScheduleDesktopGeometrySave()
    {
        if (applying || settling || disposed || !Main.IsVisible) return;
        if (previous != DrawerState.WideWindow || Main.WindowState != WindowState.Normal) return;
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        if (disposed) return;
        save.Stop();
        save.Start();
    }

    public async Task FlushAsync()
    {
        if (!disposed)
            await RememberAsync(force: true);
        while (true)
        {
            Task[] snapshot;
            lock (saveLock)
            {
                if (pendingSaves.Count == 0) return;
                snapshot = [.. pendingSaves];
            }
            await Task.WhenAll(snapshot);
        }
    }

    private Task RememberAsync(bool force = false)
    {
        if (disposed) return Task.CompletedTask;
        var task = RememberCoreAsync(force);
        if (!task.IsCompleted)
        {
            lock (saveLock) pendingSaves.Add(task);
            _ = task.ContinueWith(static (t, state) =>
            {
                var shell = (DrawerShell)state!;
                lock (shell.saveLock) shell.pendingSaves.Remove(t);
            }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return task;
    }

    private async Task RememberCoreAsync(bool force = false)
    {
        save.Stop();
        if (disposed) return;
        var settings = vm.Settings with { Pinned = drawer.Pinned };
        if (previous == DrawerState.WideWindow && Main.IsVisible && Main.WindowState == WindowState.Normal &&
            double.IsFinite(Main.Width) && double.IsFinite(Main.Height) &&
            Main.Width >= DesktopMinWidth && Main.Height >= DesktopMinHeight)
        {
            settings = settings with
            {
                WideX = Main.Position.X,
                WideY = Main.Position.Y,
                WideWidth = (int)Math.Round(Main.Width),
                WideHeight = (int)Math.Round(Main.Height)
            };
        }
        if (draggedDrawerWidth is int explicitDrawerWidth)
        {
            settings = settings with { DrawerWidth = DesktopSettings.ClampInteractiveDrawerWidth(explicitDrawerWidth) };
            draggedDrawerWidth = null;
        }
        if (!force && settings == vm.Settings) return;
        try { await vm.SaveSettingsAsync(settings).ConfigureAwait(false); }
        catch (Exception e)
        {
            if (!disposed) Dispatcher.UIThread.Post(() => View.Report(e));
        }
    }

    private Screen Screen => Main.Screens.Primary ?? Main.Screens.All.First();

    private DrawerGeometry Dock(double width, bool fallbackNonPositiveToDefault = true)
    {
        var geo = ComputeDrawerGeometry(width, Screen.WorkingArea, Screen.Scaling, fallbackNonPositiveToDefault);
        ApplyDrawerGeometry(geo);
        return geo;
    }

    private void ApplyDrawerGeometry(DrawerGeometry geo)
    {
        Main.MinWidth = geo.MinWidth;
        Main.MaxWidth = geo.MaxWidth;
        Main.MinHeight = 0;
        Main.Width = geo.Width;
        Main.Height = geo.Height;
        Main.Position = geo.Position;
    }

    private void AttachDesktopContent()
    {
        if (ReferenceEquals(Main.Content, contentGrid)) return;
        Main.Content = null;
        if (ReferenceEquals(drawerSurface.Child, contentGrid))
            drawerSurface.Child = null;
        Main.Content = contentGrid;
    }

    private void AttachDrawerContent()
    {
        if (ReferenceEquals(Main.Content, drawerHost)) return;
        Main.Content = null;
        if (!ReferenceEquals(drawerSurface.Child, contentGrid))
            drawerSurface.Child = contentGrid;
        Main.Content = drawerHost;
    }

    private void ConfigureDesktopWindow()
    {
        Main.WindowState = WindowState.Normal;
        if (configuredForDrawer != false)
        {
            AttachDesktopContent();
            Main.TransparencyLevelHint = [WindowTransparencyLevel.None];
            Main.ClearValue(Window.BackgroundProperty);
            Main.MaxWidth = double.PositiveInfinity;
            Main.ExtendClientAreaToDecorationsHint = true;
            Main.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            Main.ExtendClientAreaTitleBarHeightHint = -1;
            Main.SystemDecorations = SystemDecorations.Full;
            Main.CanResize = true;
            Main.Topmost = false;
            Main.ShowInTaskbar = true;
            Main.MinWidth = DesktopMinWidth;
            Main.MinHeight = DesktopMinHeight;
            grip.IsVisible = false;
            drawerHotZone.IsVisible = false;
            drawerSurface.BorderThickness = new Thickness(0);
            configuredForDrawer = false;
        }
    }

    private void ConfigureDrawerWindow()
    {
        Main.WindowState = WindowState.Normal;
        if (configuredForDrawer != true)
        {
            AttachDrawerContent();
            // Relax desktop constraints before changing WindowState / decorations so WM_GETMINMAXINFO never clamps to 860.
            Main.MinWidth = 0;
            Main.MinHeight = 0;
            Main.MaxWidth = double.PositiveInfinity;
            Main.ExtendClientAreaToDecorationsHint = false;
            Main.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.Default;
            Main.ExtendClientAreaTitleBarHeightHint = 0;
            Main.SystemDecorations = SystemDecorations.None;
            Main.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            Main.Background = Brushes.Transparent;
            Main.CanResize = false;
            Main.Topmost = true;
            Main.ShowInTaskbar = false;
            grip.IsVisible = true;
            drawerHotZone.IsVisible = true;
            drawerSurface.BorderThickness = new Thickness(1, 0, 0, 0);
            configuredForDrawer = true;
        }
    }

    private void Apply() => ApplyState(isInitial: false);

    private void ApplyState(bool isInitial)
    {
        if (disposed) return;
        var version = ++transitionVersion;
        applying = true;
        settling = true;
        draggingGrip = false;
        save.Stop();
        _ = RememberAsync();
        var old = previous;
        previous = drawer.State;
        var area = Screen.WorkingArea;
        var scale = Screen.Scaling > 0 && double.IsFinite(Screen.Scaling) ? Screen.Scaling : 1.0;

        if (previous == DrawerState.Collapsed)
        {
            bool animateDrawerCollapse = !isInitial
                && !drawer.IsDesktopMode
                && old is DrawerState.Expanded or DrawerState.Pinned;
            if (animateDrawerCollapse)
            {
                slideController.BeginCollapse(MotionPreference.PrefersReducedMotion);
                if (slideController.IsAnimating)
                {
                    collapsePointerAnchor = lastDrawerPointerPos;
                    suppressSurfaceReentryUntilExit = drawerSurface.IsPointerOver;
                    ApplySlideFrame();
                    EnsureSlideTimerRunning();
                }
            }
            else
            {
                StopSlideTimer();
                ClearCollapsePointerSuppression();
                lastDrawerPointerPos = null;
                slideController.SnapTo(visible: false);
                drawerTranslate.X = 0;
                drawerSurface.Opacity = 1.0;
                Main.Hide();
                if (drawer.IsDesktopMode)
                    HideEdge();
                else
                    ShowEdge();
                SetEffectivelyVisible(false);
            }
        }
        else if (previous == DrawerState.WideWindow)
        {
            SetEffectivelyVisible(true);
            StopSlideTimer();
            ClearCollapsePointerSuppression();
            lastDrawerPointerPos = null;
            slideController.SnapTo(visible: true);
            drawerTranslate.X = 0;
            drawerSurface.Opacity = 1.0;
            HideEdge();
            ConfigureDesktopWindow();

            var settings = vm.Settings;
            Main.Width = Math.Max(DesktopMinWidth, settings.WideWidth);
            Main.Height = Math.Max(DesktopMinHeight, settings.WideHeight);
            var saved = settings.WideX is int x && settings.WideY is int y ? new PixelPoint(x, y) : (PixelPoint?)null;
            Main.Position = saved is { } p && Main.Screens.ScreenFromPoint(p) != null ? p :
                new(area.X + Math.Max(0, (area.Width - (int)Math.Round(Main.Width * scale)) / 2),
                    area.Y + Math.Max(0, (area.Height - (int)Math.Round(Main.Height * scale)) / 2));
            View.UpdateWindowChrome(Main.WindowState, Main.OffScreenMargin);
            Main.Show();
        }
        else
        {
            SetEffectivelyVisible(true);
            ClearCollapsePointerSuppression();
            HideEdge();
            bool alreadyVisibleDrawer = !isInitial && Main.IsVisible && configuredForDrawer == true &&
                (old is DrawerState.Expanded or DrawerState.Pinned || slideController.Phase == DrawerSlidePhase.Collapsing);

            if (!alreadyVisibleDrawer)
            {
                ConfigureDrawerWindow();
                var geo = Dock(vm.Settings.DrawerWidth);
                View.UpdateWindowChrome(Main.WindowState, Main.OffScreenMargin);

                if (!isInitial && old == DrawerState.Collapsed)
                {
                    slideController.BeginExpand(MotionPreference.PrefersReducedMotion);
                }
                else
                {
                    StopSlideTimer();
                    slideController.SnapTo(visible: true);
                }

                // Apply initial slide frame BEFORE Main.Show() to prevent any Win32 opaque flash frame.
                ApplySlideFrame();
                Main.Show();
                // Re-assert position after Show() in case Win32 SetWindowPlacement restored a stale NormalPosition.
                Main.Position = geo.Position;
                if (slideController.IsAnimating)
                    EnsureSlideTimerRunning();
                else
                    StopSlideTimer();
            }
            else if (old == DrawerState.Collapsed)
            {
                // Mid-collapse reversal: smoothly reverse from exact current progress without hiding/re-showing Main.
                slideController.BeginExpand(MotionPreference.PrefersReducedMotion);
                ApplySlideFrame();
                if (slideController.IsAnimating)
                    EnsureSlideTimerRunning();
                else
                    StopSlideTimer();
            }
        }

        applying = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (disposed || transitionVersion != version) return;
            if (previous is DrawerState.Expanded or DrawerState.Pinned && !draggingGrip)
            {
                var settled = ComputeDrawerGeometry(vm.Settings.DrawerWidth, Screen.WorkingArea, Screen.Scaling);
                ApplyDrawerGeometry(settled);
                if (slideController.IsAnimating) ApplySlideFrame();
            }
            else if (previous == DrawerState.Collapsed && !drawer.IsDesktopMode && Edge.IsVisible)
            {
                ApplyEdgeGeometry();
            }
            settling = false;
        }, DispatcherPriority.Loaded);
    }

    public void QuickAdd()
    {
        RestoreAndActivate();
        View.FocusQuickAdd();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        transitionVersion++;
        draggingGrip = false;
        StopSlideTimer();
        slideController.SnapTo(visible: false);
        CancelEdgeHoverTimer();
        if (ownsMemoryTrimmer) memoryTrimmer.Dispose();
        vm.PropertyChanged -= OnModelChanged;
        drawer.Changed -= Apply;
        View.Detach();
        save.Stop();
        edgeWin32Hook?.Dispose();
        Edge.Close();
        Main.Close();
        DrainPendingSavesSync();
    }

    private void DrainPendingSavesSync()
    {
        var deadline = Environment.TickCount64 + 5000;
        while (true)
        {
            Task[] snapshot;
            lock (saveLock)
            {
                if (pendingSaves.Count == 0) return;
                snapshot = [.. pendingSaves];
            }
            var remaining = (int)Math.Max(1, deadline - Environment.TickCount64);
            try
            {
                if (!Task.WhenAll(snapshot).Wait(remaining)) return;
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); return; }
        }
    }
}
