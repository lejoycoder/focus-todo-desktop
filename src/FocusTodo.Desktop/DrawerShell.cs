using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using FocusTodo.Core;
using FocusTodo.Desktop.Views;

namespace FocusTodo.Desktop;

public sealed class DrawerShell : IDisposable
{
    public const double DesktopMinWidth = 860;
    public const double DesktopMinHeight = 580;

    public readonly record struct DrawerGeometry(
        double Width,
        double Height,
        PixelPoint Position,
        double MinWidth,
        double MaxWidth);

    private static readonly TimeSpan TrayDoubleClickGuard = TimeSpan.FromMilliseconds(500);
    private readonly MainViewModel vm;
    private readonly DrawerStateMachine drawer;
    private readonly TimeProvider clock;
    private long? lastTrayRestoreStamp;
    private readonly Ellipse dot = new() { Width = 6, Height = 6, Fill = Brush.Parse("#EBB047") };
    private readonly Border grip = new()
    {
        Width = 6, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left,
        Cursor = new Cursor(StandardCursorType.SizeWestEast)
    };
    private readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private DrawerState previous;
    private bool applying;
    private bool settling;
    private bool draggingGrip;
    private int? draggedDrawerWidth;
    private int transitionVersion;
    private bool disposed;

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
        Width = 8, Height = 96, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
        SystemDecorations = SystemDecorations.None, CanResize = false,
        Background = Brushes.Transparent, TransparencyLevelHint = [WindowTransparencyLevel.Transparent]
    };

    public Window Main { get; } = new() { Title = "Focus Todo", ShowActivated = false };
    public MainView View { get; }

    public DrawerShell(MainViewModel vm, DrawerStateMachine drawer, TimeProvider? clock = null)
    {
        this.vm = vm;
        this.drawer = drawer;
        this.clock = clock ?? drawer.Clock;
        Edge.Content = new Border
        {
            Background = Brush.Parse("#CC4E8CFF"), CornerRadius = new(6, 0, 0, 6),
            BorderBrush = Brush.Parse("#44FFFFFF"), BorderThickness = new(1, 1, 0, 1),
            Child = dot
        };
        dot.IsVisible = vm.NeedsCount != 0;
        vm.PropertyChanged += OnModelChanged;
        Edge.PointerEntered += (_, _) => drawer.Enter();
        Edge.PointerPressed += (_, _) => drawer.Enter();
        try { Main.Icon = Platform.DesktopIntegration.CreateAppIcon(); }
        catch { /* Headless or platform without bitmap icon support. */ }
        View = new MainView(vm, drawer);
        Main.Content = new Grid { Children = { View, grip } };
        Main.PointerEntered += (_, _) => drawer.Enter();
        Main.PointerExited += (_, _) => drawer.Leave();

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

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(vm.NeedsCount)) dot.IsVisible = vm.NeedsCount != 0;
        else if (e.PropertyName == nameof(vm.Settings)) drawer.CollapseDelayMs = vm.Settings.DrawerCollapseDelayMs;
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
        Apply();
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

    public Task FlushAsync() => RememberAsync(force: true);

    private async Task RememberAsync(bool force = false)
    {
        save.Stop();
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
        try { await vm.SaveSettingsAsync(settings); }
        catch (Exception e) { View.Report(e); }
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

    private void Apply()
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
            View.RenderTransform = null;
            Main.Hide();
            if (drawer.IsDesktopMode)
            {
                Edge.Hide();
            }
            else
            {
                Edge.Position = new(area.Right - (int)Math.Round(Edge.Width * scale),
                    area.Y + (int)((area.Height - Edge.Height * scale) / 2));
                Edge.Show();
            }
        }
        else if (previous == DrawerState.WideWindow)
        {
            Edge.Hide();
            View.RenderTransform = null;
            Main.MaxWidth = double.PositiveInfinity;
            Main.WindowState = WindowState.Normal;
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
            Edge.Hide();
            // Relax desktop constraints before changing WindowState / decorations so WM_GETMINMAXINFO never clamps to 860.
            Main.MinWidth = 0;
            Main.MinHeight = 0;
            Main.MaxWidth = double.PositiveInfinity;
            Main.WindowState = WindowState.Normal;
            Main.ExtendClientAreaToDecorationsHint = false;
            Main.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.Default;
            Main.ExtendClientAreaTitleBarHeightHint = 0;
            Main.SystemDecorations = SystemDecorations.None;
            Main.CanResize = false;
            Main.Topmost = true;
            Main.ShowInTaskbar = false;
            grip.IsVisible = true;

            var geo = Dock(vm.Settings.DrawerWidth);
            View.UpdateWindowChrome(Main.WindowState, Main.OffScreenMargin);
            Main.Show();
            // Re-assert position after Show() in case Win32 SetWindowPlacement restored a stale NormalPosition.
            Main.Position = geo.Position;
            if (old == DrawerState.Collapsed) SlideIn();
        }

        applying = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (disposed || transitionVersion != version) return;
            if (previous is DrawerState.Expanded or DrawerState.Pinned && !draggingGrip)
            {
                var settled = ComputeDrawerGeometry(vm.Settings.DrawerWidth, Screen.WorkingArea, Screen.Scaling);
                ApplyDrawerGeometry(settled);
            }
            settling = false;
        }, DispatcherPriority.Loaded);
    }

    private void SlideIn()
    {
        var slide = new TranslateTransform { X = Main.Width };
        View.RenderTransform = slide;
        slide.Transitions = [new DoubleTransition
        {
            Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut()
        }];
        slide.X = 0;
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
        vm.PropertyChanged -= OnModelChanged;
        drawer.Changed -= Apply;
        View.Detach();
        save.Stop();
        Edge.Close();
        Main.Close();
    }
}
