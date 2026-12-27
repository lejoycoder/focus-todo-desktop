using FocusTodo.Desktop;
using Microsoft.Extensions.Time.Testing;

namespace FocusTodo.Tests;

public class DrawerTests
{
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
        Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--window-mode", "oops"]));
        var options = LaunchOptions.Parse(["--data-dir", "isolated", "--capture-dir", "out",
            "--window-mode", "wide", "--theme", "light"]);
        Assert.Equal("isolated", options.Paths.Directory);
        Assert.False(options.Tray || options.Hotkey);
        Assert.Equal("wide", options.Mode);
        Assert.Equal("light", options.Theme);
        var normal = LaunchOptions.Parse(["--no-tray", "--no-hotkey", "--data-dir", "isolated"]);
        Assert.False(normal.Tray || normal.Hotkey);
    }
}
