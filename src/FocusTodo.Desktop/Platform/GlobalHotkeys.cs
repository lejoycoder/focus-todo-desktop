using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FocusTodo.Desktop.Platform;

internal sealed class GlobalHotkeys : IDisposable
{
    private const uint ControlAlt = 0x0002 | 0x0001 | 0x4000; // MOD_NOREPEAT
    private const uint Shift = 0x0004;
    private const uint Period = 0xBE;
    private const uint HotkeyMessage = 0x0312;
    private readonly Window window;
    private readonly nint handle;
    private readonly Dictionary<int, Action> registered = [];

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);

    public GlobalHotkeys(Window window, Action toggle, Action quickAdd)
    {
        this.window = window;
        handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle == 0) return;
        Win32Properties.AddWndProcHookCallback(window, Process);
        if (RegisterHotKey(handle, 1, ControlAlt, Period)) registered.Add(1, toggle);
        if (RegisterHotKey(handle, 2, ControlAlt | Shift, Period)) registered.Add(2, quickAdd);
    }

    private nint Process(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == HotkeyMessage && registered.TryGetValue((int)wParam, out var action))
        {
            handled = true;
            Dispatcher.UIThread.Post(action);
        }
        return 0;
    }

    private string StatusOf(int id) => registered.ContainsKey(id) ? "已注册" : "注册失败";
    public string Status => $"Ctrl + Alt + .    {StatusOf(1)}\nCtrl + Alt + Shift + .    {StatusOf(2)}";

    public void Dispose()
    {
        if (handle == 0) return;
        Win32Properties.RemoveWndProcHookCallback(window, Process);
        foreach (var id in registered.Keys) UnregisterHotKey(handle, id);
    }
}
