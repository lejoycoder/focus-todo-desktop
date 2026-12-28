using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FocusTodo.Desktop.Platform;

public sealed class GlobalHotkeys : IDisposable
{
    private const uint ControlAlt = 0x0002 | 0x0001 | 0x4000; // MOD_NOREPEAT
    private const uint Shift = 0x0004;
    private const uint Period = 0xBE;
    private const uint HotkeyMessage = 0x0312;
    private readonly Window window;
    private readonly nint handle;
    private readonly Action toggle;
    private readonly Action quickAdd;
    private readonly Dictionary<int, Action> registered = [];
    private bool hooked;
    private bool enabled;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);

    public GlobalHotkeys(Window window, Action toggle, Action quickAdd, bool initiallyEnabled = true)
    {
        this.window = window;
        this.toggle = toggle;
        this.quickAdd = quickAdd;
        handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle == 0) return;
        Win32Properties.AddWndProcHookCallback(window, Process);
        hooked = true;
        SetEnabled(initiallyEnabled);
    }

    public bool Enabled => enabled;
    public bool ToggleRegistered => registered.ContainsKey(1);
    public bool QuickAddRegistered => registered.ContainsKey(2);

    public void SetEnabled(bool value)
    {
        if (handle == 0 || enabled == value) return;
        enabled = value;
        if (enabled)
        {
            if (RegisterHotKey(handle, 1, ControlAlt, Period)) registered[1] = toggle;
            if (RegisterHotKey(handle, 2, ControlAlt | Shift, Period)) registered[2] = quickAdd;
        }
        else
        {
            UnregisterAll();
        }
    }

    private void UnregisterAll()
    {
        foreach (var id in registered.Keys.ToArray()) UnregisterHotKey(handle, id);
        registered.Clear();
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

    private string StatusOf(int id) => !enabled ? "已关闭" : registered.ContainsKey(id) ? "已注册" : "冲突 / 未注册";
    public string ToggleStatus => StatusOf(1);
    public string QuickAddStatus => StatusOf(2);
    public string Status => $"Ctrl + Alt + .    {ToggleStatus}\nCtrl + Alt + Shift + .    {QuickAddStatus}";

    public void Dispose()
    {
        if (handle == 0) return;
        if (hooked)
        {
            Win32Properties.RemoveWndProcHookCallback(window, Process);
            hooked = false;
        }
        UnregisterAll();
        enabled = false;
    }
}
