using System.Text.Json;
using System.Text.RegularExpressions;

namespace FocusTodo.Core;

public sealed class StableUpdate
{
    public static Version ParseVersion(string value)
    {
        if (!Regex.IsMatch(value, @"\A(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}\z") ||
            !Version.TryParse(value, out var version))
            throw new InvalidDataException("版本号格式不正确");
        return version;
    }

    public const string Releases = "https://github.com/lejoycoder/focus-todo-desktop/releases";
    public const string Installer = "FocusTodoSetup.exe";
    public const int SizeLimit = 15_000_000;
    public Version Version { get; }
    public Uri DownloadUrl => new($"{Releases}/download/v{Version}/{Installer}");
    public string ReleaseUrl => $"{Releases}/tag/v{Version}";
    public string Sha256 { get; }
    public long? Size { get; }
    public string Notes { get; }

    private record Manifest(string Version, string Tag, string AssetName, string DownloadUrl,
        string Sha256, long? Size, string ReleaseUrl, string? Notes);

    private StableUpdate(Manifest data)
    {
        Version = ParseVersion(data.Version ?? "");
        if (data.Tag != $"v{Version}" || data.AssetName != Installer ||
            data.DownloadUrl != DownloadUrl.AbsoluteUri || data.ReleaseUrl != ReleaseUrl ||
            data.Size is <= 0 or >= SizeLimit || !Regex.IsMatch(data.Sha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("更新清单中的版本、安装包或校验信息有误");
        Sha256 = data.Sha256!;
        Size = data.Size;
        Notes = data.Notes?.Trim() ?? "";
    }

    public static StableUpdate Parse(string json)
    {
        var data = JsonSerializer.Deserialize<Manifest>(json, JsonSerializerOptions.Web);
        return new(data ?? throw new InvalidDataException("更新清单为空"));
    }
}

public sealed class UpdateSession
{
    private readonly HashSet<Version> prompted = [];

    public bool TryPrompt(Version version, DesktopSettings settings) =>
        settings.SkippedVersion != version.ToString() && prompted.Add(version);
}
