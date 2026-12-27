namespace FocusTodo.Core;

public sealed record StorePaths(string Directory)
{
    public string StoreFile => Path.Combine(Directory, "store.json");
    public string SettingsFile => Path.Combine(Directory, "desktop-settings.json");
    public string LockFile => Path.Combine(Directory, "store.lock");

    public static StorePaths Resolve(string? dataDir = null, string? environment = null, string? home = null)
    {
        environment ??= Environment.GetEnvironmentVariable("ORCA_FOCUS_TODO_DIR");
        if (!string.IsNullOrWhiteSpace(dataDir)) return new(dataDir.Trim());
        if (!string.IsNullOrWhiteSpace(environment)) return new(environment.Trim());
        return new(Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".orca", "focus-todo"));
    }
}
