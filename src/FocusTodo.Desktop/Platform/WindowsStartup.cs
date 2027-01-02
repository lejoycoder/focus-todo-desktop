using FocusTodo.Core;
using Microsoft.Win32;
using System.Runtime.Versioning;

namespace FocusTodo.Desktop.Platform;

public interface IStartup
{
    bool Enabled { get; set; }
}

internal sealed class WindowsStartup(Func<string?> read, Action<string?> write, string processPath) : IStartup
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "FocusTodoDesktop";
    private readonly string command = $"\"{processPath}\"";

    [SupportedOSPlatform("windows")]
    public static WindowsStartup Create(string path) => new(
        () =>
        {
            using var run = Registry.CurrentUser.OpenSubKey(Key);
            return run?.GetValue(Name) as string;
        },
        value =>
        {
            using var run = Registry.CurrentUser.CreateSubKey(Key);
            if (value != null) run.SetValue(Name, value);
            else run.DeleteValue(Name, false);
        }, path);

    public bool Enabled
    {
        get => !string.IsNullOrEmpty(read());
        set => write(value ? command : null);
    }

    public WindowsStartup? InitializeFor(LaunchOptions options)
    {
        if (options.CaptureDir != null || options.HasExplicitDataDirectory ||
            Path.GetRelativePath(StorePaths.Resolve(environment: "").Directory, options.Paths.Directory) != ".")
            return null;

        RefreshPath();
        return this;
    }

    public void RefreshPath()
    {
        var current = read()?.TrimStart();
        if (string.IsNullOrEmpty(current)) return;

        // Only replace the executable token. Keep the argument tail, including its original quoting.
        bool quoted = current[0] == '"';
        int end = quoted ? current.IndexOf('"', 1) : current.IndexOfAny([' ', '\t']);
        if (end < 0)
        {
            if (quoted) return;
            end = current.Length;
        }
        var executable = quoted ? current[1..end] : current[..end];
        int tail = quoted ? end + 1 : end;
        if (tail < current.Length && !char.IsWhiteSpace(current[tail])) return;
        if (!Path.GetFileName(executable.Replace('\\', '/')).Equals("FocusTodo.Desktop.exe", StringComparison.OrdinalIgnoreCase)
            || executable.Equals(processPath, StringComparison.OrdinalIgnoreCase)) return;
        write(command + current[tail..]);
    }
}
