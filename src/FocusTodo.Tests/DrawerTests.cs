using FocusTodo.Desktop.Platform;
using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class DrawerTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("\"C:\\New Folder\\FocusTodo.Desktop.exe\"", false)]
    [InlineData("\"C:\\old\\FocusTodo.Desktop.exe\"", true)]
    public void StartupRefreshOnlyRewritesAnEnabledMovedEntry(string? current, bool shouldWrite)
    {
        string? written = null;
        var startup = new WindowsStartup(() => current, value => written = value, @"C:\New Folder\FocusTodo.Desktop.exe");
        startup.RefreshPath();
        Assert.Equal(shouldWrite ? "\"C:\\New Folder\\FocusTodo.Desktop.exe\"" : null, written);
    }

    [Theory]
    [InlineData(@"""C:\Old Folder\FocusTodo.Desktop.exe""  --window-mode drawer --theme dark", "  --window-mode drawer --theme dark")]
    [InlineData(@"C:\old\FocusTodo.Desktop.exe --no-hotkey", " --no-hotkey")]
    [InlineData(@"C:\New Folder\FocusTodo.Desktop.exe", null)]
    [InlineData(@"""C:\New Folder\FocusTodo.Desktop.exe"" --no-tray", null)]
    [InlineData(@"""C:\old\Other.exe"" --run FocusTodo.Desktop.exe", null)]
    [InlineData(@"""C:\old\FocusTodo.Desktop.exe", null)]
    [InlineData(@"""C:\old\FocusTodo.Desktop.exe""junk", null)]
    public void StartupRefreshPreservesArgumentsAndIgnoresAmbiguousOrUnrelatedCommands(string existing, string? suffix)
    {
        string? written = null;
        var startup = new WindowsStartup(() => existing, value => written = value, @"C:\New Folder\FocusTodo.Desktop.exe");
        startup.RefreshPath();
        Assert.Equal(suffix == null ? null : @"""C:\New Folder\FocusTodo.Desktop.exe""" + suffix, written);
    }

    [Fact]
    public void OnlyNormalDefaultLaunchCanReadOrRefreshLoginStartup()
    {
        var preview = Directory.CreateTempSubdirectory("focus-startup-");
        try
        {
            var isolated = new WindowsStartup(() => throw new Exception("Unexpected startup read"),
                _ => throw new Exception("Unexpected startup write"), @"C:\Preview\FocusTodo.Desktop.exe");
            Assert.Null(isolated.InitializeFor(LaunchOptions.Parse(["--data-dir", preview.FullName])));
            Assert.Null(isolated.InitializeFor(LaunchOptions.Parse([], environment: preview.FullName)));
            Assert.Null(isolated.InitializeFor(LaunchOptions.Parse(["--data-dir", preview.FullName, "--capture-dir", "out"])));

            string? updated = null;
            var normal = new WindowsStartup(() => @"C:\Old\FocusTodo.Desktop.exe --no-tray",
                value => updated = value, @"C:\New\FocusTodo.Desktop.exe");
            Assert.Same(normal, normal.InitializeFor(LaunchOptions.Parse([], environment: "")));
            Assert.Equal("\"C:\\New\\FocusTodo.Desktop.exe\" --no-tray", updated);
        }
        finally { preview.Delete(true); }
    }

    [Fact]
    public void ReentryCancelsPendingCollapseAndStartsAFreshDelayOnExit()
    {
        var clock = new FakeTimeProvider();
        using var drawer = new DrawerStateMachine(clock);
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        drawer.Enter();
        drawer.Leave();
        clock.Advance(TimeSpan.FromMilliseconds(349));
        Assert.Equal(DrawerState.Expanded, drawer.State);
        drawer.Enter();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(DrawerState.Expanded, drawer.State);
        drawer.Leave();
        clock.Advance(TimeSpan.FromMilliseconds(350));
        Assert.Equal(DrawerState.Collapsed, drawer.State);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EditingOrPopupSuspendsCollapseUntilBothClear(bool editing, bool popup)
    {
        var clock = new FakeTimeProvider();
        using var drawer = new DrawerStateMachine(clock);
        drawer.Enter();
        drawer.Leave();
        drawer.SetInteraction(editing, popup);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(DrawerState.Expanded, drawer.State);
        drawer.SetInteraction(false, false);
        clock.Advance(TimeSpan.FromMilliseconds(350));
        Assert.Equal(DrawerState.Collapsed, drawer.State);
    }

    [Theory]
    [InlineData(true, DrawerState.Pinned)]
    [InlineData(false, DrawerState.Expanded)]
    public void WideAndExplicitHideRememberDrawerPin(bool pin, DrawerState restored)
    {
        var clock = new FakeTimeProvider();
        using var drawer = new DrawerStateMachine(clock);
        drawer.ToggleVisibility();
        if (pin) drawer.TogglePin();
        Assert.Equal(restored, drawer.State);
        drawer.Leave();
        drawer.ToggleWide();
        drawer.Enter();
        drawer.Leave();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(DrawerState.WideWindow, drawer.State);
        drawer.ToggleVisibility();
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        drawer.ToggleVisibility();
        Assert.Equal(DrawerState.WideWindow, drawer.State);
        drawer.ToggleWide();
        Assert.Equal(restored, drawer.State);
        drawer.Enter();
        drawer.Leave();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(pin ? DrawerState.Pinned : DrawerState.Collapsed, drawer.State);
        if (pin)
        {
            drawer.TogglePin();
            clock.Advance(TimeSpan.FromMilliseconds(350));
            Assert.Equal(DrawerState.Collapsed, drawer.State);
        }
    }

    [Fact]
    public void CaptureRequiresExplicitIsolationAndDisablesDesktopHooks()
    {
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--capture-dir", "out"]));
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--capture-showcase", "--data-dir", "isolated"]));
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--capture-drawer-keyframes", "--data-dir", "isolated"]));
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--window-mode", "oops"]));
        var options = LaunchOptions.Parse(["--data-dir", "isolated", "--capture-dir", "out", "--capture-showcase",
            "--window-mode", "wide", "--theme", "light"]);
        Assert.Equal("isolated", options.Paths.Directory);
        Assert.False(options.Tray || options.Hotkey);
        Assert.True(options.CaptureShowcase);
        Assert.Equal("wide", options.Mode);
        Assert.Equal("light", options.Theme);
        var drawerShots = LaunchOptions.Parse(["--data-dir", "isolated", "--capture-dir", "out", "--capture-drawer-keyframes"]);
        Assert.True(drawerShots.CaptureDrawerKeyframes);
        Assert.False(drawerShots.Tray || drawerShots.Hotkey);
        var normal = LaunchOptions.Parse(["--no-tray", "--no-hotkey", "--data-dir", "isolated"]);
        Assert.False(normal.Tray || normal.Hotkey);
        Assert.Null(normal.Mode);
        var desktop = LaunchOptions.Parse(["--window-mode", "desktop", "--data-dir", "isolated"]);
        Assert.Equal("desktop", desktop.Mode);
    }

    [Fact]
    public void CustomCollapseDelayAndDesktopWindowModeControlVisibility()
    {
        var clock = new FakeTimeProvider();
        using var drawer = new DrawerStateMachine(clock) { CollapseDelayMs = 600 };
        drawer.Enter();
        drawer.Leave();
        clock.Advance(TimeSpan.FromMilliseconds(599));
        Assert.Equal(DrawerState.Expanded, drawer.State);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(DrawerState.Collapsed, drawer.State);

        drawer.ShowDesktop();
        Assert.Equal(DrawerState.WideWindow, drawer.State);
        Assert.True(drawer.IsDesktopMode);
        drawer.HideToTray();
        Assert.Equal(DrawerState.Collapsed, drawer.State);
        Assert.True(drawer.IsDesktopMode);
        drawer.Show();
        Assert.Equal(DrawerState.WideWindow, drawer.State);

        drawer.ShowDrawer();
        Assert.False(drawer.IsDesktopMode);
        Assert.Equal(DrawerState.Expanded, drawer.State);
    }

    [Fact]
    public async Task SingleInstanceGuardWakesPrimaryAndIsolatesDifferentDataDirectories()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dirA = Directory.CreateTempSubdirectory("focus-inst-a-");
        var dirB = Directory.CreateTempSubdirectory("focus-inst-b-");
        try
        {
            var woken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var primaryA = FocusTodo.Desktop.Platform.SingleInstanceGuard.TryAcquire(dirA.FullName, () => woken.TrySetResult());
            Assert.NotNull(primaryA);

            using var primaryB = FocusTodo.Desktop.Platform.SingleInstanceGuard.TryAcquire(dirB.FullName, () => { });
            Assert.NotNull(primaryB);

            using var secondaryA = FocusTodo.Desktop.Platform.SingleInstanceGuard.TryAcquire(dirA.FullName, () => { });
            Assert.Null(secondaryA);
            await woken.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            dirA.Delete(true);
            dirB.Delete(true);
        }
    }

    [Fact]
    public void WakeSignalBufferReplaysPendingStartupSignalOnceAndForwardsSubsequentSignals()
    {
        var buffer = new FocusTodo.Desktop.Platform.WakeSignalBuffer();
        buffer.Signal();
        buffer.Signal();

        int wakes = 0;
        buffer.Bind(() => wakes++);
        Assert.Equal(1, wakes);

        buffer.Signal();
        Assert.Equal(2, wakes);

        // No extra replay when already drained before binding a new buffer.
        var idle = new FocusTodo.Desktop.Platform.WakeSignalBuffer();
        int idleWakes = 0;
        idle.Bind(() => idleWakes++);
        Assert.Equal(0, idleWakes);
    }

    [Theory]
    [InlineData(420, 1920, 1040, 1.0, 420, 1500, 1040)]
    [InlineData(420, 1920, 1040, 1.25, 420, 1395, 832)]
    [InlineData(420, 1920, 1032, 1.5, 420, 1290, 688)]
    [InlineData(420, 3200, 1904, 2.0, 420, 2360, 952)]
    [InlineData(1140, 1920, 1040, 1.0, 560, 1360, 1040)]
    [InlineData(1140, 1920, 1032, 1.5, 560, 1080, 688)]
    [InlineData(200, 1920, 1040, 1.25, 360, 1470, 832)]
    [InlineData(520, 600, 900, 1.25, 480, 0, 720)]
    public void ComputeDrawerGeometryStaysStableAcrossDpiScalesWithoutSnowballing(
        double requested, int areaW, int areaH, double scale,
        double expectedDipW, int expectedPosX, double expectedDipH)
    {
        var area = new Avalonia.PixelRect(0, 0, areaW, areaH);
        var first = DrawerShell.ComputeDrawerGeometry(requested, area, scale);
        Assert.Equal(expectedDipW, first.Width);
        Assert.Equal(expectedDipH, first.Height);
        Assert.Equal(new Avalonia.PixelPoint(expectedPosX, 0), first.Position);

        // Feeding the resulting logical DIP width back repeatedly must stay identical (no DPI snowball).
        var second = DrawerShell.ComputeDrawerGeometry(first.Width, area, scale);
        var third = DrawerShell.ComputeDrawerGeometry(second.Width, area, scale);
        Assert.Equal(first, second);
        Assert.Equal(first, third);
    }

    [Theory]
    [InlineData(1920, 40, 2560, 1400, 1.25, 420, 3955, 40, 1120)]
    [InlineData(-1920, 0, 1920, 1040, 1.0, 420, -420, 0, 1040)]
    public void ComputeDrawerGeometryAlignsToRightEdgeOfSecondaryMonitorWorkingAreas(
        int areaX, int areaY, int areaW, int areaH, double scale,
        double requested, int expectedPosX, int expectedPosY, double expectedDipH)
    {
        var area = new Avalonia.PixelRect(areaX, areaY, areaW, areaH);
        var geo = DrawerShell.ComputeDrawerGeometry(requested, area, scale);
        Assert.Equal(420, geo.Width);
        Assert.Equal(expectedDipH, geo.Height);
        Assert.Equal(new Avalonia.PixelPoint(expectedPosX, expectedPosY), geo.Position);
        Assert.Equal(area.Right, geo.Position.X + (int)Math.Round(geo.Width * scale));
    }

    [Theory]
    [InlineData(0, 420, 360)]
    [InlineData(-80, 420, 360)]
    [InlineData(200, 360, 360)]
    [InlineData(900, 560, 560)]
    public void ComputeDrawerGeometryDistinguishesConfigFallbackFromInteractiveDragClamp(
        double requested, double expectedConfigWidth, double expectedInteractiveWidth)
    {
        var area = new Avalonia.PixelRect(0, 0, 1920, 1040);
        Assert.Equal(expectedConfigWidth, DrawerShell.ComputeDrawerGeometry(requested, area, 1.0, fallbackNonPositiveToDefault: true).Width);
        Assert.Equal(expectedInteractiveWidth, DrawerShell.ComputeDrawerGeometry(requested, area, 1.0, fallbackNonPositiveToDefault: false).Width);
    }

    [Theory]
    [InlineData(false, 1920, 1040, 1.0, 6, 68, 6, 68, 1914)]
    [InlineData(false, 1920, 1040, 1.25, 6, 68, 8, 85, 1912)]
    [InlineData(false, 1920, 1032, 1.5, 6, 68, 9, 102, 1911)]
    [InlineData(false, 3840, 2080, 2.0, 6, 68, 12, 136, 3828)]
    [InlineData(true, 1920, 1040, 1.0, 10, 76, 10, 76, 1910)]
    [InlineData(true, 1920, 1032, 1.5, 10, 76, 15, 114, 1905)]
    [InlineData(true, 3840, 2080, 2.0, 10, 76, 20, 152, 3820)]
    public void ComputeEdgeHandleGeometryStaysSlimAndRightFlushAcrossDpiScales(
        bool hovered, int areaW, int areaH, double scale,
        double expectedDipW, double expectedDipH, int expectedPhysW, int expectedPhysH, int expectedPosX)
    {
        var area = new Avalonia.PixelRect(0, 0, areaW, areaH);
        var geo = DrawerShell.ComputeEdgeHandleGeometry(hovered, area, scale);
        Assert.Equal(expectedDipW, geo.Width);
        Assert.Equal(expectedDipH, geo.Height);
        Assert.Equal(expectedPhysW, geo.PhysicalWidth);
        Assert.Equal(expectedPhysH, geo.PhysicalHeight);
        Assert.Equal(expectedPosX, geo.Position.X);
        Assert.Equal(area.Right, geo.Position.X + geo.PhysicalWidth);
        Assert.Equal(area.Y + (area.Height - expectedPhysH) / 2, geo.Position.Y);
    }

    [Fact]
    public void EdgeHandleWin32StylesUsePopupToolWindowNoActivateAndClearOverlappedChrome()
    {
        const uint wsOverlappedWindow = 0x00CF0000;
        const uint wsAppWindow = 0x00040000;
        var (style, exStyle) = FocusTodo.Desktop.Platform.EdgeHandleWin32.ApplyStyles(
            wsOverlappedWindow, wsAppWindow);

        Assert.True((style & FocusTodo.Desktop.Platform.EdgeHandleWin32.WsPopup) != 0);
        Assert.Equal(0u, style & FocusTodo.Desktop.Platform.EdgeHandleWin32.WsOverlappedWindow);
        Assert.True((exStyle & FocusTodo.Desktop.Platform.EdgeHandleWin32.WsExToolWindow) != 0);
        Assert.True((exStyle & FocusTodo.Desktop.Platform.EdgeHandleWin32.WsExNoActivate) != 0);
        Assert.True((exStyle & FocusTodo.Desktop.Platform.EdgeHandleWin32.WsExTopmost) != 0);
        Assert.Equal(0u, exStyle & FocusTodo.Desktop.Platform.EdgeHandleWin32.WsExAppWindow);
    }

    [Fact]
    public void EdgeHandleWin32MinMaxInfoOverridesSystemMinTrackWidthDownToOnePixel()
    {
        var info = new FocusTodo.Desktop.Platform.EdgeHandleWin32.MinMaxInfo
        {
            MinTrackSize = new(136, 39),
            MaxTrackSize = new(1920, 1080)
        };
        FocusTodo.Desktop.Platform.EdgeHandleWin32.PatchMinMaxInfo(ref info);
        Assert.Equal(1, info.MinTrackSize.X);
        Assert.Equal(1, info.MinTrackSize.Y);
        Assert.Equal(1920, info.MaxTrackSize.X);
        Assert.Equal(1080, info.MaxTrackSize.Y);
    }
}
