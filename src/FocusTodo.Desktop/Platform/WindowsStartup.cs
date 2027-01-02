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

    public void RefreshPath()
    {
        var current = read();
        if (!string.IsNullOrEmpty(current) && !string.Equals(current, command, StringComparison.OrdinalIgnoreCase))
            write(command);
    }
}
