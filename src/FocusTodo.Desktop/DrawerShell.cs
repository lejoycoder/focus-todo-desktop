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
    private readonly MainViewModel vm;
    private readonly DrawerStateMachine drawer;
    private readonly Ellipse dot = new() { Width = 6, Height = 6, Fill = Brush.Parse("#FFB875") };
    private readonly Border grip = new()
    {
        Width = 5, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left,
        Cursor = new Cursor(StandardCursorType.SizeWestEast)
    };
    private readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private DrawerState previous;
    private bool applying;

    public Window Edge { get; } = new()
    {
        Width = 8, Height = 90, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
        SystemDecorations = SystemDecorations.None, CanResize = false,
        Background = Brushes.Transparent, TransparencyLevelHint = [WindowTransparencyLevel.Transparent]
    };

    public Window Main { get; } = new() { Title = "Focus Todo", ShowActivated = false };
    public MainView View { get; }

    public DrawerShell(MainViewModel vm, DrawerStateMachine drawer)
    {
        this.vm = vm;
        this.drawer = drawer;
        Edge.Content = new Border { Background = Brush.Parse("#AA7767BE"), CornerRadius = new(5, 0, 0, 5), Child = dot };
        dot.IsVisible = vm.NeedsCount != 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.NeedsCount)) dot.IsVisible = vm.NeedsCount != 0;
        };
        Edge.PointerEntered += (_, _) => drawer.Enter();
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
        save.Tick += async (_, _) => await RememberAsync();
    }

    public void Start(string mode)
    {
        if (vm.Settings.Pinned) drawer.TogglePin();
        if (mode == "wide") drawer.ToggleWide();
        else if (mode == "expanded") drawer.Show();
        drawer.Changed += Apply;
        Apply();
    }

    private void ScheduleSave()
    {
        if (applying || !Main.IsVisible) return;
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
        applying = true;
        _ = RememberAsync();
        var old = previous;
        previous = drawer.State;
        var area = Screen.WorkingArea;
        if (previous == DrawerState.Collapsed)
        {
            Main.Hide();
            Edge.Position = new(area.Right - (int)Math.Round(Edge.Width * Screen.Scaling),
                area.Y + (int)((area.Height - Edge.Height * Screen.Scaling) / 2));
            Edge.Show();
        }
        else
        {
            Edge.Hide();
            var wide = previous == DrawerState.WideWindow;
            Main.WindowState = WindowState.Normal;
            Main.SystemDecorations = wide ? SystemDecorations.Full : SystemDecorations.None;
            Main.CanResize = wide;
            Main.Topmost = !wide;
            Main.ShowInTaskbar = wide;
            Main.MinWidth = wide ? 540 : 380;
            Main.MinHeight = wide ? 400 : 0;
            grip.IsVisible = !wide;
            var settings = vm.Settings;
            if (wide)
            {
                Main.Width = settings.WideWidth;
                Main.Height = settings.WideHeight;
                var saved = settings.WideX is int x && settings.WideY is int y ? new PixelPoint(x, y) : (PixelPoint?)null;
                Main.Position = saved is { } p && Main.Screens.ScreenFromPoint(p) != null ? p :
                    new(area.X + Math.Max(0, (area.Width - (int)(Main.Width * Screen.Scaling)) / 2),
                        area.Y + Math.Max(0, (area.Height - (int)(Main.Height * Screen.Scaling)) / 2));
            }
            else Dock(settings.DrawerWidth);
            Main.Show();
            if (old == DrawerState.Collapsed && !wide) SlideIn();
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
        drawer.Show();
        Main.Activate();
        View.QuickAdd();
    }

    public void Dispose()
    {
        drawer.Changed -= Apply;
        save.Stop();
        Edge.Close();
        Main.Close();
    }
}
