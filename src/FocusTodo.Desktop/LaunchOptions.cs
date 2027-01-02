using FocusTodo.Core;

namespace FocusTodo.Desktop;

public record LaunchOptions(
    StorePaths Paths,
    string? Mode,
    string? Theme,
    bool Tray,
    bool Hotkey,
    string? CaptureDir,
    bool DisableOrca = false,
    bool CaptureShowcase = false,
    bool CaptureSliceKeyframes = false,
    bool CaptureDrawerKeyframes = false,
    bool CaptureEnterKeyframes = false)
{
    public bool HasExplicitDataDirectory { get; private init; }

    public bool AllowsBackgroundUpdates => CaptureDir == null && !HasExplicitDataDirectory &&
        Path.GetRelativePath(StorePaths.Resolve(environment: "").Directory, Paths.Directory) == ".";

    public static LaunchOptions Parse(string[] args, string? environment = null)
    {
        string? directory = null, theme = null, capture = null, mode = null;
        bool tray = true, hotkey = true, offline = false, showcase = false, sliceKeyframes = false, drawerKeyframes = false, enterKeyframes = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length && !args[i].StartsWith("--") && !string.IsNullOrWhiteSpace(args[i])
                ? args[i].Trim() : throw new ArgumentException("缺少参数值");
            switch (args[i])
            {
                case "--disable-orca": offline = true; break;
                case "--no-tray": tray = false; break;
                case "--no-hotkey": hotkey = false; break;
                case "--data-dir": directory = Value(); break;
                case "--theme": theme = Value(); break;
                case "--capture-dir": capture = Value(); break;
                case "--capture-showcase": showcase = true; break;
                case "--capture-slice-keyframes": sliceKeyframes = true; break;
                case "--capture-drawer-keyframes": drawerKeyframes = true; break;
                case "--capture-enter-keyframes": enterKeyframes = true; break;
                case "--window-mode": mode = Value(); break;
                default: throw new ArgumentException($"未知参数 {args[i]}");
            }
        }
        if (theme is not (null or "dark" or "light") || mode is not (null or "desktop" or "wide" or "drawer" or "expanded"))
            throw new ArgumentException("无效的主题或窗口模式");
        if ((showcase || sliceKeyframes || drawerKeyframes || enterKeyframes) && capture == null)
            throw new ArgumentException("--capture-showcase / --capture-slice-keyframes / --capture-drawer-keyframes / --capture-enter-keyframes 需要配合 --capture-dir 使用");
        if (capture != null)
        {
            var home = StorePaths.Resolve(environment: "").Directory;
            if (directory == null || Path.GetRelativePath(home, directory) == ".")
                throw new ArgumentException("离屏截图需要独立的 --data-dir");
            tray = hotkey = false;
        }
        return new(StorePaths.Resolve(directory, environment), mode, theme, tray, hotkey, capture, offline || capture != null,
            showcase, sliceKeyframes, drawerKeyframes, enterKeyframes)
        {
            HasExplicitDataDirectory = directory != null
        };
    }
}
