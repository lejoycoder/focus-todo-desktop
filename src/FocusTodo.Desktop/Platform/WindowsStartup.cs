using Microsoft.Win32;
using System.Runtime.Versioning;

namespace FocusTodo.Desktop.Platform;

public interface IStartup
{
    bool Enabled { get; set; }
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsStartup : IStartup
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "FocusTodoDesktop";

    public bool Enabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Key);
            return run?.GetValue(Name) is string { Length: > 0 };
        }
        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(Key);
            if (value) run.SetValue(Name, $"\"{Environment.ProcessPath}\"");
            else run.DeleteValue(Name, false);
        }
    }
}
