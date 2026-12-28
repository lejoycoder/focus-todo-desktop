using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FocusTodo.Desktop;
using FocusTodo.Desktop.Platform;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class DrawerSlideViewTests : IDisposable
{
    private readonly StorePaths paths = new(Directory.CreateTempSubdirectory("focus-drawer-slide-").FullName);
    public void Dispose() => Directory.Delete(paths.Directory, true);

    private static void Pump(Window? window = null)
    {
        Dispatcher.UIThread.RunJobs();
        window?.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);
        Dispatcher.UIThread.RunJobs();
        window?.UpdateLayout();
    }

    private static void AssertDesktopVisualTreeUnwrapped(DrawerShell shell)
    {
        var root = Assert.IsType<Grid>(shell.Main.Content);
        Assert.NotEqual("DrawerHost", root.Name);
        Assert.False(root.ClipToBounds);
        Assert.Contains(shell.View, root.Children);

        var controls = shell.Main.GetVisualDescendants().OfType<Control>().ToList();
        Assert.DoesNotContain(controls, c => c.Name is "DrawerHost" or "DrawerEdgeHotZone" or "DrawerSurface");
    }

    private static void AssertDrawerVisualTreeWrapped(DrawerShell shell)
    {
        var root = Assert.IsType<Grid>(shell.Main.Content);
        Assert.Equal("DrawerHost", root.Name);
        Assert.True(root.ClipToBounds);

        var controls = shell.Main.GetVisualDescendants().OfType<Control>().ToList();
        Assert.Contains(controls, c => c.Name == "DrawerEdgeHotZone");
        Assert.Contains(controls, c => c.Name == "DrawerSurface");
        Assert.Contains(shell.View, controls);
    }

    [AvaloniaFact]
    public async Task DrawerSlidesInInsideTransparentHostAndHidesOnlyAfterCollapseAnimationCompletes()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));

        shell.Start("drawer");
        Pump(shell.Edge);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);

        // Trigger expand from collapsed -> transparent drawer host shows immediately at frame 0 (off right edge, opacity 0).
        drawer.Enter();
        Pump(shell.Main);

        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
        Assert.Equal(Brushes.Transparent, shell.Main.Background);
        Assert.Contains(WindowTransparencyLevel.Transparent, shell.Main.TransparencyLevelHint);
        Assert.Equal(new Thickness(1, 0, 0, 0), shell.DrawerSurface.BorderThickness);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);

        var startTransform = Assert.IsType<TranslateTransform>(shell.DrawerSurface.RenderTransform);
        Assert.Equal(shell.Main.Width, startTransform.X, precision: 2);
        Assert.Equal(0.0, shell.DrawerSurface.Opacity, precision: 3);

        // Mid-expand (65ms / 260ms): smoothly slid halfway in with partial opacity.
        clock.Advance(TimeSpan.FromMilliseconds(65));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.InRange(startTransform.X, 100.0, 260.0);
        Assert.InRange(shell.DrawerSurface.Opacity, 0.5, 0.95);

        // Settled expand (260ms): docked at X=0, full opacity 1.0.
        clock.Advance(TimeSpan.FromMilliseconds(195));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
        Assert.Equal(0.0, startTransform.X, precision: 3);
        Assert.Equal(1.0, shell.DrawerSurface.Opacity, precision: 3);

        // Leave -> wait 350ms collapse delay -> enters Collapsing phase, Main stays visible!
        drawer.Leave();
        clock.Advance(TimeSpan.FromMilliseconds(350));
        Pump(shell.Main);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);

        // Halfway through collapse (100ms / 200ms): still visible, sliding right & fading out.
        clock.Advance(TimeSpan.FromMilliseconds(100));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
        Assert.Equal(shell.Main.Width * 0.5, startTransform.X, precision: 2);
        Assert.Equal(0.75, shell.DrawerSurface.Opacity, precision: 3);

        // Just before collapse finishes (199ms): STILL visible!
        clock.Advance(TimeSpan.FromMilliseconds(99));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);

        // At 200ms: collapse completes -> Main hides and Edge handle appears cleanly!
        clock.Advance(TimeSpan.FromMilliseconds(1));
        shell.StepSlideAnimation();
        Pump(shell.Edge);
        Assert.Equal(DrawerSlidePhase.Hidden, shell.SlidePhase);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);

        // Neither store.json nor desktop-settings.json was polluted.
        Assert.False(File.Exists(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));
    }

    [AvaloniaFact]
    public async Task MidCollapseReversalByPointerClickHotZoneAndHotkeyContinuesSmoothlyWithoutHiding()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));

        shell.Start("expanded");
        Pump(shell.Main);
        var transform = Assert.IsType<TranslateTransform>(shell.DrawerSurface.RenderTransform);
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);

        // 1. Trigger collapse, advance halfway (100ms), then reverse via hotkey.
        shell.ToggleFromHotkey();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        double midX = transform.X;
        double midOpacity = shell.DrawerSurface.Opacity;
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        Assert.Equal(shell.Main.Width * 0.5, midX, precision: 2);

        shell.ToggleFromHotkey();
        Pump(shell.Main);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
        Assert.Equal(midX, transform.X, precision: 4);
        Assert.Equal(midOpacity, shell.DrawerSurface.Opacity, precision: 4);

        // Passing the old collapse deadline (100ms later) must NOT hide Main; completes at proportional 130ms.
        clock.Advance(TimeSpan.FromMilliseconds(100));
        shell.StepSlideAnimation();
        Assert.True(shell.Main.IsVisible);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        clock.Advance(TimeSpan.FromMilliseconds(30));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
        Assert.Equal(0.0, transform.X, precision: 3);
        Assert.Equal(1.0, shell.DrawerSurface.Opacity, precision: 3);

        // 2. Trigger collapse, advance to 100ms, then click visible DrawerSurface to catch & reverse.
        drawer.Leave();
        clock.Advance(TimeSpan.FromMilliseconds(350));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        double clickCatchX = transform.X;
        double clickCatchOpacity = shell.DrawerSurface.Opacity;

        var surfaceHit = new Point(shell.Main.Width - 40, 120);
        shell.Main.MouseMove(surfaceHit);
        shell.Main.MouseDown(surfaceHit, MouseButton.Left);
        shell.Main.MouseUp(surfaceHit, MouseButton.Left);
        Pump(shell.Main);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.Equal(clickCatchX, transform.X, precision: 4);
        Assert.Equal(clickCatchOpacity, shell.DrawerSurface.Opacity, precision: 4);
        clock.Advance(TimeSpan.FromMilliseconds(130));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);

        // 3. Trigger collapse, advance to 180ms (drawer nearly off right edge), then hit right-edge hot zone!
        shell.ToggleFromHotkey();
        clock.Advance(TimeSpan.FromMilliseconds(180));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.True(transform.X > shell.Main.Width - 15);
        double hotZoneX = transform.X;
        double hotZoneOpacity = shell.DrawerSurface.Opacity;

        var hotZonePt = new Point(shell.Main.Width - 2, 120);
        shell.Main.MouseMove(hotZonePt);
        shell.Main.MouseDown(hotZonePt, MouseButton.Left);
        shell.Main.MouseUp(hotZonePt, MouseButton.Left);
        Pump(shell.Main);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.Equal(hotZoneX, transform.X, precision: 4);
        Assert.Equal(hotZoneOpacity, shell.DrawerSurface.Opacity, precision: 4);
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.ExpandDurationMs));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task StationaryPointerAtRightEdgeDoesNotReverseHotkeyCollapse()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));

        shell.Start("expanded");
        Pump(shell.Main);

        // Park the pointer inside the right edge hot-zone band without moving it again.
        shell.Main.MouseMove(new Point(shell.Main.Width - 5, 150));
        Pump(shell.Main);
        Assert.True(shell.DrawerSurface.IsPointerOver);

        shell.ToggleFromHotkey();
        Pump(shell.Main);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);

        for (int elapsed = 8; elapsed < DrawerSlideController.CollapseDurationMs; elapsed += 8)
        {
            clock.Advance(TimeSpan.FromMilliseconds(8));
            shell.StepSlideAnimation();
            Pump(shell.Main);
            Assert.True(
                drawer.State == DrawerState.Collapsed && shell.SlidePhase == DrawerSlidePhase.Collapsing,
                $"Unexpected reversal at {elapsed}ms: state={drawer.State}, phase={shell.SlidePhase}");
            Assert.True(shell.Main.IsVisible);
            Assert.False(shell.Edge.IsVisible);
        }

        clock.Advance(TimeSpan.FromMilliseconds(8));
        shell.StepSlideAnimation();
        Pump(shell.Edge);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Hidden, shell.SlidePhase);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task MidCollapseRealPointerMoveIntoSurfaceOrHotZoneReversesSmoothlyWithoutHiding()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));

        shell.Start("expanded");
        Pump(shell.Main);
        var transform = Assert.IsType<TranslateTransform>(shell.DrawerSurface.RenderTransform);

        // 1. Leave naturally -> mid-collapse real mouse move back onto DrawerSurface (no click).
        shell.Main.MouseMove(new Point(200, 150));
        Pump(shell.Main);
        shell.Main.MouseMove(new Point(-10, 150));
        Pump(shell.Main);
        clock.Advance(TimeSpan.FromMilliseconds(350));
        Pump(shell.Main);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);

        clock.Advance(TimeSpan.FromMilliseconds(100));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        double surfaceCatchX = transform.X;
        double surfaceCatchOpacity = shell.DrawerSurface.Opacity;
        Assert.Equal(shell.Main.Width * 0.5, surfaceCatchX, precision: 2);

        shell.Main.MouseMove(new Point(shell.Main.Width - 40, 150));
        Pump(shell.Main);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.Equal(surfaceCatchX, transform.X, precision: 4);
        Assert.Equal(surfaceCatchOpacity, shell.DrawerSurface.Opacity, precision: 4);

        // Passing the old collapse deadline (100ms) must not hide Main; completes at proportional 130ms.
        clock.Advance(TimeSpan.FromMilliseconds(100));
        shell.StepSlideAnimation();
        Assert.True(shell.Main.IsVisible);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        clock.Advance(TimeSpan.FromMilliseconds(30));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);

        // 2. Stationary pointer at right edge during hotkey collapse passes 176ms passively, then user actively moves mouse on hot zone.
        shell.Main.MouseMove(new Point(shell.Main.Width - 5, 150));
        Pump(shell.Main);
        shell.ToggleFromHotkey();
        Pump(shell.Main);
        for (int elapsed = 8; elapsed <= 184; elapsed += 8)
        {
            clock.Advance(TimeSpan.FromMilliseconds(8));
            shell.StepSlideAnimation();
            Pump(shell.Main);
        }
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        double passiveHotZoneX = transform.X;
        double passiveHotZoneOpacity = shell.DrawerSurface.Opacity;

        shell.Main.MouseMove(new Point(shell.Main.Width - 3, 150));
        Pump(shell.Main);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.Equal(passiveHotZoneX, transform.X, precision: 4);
        Assert.Equal(passiveHotZoneOpacity, shell.DrawerSurface.Opacity, precision: 4);
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.ExpandDurationMs));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);

        // 3. Pointer outside -> collapse to 184ms -> real mouse move directly into right-edge hot zone (no click).
        shell.Main.MouseMove(new Point(-10, 150));
        Pump(shell.Main);
        clock.Advance(TimeSpan.FromMilliseconds(350));
        clock.Advance(TimeSpan.FromMilliseconds(184));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        double directHotZoneX = transform.X;
        double directHotZoneOpacity = shell.DrawerSurface.Opacity;

        shell.Main.MouseMove(new Point(shell.Main.Width - 4, 150));
        Pump(shell.Main);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.Equal(directHotZoneX, transform.X, precision: 4);
        Assert.Equal(directHotZoneOpacity, shell.DrawerSurface.Opacity, precision: 4);
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.ExpandDurationMs));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task MidExpandReversalAndRapidHotkeySpamConvergeCleanly()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));

        shell.Start("drawer");
        Pump(shell.Edge);
        var transform = Assert.IsType<TranslateTransform>(shell.DrawerSurface.RenderTransform);

        // Start expanding, advance 130ms (progress == 0.875), then immediately collapse via hotkey.
        shell.ToggleFromHotkey();
        clock.Advance(TimeSpan.FromMilliseconds(130));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        double xAtReverse = transform.X;
        double opacityAtReverse = shell.DrawerSurface.Opacity;

        shell.ToggleFromHotkey();
        Pump(shell.Main);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        Assert.Equal(xAtReverse, transform.X, precision: 4);
        Assert.Equal(opacityAtReverse, shell.DrawerSurface.Opacity, precision: 4);
        Assert.True(shell.Main.IsVisible);

        // Proportional collapse time is 200 * 0.875 = 175ms.
        clock.Advance(TimeSpan.FromMilliseconds(174));
        shell.StepSlideAnimation();
        Assert.True(shell.Main.IsVisible);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Hidden, shell.SlidePhase);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);

        // Rapid hotkey spam (9 toggles -> odd number from Collapsed => ends Expanded).
        for (int i = 0; i < 9; i++)
        {
            shell.ToggleFromHotkey();
            clock.Advance(TimeSpan.FromMilliseconds(40));
            shell.StepSlideAnimation();
            Pump(shell.Main);
        }

        Assert.Equal(DrawerState.Expanded, drawer.State);
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.ExpandDurationMs));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
        Assert.Equal(0.0, transform.X, precision: 3);
        Assert.Equal(1.0, shell.DrawerSurface.Opacity, precision: 3);

        // One more hotkey press -> cleanly collapses to Hidden and restores Edge.
        shell.ToggleFromHotkey();
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Hidden, shell.SlidePhase);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task PinnedDrawerNeverAutoCollapsesAndUnpinWhileOutsideCollapsesSmoothly()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));

        shell.Start("drawer");
        drawer.Enter();

        // Pin mid-expand: expand must finish smoothly without snapping or hiding!
        clock.Advance(TimeSpan.FromMilliseconds(65));
        shell.StepSlideAnimation();
        double progressBeforePin = shell.SlideProgress;
        drawer.TogglePin();
        Assert.Equal(DrawerState.Pinned, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanding, shell.SlidePhase);
        Assert.Equal(progressBeforePin, shell.SlideProgress, precision: 4);

        clock.Advance(TimeSpan.FromMilliseconds(200));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);

        // Leaving while pinned must never collapse regardless of elapsed time.
        drawer.Leave();
        clock.Advance(TimeSpan.FromSeconds(5));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerState.Pinned, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);

        // Unpinning while pointer is outside starts normal 350ms delay then 200ms collapse animation.
        drawer.TogglePin();
        Assert.Equal(DrawerState.Expanded, drawer.State);
        clock.Advance(TimeSpan.FromMilliseconds(350));
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);

        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
        shell.StepSlideAnimation();
        Assert.Equal(DrawerSlidePhase.Hidden, shell.SlidePhase);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task ReducedMotionPreferenceShowsAndHidesDrawerImmediatelyWithZeroDelay()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(true));

        shell.Start("drawer");
        Pump(shell.Edge);
        var transform = Assert.IsType<TranslateTransform>(shell.DrawerSurface.RenderTransform);

        // Expand is immediate (0ms).
        drawer.Enter();
        Pump(shell.Main);
        Assert.Equal(DrawerState.Expanded, drawer.State);
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
        Assert.True(shell.Main.IsVisible);
        Assert.False(shell.Edge.IsVisible);
        Assert.Equal(0.0, transform.X, precision: 3);
        Assert.Equal(1.0, shell.DrawerSurface.Opacity, precision: 3);

        // Collapse is immediate (0ms) once triggered.
        drawer.ToggleVisibility();
        Pump(shell.Edge);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.Equal(DrawerSlidePhase.Hidden, shell.SlidePhase);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);
    }

    [AvaloniaFact]
    public async Task SwitchingToDesktopOrDisposingMidAnimationCancelsSafelyWithoutHidingOrLeaking()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));
        try
        {
            shell.Start("expanded");
            Pump(shell.Main);
            var transform = Assert.IsType<TranslateTransform>(shell.DrawerSurface.RenderTransform);

            // Start collapsing, then mid-collapse switch to Desktop mode!
            drawer.ToggleVisibility();
            clock.Advance(TimeSpan.FromMilliseconds(90));
            shell.StepSlideAnimation();
            Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);

            drawer.ShowDesktop();
            Pump(shell.Main);
            Assert.Equal(DrawerState.WideWindow, drawer.State);
            Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);
            Assert.True(shell.Main.IsVisible);
            Assert.False(shell.Edge.IsVisible);
            AssertDesktopVisualTreeUnwrapped(shell);
            Assert.Equal(0.0, transform.X, precision: 3);
            Assert.Equal(1.0, shell.DrawerSurface.Opacity, precision: 3);
            Assert.Equal(new Thickness(0), shell.DrawerSurface.BorderThickness);
            Assert.Contains(WindowTransparencyLevel.None, shell.Main.TransparencyLevelHint);

            // Advancing well past the old collapse deadline must NEVER hide the desktop window or show Edge.
            clock.Advance(TimeSpan.FromMilliseconds(500));
            shell.StepSlideAnimation();
            Pump(shell.Main);
            Assert.True(shell.Main.IsVisible);
            Assert.False(shell.Edge.IsVisible);

            // Switch back to drawer, start collapsing again, and Dispose mid-flight -> must not throw or leak.
            drawer.ShowDrawer();
            Pump(shell.Main);
            AssertDrawerVisualTreeWrapped(shell);
            drawer.ToggleVisibility();
            clock.Advance(TimeSpan.FromMilliseconds(80));
            shell.StepSlideAnimation();
            Assert.Equal(DrawerSlidePhase.Collapsing, shell.SlidePhase);
            shell.Dispose();

            clock.Advance(TimeSpan.FromMilliseconds(500));
            shell.StepSlideAnimation();
            Pump();
        }
        finally
        {
            shell.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task DesktopModeUnwrapsVisualTreeAndPreservesViewAcrossRepeatedModeRoundTrips()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var vm = new MainViewModel(paths, clock);
        await vm.LoadAsync();
        using var drawer = new DrawerStateMachine(clock);
        using var shell = new DrawerShell(vm, drawer, clock, new FixedMotionPreference(false));

        // 1. Initial Standard Desktop launch: pure unwrapped Grid without DrawerHost / ClipToBounds=true.
        shell.Start("desktop");
        Pump(shell.Main);
        var initialView = shell.View;
        AssertDesktopVisualTreeUnwrapped(shell);
        Assert.NotEqual(Brushes.Transparent, shell.Main.Background);
        Assert.Contains(WindowTransparencyLevel.None, shell.Main.TransparencyLevelHint);

        const string draftText = "往返切换草稿保留测试";
        vm.QuickAddDraft = draftText;
        Pump(shell.Main);
        Assert.Equal(draftText, shell.View.FindControl<TextBox>("QuickAddInput")!.Text);

        // 2. Desktop -> Drawer: wraps DrawerHost + DrawerEdgeHotZone + DrawerSurface while keeping MainView & draft.
        drawer.ShowDrawer();
        Pump(shell.Main);
        Assert.Same(initialView, shell.View);
        AssertDrawerVisualTreeWrapped(shell);
        Assert.Equal(Brushes.Transparent, shell.Main.Background);
        Assert.Equal(new Thickness(1, 0, 0, 0), shell.DrawerSurface.BorderThickness);
        Assert.Equal(draftText, shell.View.FindControl<TextBox>("QuickAddInput")!.Text);

        // Drawer collapse + re-expand slide still works after first Desktop -> Drawer wrap.
        shell.ToggleFromHotkey();
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.CollapseDurationMs));
        shell.StepSlideAnimation();
        Pump(shell.Edge);
        Assert.False(shell.Main.IsVisible);
        Assert.True(shell.Edge.IsVisible);

        drawer.Enter();
        clock.Advance(TimeSpan.FromMilliseconds(DrawerSlideController.ExpandDurationMs));
        shell.StepSlideAnimation();
        Pump(shell.Main);
        Assert.True(shell.Main.IsVisible);
        Assert.Equal(DrawerSlidePhase.Expanded, shell.SlidePhase);

        // 3. Drawer -> Desktop: cleanly unwraps back to baseline Grid without ClipToBounds=true.
        drawer.ShowDesktop();
        Pump(shell.Main);
        Assert.Same(initialView, shell.View);
        AssertDesktopVisualTreeUnwrapped(shell);
        Assert.NotEqual(Brushes.Transparent, shell.Main.Background);
        Assert.Contains(WindowTransparencyLevel.None, shell.Main.TransparencyLevelHint);
        Assert.Equal(draftText, shell.View.FindControl<TextBox>("QuickAddInput")!.Text);

        // 4. Second Desktop -> Drawer round-trip: rewraps cleanly, dynamic theme resources & collapse still work.
        drawer.ShowDrawer();
        Pump(shell.Main);
        Assert.Same(initialView, shell.View);
        AssertDrawerVisualTreeWrapped(shell);
        var darkBg = shell.DrawerSurface.Background;
        vm.Settings = vm.Settings with { Theme = "light" };
        Pump(shell.Main);
        Assert.NotEqual(darkBg, shell.DrawerSurface.Background);
        Assert.Equal(draftText, shell.View.FindControl<TextBox>("QuickAddInput")!.Text);

        // 5. Final Drawer -> Desktop round-trip: cleanly unwrapped once more.
        drawer.ShowDesktop();
        Pump(shell.Main);
        Assert.Same(initialView, shell.View);
        AssertDesktopVisualTreeUnwrapped(shell);
        Assert.Equal(draftText, shell.View.FindControl<TextBox>("QuickAddInput")!.Text);
    }

    [AvaloniaFact]
    public async Task CaptureDrawerKeyframesExportsAllSixDistinctPngsWithoutModifyingSourceStore()
    {
        var vm = new MainViewModel(paths, TimeProvider.System);
        await vm.AddAsync("用于验证右侧抽屉滑出关键帧的隔离待办");
        var originalStore = await File.ReadAllTextAsync(paths.StoreFile);
        var outDir = Path.Combine(paths.Directory, "drawer-keyframes");

        Capture.RenderDrawerKeyframes(vm, outDir);

        Assert.Equal(Capture.DrawerKeyframeFiles.Count, Directory.GetFiles(outDir, "*.png").Length);
        var hashes = Capture.DrawerKeyframeFiles
            .Select(name => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(outDir, name)))))
            .ToList();
        Assert.Equal(Capture.DrawerKeyframeFiles.Count, hashes.Distinct().Count());
        Assert.Equal(originalStore, await File.ReadAllTextAsync(paths.StoreFile));
        Assert.False(File.Exists(paths.SettingsFile));
    }
}
