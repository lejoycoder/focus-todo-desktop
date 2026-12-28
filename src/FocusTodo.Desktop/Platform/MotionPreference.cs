using System.Runtime.InteropServices;

namespace FocusTodo.Desktop.Platform;

public interface IMotionPreference
{
    bool PrefersReducedMotion { get; }
}

public sealed class FixedMotionPreference(bool prefersReducedMotion) : IMotionPreference
{
    public bool PrefersReducedMotion => prefersReducedMotion;
}

public sealed class WindowsMotionPreference : IMotionPreference
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);

    public bool PrefersReducedMotion
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                return SystemParametersInfoW(SpiGetClientAreaAnimation, 0, out var enabled, 0) && enabled == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
