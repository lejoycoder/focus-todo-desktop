using System.Text.Json;

namespace FocusTodo.Core;

public sealed record DesktopSettings : Extensible
{
    public string Theme { get; init; } = "dark";
    public int DrawerWidth { get; init; } = 420;
    public int WideWidth { get; init; } = 920;
    public int WideHeight { get; init; } = 780;
    public int? WideX { get; init; }
    public int? WideY { get; init; }
    public bool IncludeArchived { get; init; }
    public bool Pinned { get; init; }
    public string GlobalHotkey { get; init; } = "";
    public bool StartAtLogin { get; init; }
    public bool AutoTickOnItemDone { get; init; }
    public int ArchiveAfterDays { get; init => field = Math.Clamp(value, 0, 3650); } = 14;
    public bool DueReminders { get; init; } = true;
}

public sealed class DesktopSettingsStore(StorePaths paths)
{
    public async Task<DesktopSettings> ReadAsync()
    {
        try
        {
            var json = await File.ReadAllTextAsync(paths.SettingsFile);
            return JsonSerializer.Deserialize<DesktopSettings>(json, StoreJson.Options) ?? new();
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public Task SaveAsync(DesktopSettings settings) => AtomicFile.WriteAsync(paths.SettingsFile,
        JsonSerializer.Serialize(settings, StoreJson.Options) + "\n");
}
