namespace FocusTodo.Tests;

public class PathTests
{
    [Fact]
    public void ExplicitDirectoryWinsThenTrimmedEnvironmentThenHome()
    {
        var paths = StorePaths.Resolve(" alt ", " env ", "home");
        Assert.Equal(Path.Combine("alt", "store.json"), paths.StoreFile);
        Assert.Equal(Path.Combine("alt", "desktop-settings.json"), paths.SettingsFile);
        Assert.Equal("env", StorePaths.Resolve(" ", " env ", "home").Directory);
        Assert.Equal(Path.Combine("home", ".orca", "focus-todo"), StorePaths.Resolve(null, " ", "home").Directory);
    }
}
