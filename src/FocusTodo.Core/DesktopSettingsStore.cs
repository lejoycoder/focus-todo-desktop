using System.Text.Json;

namespace FocusTodo.Core;

public sealed record DesktopSettings : Extensible
{
    public const int CurrentVersion = 2;
    public const int DefaultDrawerWidth = 420;
    public const int MinDrawerWidth = 360;
    public const int MaxDrawerWidth = 560;

    public static int ClampDrawerWidth(int value) =>
        value <= 0 ? DefaultDrawerWidth : Math.Clamp(value, MinDrawerWidth, MaxDrawerWidth);

    public static int ClampInteractiveDrawerWidth(double value) =>
        !double.IsFinite(value)
            ? DefaultDrawerWidth
            : (int)Math.Clamp(Math.Round(value), MinDrawerWidth, MaxDrawerWidth);

    public int SettingsVersion { get; init; } = CurrentVersion;
    public string DefaultWindowMode { get; init; } = "desktop";
    public bool CloseToTray { get; init; } = true;
    public string Theme { get; init; } = "dark";
    public int DrawerWidth { get; init => field = ClampDrawerWidth(value); } = DefaultDrawerWidth;
    public int DrawerCollapseDelayMs { get; init => field = Math.Clamp(value, 0, 10000); } = 350;
    public int WideWidth { get; init; } = 1140;
    public int WideHeight { get; init; } = 740;
    public int? WideX { get; init; }
    public int? WideY { get; init; }
    public bool SidebarCollapsed { get; init; }
    public bool IncludeArchived { get; init; }
    public bool Pinned { get; init; }
    public bool GlobalHotkeysEnabled { get; init; } = true;
    public string GlobalHotkey { get; init; } = "";
    public bool StartAtLogin { get; init; }
    public bool AutoTickOnItemDone { get; init; }
    public int ArchiveAfterDays { get; init => field = Math.Clamp(value, 0, 3650); } = 14;
    public bool DueReminders { get; init; } = true;
    public bool CompleteSliceAnimationEnabled { get; init; } = true;
    public bool CompleteSliceSoundEnabled { get; init; } = true;
    public bool AutoCheckUpdates { get; init; } = true;
    public DateTimeOffset? LastUpdateCheckUtc { get; init; }
    public string? SkippedVersion { get; init; }
    public bool GroupByCategory { get; init; } = true;
}

public sealed class DesktopSettingsStore(StorePaths paths)
{
    public async Task<DesktopSettings> ReadAsync()
    {
        try
        {
            var json = await File.ReadAllTextAsync(paths.SettingsFile);
            using var doc = JsonDocument.Parse(json);
            var version = doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("settingsVersion", out var v) && v.TryGetInt32(out var parsed)
                ? parsed : 0;
            var loaded = JsonSerializer.Deserialize<DesktopSettings>(json, StoreJson.Options) ?? new();
            if (version > DesktopSettings.CurrentVersion)
                return loaded with { SettingsVersion = version };
            if (version < DesktopSettings.CurrentVersion)
            {
                bool legacyDefaultSize = loaded.WideWidth == 920 && loaded.WideHeight == 780 &&
                    loaded.WideX == null && loaded.WideY == null;
                loaded = loaded with
                {
                    SettingsVersion = DesktopSettings.CurrentVersion,
                    DefaultWindowMode = "desktop",
                    CloseToTray = true,
                    WideWidth = legacyDefaultSize ? 1140 : loaded.WideWidth,
                    WideHeight = legacyDefaultSize ? 740 : loaded.WideHeight
                };
            }
            return loaded with
            {
                DefaultWindowMode = loaded.DefaultWindowMode == "drawer" ? "drawer" : "desktop",
                Theme = loaded.Theme == "light" ? "light" : "dark"
            };
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public Task SaveAsync(DesktopSettings settings) => AtomicFile.WriteAsync(paths.SettingsFile,
        JsonSerializer.Serialize(
            settings with { SettingsVersion = Math.Max(settings.SettingsVersion, DesktopSettings.CurrentVersion) },
            StoreJson.Options) + "\n");
}
