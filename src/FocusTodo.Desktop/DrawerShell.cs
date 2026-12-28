using System.ComponentModel;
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
using FocusTodo.Desktop.Views;

namespace FocusTodo.Desktop;

public sealed class DrawerShell : IDisposable
{
    private static readonly TimeSpan TrayDoubleClickGuard = TimeSpan.FromMilliseconds(500);
    private readonly MainViewModel vm;
    private readonly DrawerStateMachine drawer;
    private readonly TimeProvider clock;
    private long? lastTrayRestoreStamp;
    private readonly Ellipse dot = new() { Width = 6, Height = 6, Fill = Brush.Parse("#FFC067") };
    private readonly Border grip = new()
    {
        Width = 6, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left,
        Cursor = new Cursor(StandardCursorType.SizeWestEast)
    };
    private readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private DrawerState previous;
    private bool applying;
    private bool disposed;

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
            Background = Brush.Parse("#CC5769F5"), CornerRadius = new(6, 0, 0, 6),
            BorderBrush = Brush.Parse("#55FFFFFF"), BorderThickness = new(1, 1, 0, 1),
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
        double width = 0;
        PixelPoint anchor = default;
        grip.PointerPressed += (_, e) =>
        {
            width = Main.Width;
            anchor = Main.PointToScreen(e.GetPosition(Main));
            e.Pointer.Capture(grip);
        };
        grip.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != grip) return;
            var delta = anchor.X - Main.PointToScreen(e.GetPosition(Main)).X;
            Dock(width + delta / Main.RenderScaling);
        };
        grip.PointerReleased += (_, e) => e.Pointer.Capture(null);
        Main.SizeChanged += (_, _) => ScheduleSave();
        Main.PositionChanged += (_, _) => ScheduleSave();
        Main.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Window.OffScreenMarginProperty)
                View.UpdateWindowChrome(Main.WindowState, Main.OffScreenMargin);
        };
        save.Tick += async (_, _) => await RememberAsync();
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

    private void ScheduleSave()
    {
        if (applying || !Main.IsVisible || disposed) return;
        save.Stop();
        save.Start();
    }

    public Task FlushAsync() => RememberAsync(force: true);

    private async Task RememberAsync(bool force = false)
    {
        save.Stop();
        var settings = vm.Settings with { Pinned = drawer.Pinned };
        if (Main.WindowState == WindowState.Normal)
        {
            if (previous == DrawerState.WideWindow)
                settings = settings with
                {
                    WideX = Main.Position.X, WideY = Main.Position.Y,
                    WideWidth = (int)Main.Width, WideHeight = (int)Main.Height
                };
            else if (previous is DrawerState.Expanded or DrawerState.Pinned)
                settings = settings with { DrawerWidth = (int)Main.Width };
        }
        if (!force && settings == vm.Settings) return;
        try { await vm.SaveSettingsAsync(settings); }
        catch (Exception e) { View.Report(e); }
    }

    private Screen Screen => Main.Screens.Primary ?? Main.Screens.All.First();

    private void Dock(double width)
    {
        var area = Screen.WorkingArea;
        var scale = Screen.Scaling;
        Main.Width = Math.Clamp(width, 380, Math.Max(380, area.Width / scale));
        Main.Height = area.Height / scale;
        Main.Position = new(area.Right - (int)Math.Round(Main.Width * scale), area.Y);
    }

    private void Apply()
    {
        if (disposed) return;
        applying = true;
        _ = RememberAsync();
        var old = previous;
        previous = drawer.State;
        var area = Screen.WorkingArea;
        if (previous == DrawerState.Collapsed)
        {
            Main.Hide();
            if (drawer.IsDesktopMode)
            {
                Edge.Hide();
            }
            else
            {
                Edge.Position = new(area.Right - (int)Math.Round(Edge.Width * Screen.Scaling),
                    area.Y + (int)((area.Height - Edge.Height * Screen.Scaling) / 2));
                Edge.Show();
            }
        }
        else
        {
            Edge.Hide();
            var desktop = previous == DrawerState.WideWindow;
            Main.WindowState = WindowState.Normal;
            Main.ExtendClientAreaToDecorationsHint = desktop;
            Main.ExtendClientAreaChromeHints = desktop ? ExtendClientAreaChromeHints.NoChrome : ExtendClientAreaChromeHints.Default;
            Main.ExtendClientAreaTitleBarHeightHint = desktop ? -1 : 0;
            Main.SystemDecorations = desktop ? SystemDecorations.Full : SystemDecorations.None;
            Main.CanResize = desktop;
            Main.Topmost = !desktop;
            Main.ShowInTaskbar = desktop;
            Main.MinWidth = desktop ? 860 : 380;
            Main.MinHeight = desktop ? 580 : 0;
            grip.IsVisible = !desktop;
            var settings = vm.Settings;
            if (desktop)
            {
                Main.Width = settings.WideWidth;
                Main.Height = settings.WideHeight;
                var saved = settings.WideX is int x && settings.WideY is int y ? new PixelPoint(x, y) : (PixelPoint?)null;
                Main.Position = saved is { } p && Main.Screens.ScreenFromPoint(p) != null ? p :
                    new(area.X + Math.Max(0, (area.Width - (int)(Main.Width * Screen.Scaling)) / 2),
                        area.Y + Math.Max(0, (area.Height - (int)(Main.Height * Screen.Scaling)) / 2));
            }
            else Dock(settings.DrawerWidth);
            View.UpdateWindowChrome(Main.WindowState, Main.OffScreenMargin);
            Main.Show();
            if (old == DrawerState.Collapsed && !desktop) SlideIn();
        }
        applying = false;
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
        vm.PropertyChanged -= OnModelChanged;
        drawer.Changed -= Apply;
        View.Detach();
        save.Stop();
        Edge.Close();
        Main.Close();
    }
}
