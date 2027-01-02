using Microsoft.Win32;

namespace FocusTodo.Desktop;

public static class UpdateInstallation
{
    public static bool Matches(string? executable, string? registeredDirectory) =>
        !string.IsNullOrWhiteSpace(registeredDirectory) && Path.IsPathFullyQualified(registeredDirectory) &&
        string.Equals(executable, Path.Combine(registeredDirectory, "FocusTodo.Desktop.exe"),
            StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(registeredDirectory, "unins000.exe"));

    public static bool IsInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            const string key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\lejoycoder.FocusTodo.Desktop_is1";
            using var uninstall = Registry.CurrentUser.OpenSubKey(key);
            return Matches(Environment.ProcessPath, uninstall?.GetValue("InstallLocation") as string);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
