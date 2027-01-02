using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FocusTodo.Desktop.Platform;

internal static class WindowsIntegration
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(nint hwnd);

    public static Task FocusOrcaAsync() => Task.Run(async () =>
    {
        if (!OperatingSystem.IsWindows()) return;
        static bool Focus(nint handle)
        {
            if (IsIconic(handle)) ShowWindowAsync(handle, 9);
            BringWindowToTop(handle);
            return SetForegroundWindow(handle);
        }
        var processes = Process.GetProcessesByName("Orca");
        try
        {
            foreach (var process in processes)
            {
                if (process.MainWindowHandle == 0) continue;
                var handle = process.MainWindowHandle;
                if (Focus(handle))
                {
                    await Task.Delay(250);
                    Focus(handle);
                    return;
                }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
    });

    // NOTIFYICONDATAW, version 2. Use a separate hidden icon for native balloons.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Balloon
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int action, ref Balloon data);

    public static void Notify(nint window, string? message)
    {
        var data = new Balloon
        {
            Size = Marshal.SizeOf<Balloon>(), Window = window, Id = 42, Title = "Focus Todo",
            Tip = "Focus Todo", Info = message is { Length: > 255 } ? message[..254] + "…" : message ?? "", InfoFlags = 1, Flags = 8, State = 1, StateMask = 1
        };
        if (message == null) { Shell_NotifyIcon(2, ref data); return; }
        Shell_NotifyIcon(0, ref data);
        data.Flags = 16;
        Shell_NotifyIcon(1, ref data);
    }
}
