using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace FocusTodo.Desktop.Platform;

public static class EdgeHandleWin32
{
    public const uint WsPopup = 0x80000000u;
    public const uint WsClipSiblings = 0x04000000u;
    public const uint WsClipChildren = 0x02000000u;
    public const uint WsOverlappedWindow = 0x00CF0000u;
    public const uint WsBorder = 0x00800000u;
    public const uint WsDlgFrame = 0x00400000u;

    public const uint WsExTopmost = 0x00000008u;
    public const uint WsExToolWindow = 0x00000080u;
    public const uint WsExAppWindow = 0x00040000u;
    public const uint WsExNoActivate = 0x08000000u;

    public const uint WmDpiChanged = 0x02E0u;

    private const uint WmGetMinMaxInfo = 0x0024u;
    private const uint WmMouseActivate = 0x0021u;
    private const nint MaNoActivate = 3;

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;

    private static readonly nint HwndTopmost = -1;
    private const uint SwpNoSize = 0x0001u;
    private const uint SwpNoMove = 0x0002u;
    private const uint SwpNoZOrder = 0x0004u;
    private const uint SwpNoActivate = 0x0010u;
    private const uint SwpFrameChanged = 0x0020u;
    private const uint SwpNoOwnerZOrder = 0x0200u;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hwnd, nint hwndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hwnd, int index, nint newLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(nint hwnd, int index, int newLong);

    private static nint GetWindowLongPtr(nint hwnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : GetWindowLong32(hwnd, index);

    private static nint SetWindowLongPtr(nint hwnd, int index, nint value) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, index, value) : SetWindowLong32(hwnd, index, (int)value);

    public static (uint Style, uint ExStyle) ApplyStyles(uint style, uint exStyle)
    {
        uint nextStyle = (style & ~(WsOverlappedWindow | WsBorder | WsDlgFrame))
            | WsPopup | WsClipSiblings | WsClipChildren;
        uint nextExStyle = (exStyle & ~WsExAppWindow)
            | WsExToolWindow | WsExNoActivate | WsExTopmost;
        return (nextStyle, nextExStyle);
    }

    public static void PatchMinMaxInfo(ref MinMaxInfo info)
    {
        info.MinTrackSize = new NativePoint(1, 1);
    }

    public static IDisposable? Attach(Window edgeWindow, Action? onDpiChanged = null)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (edgeWindow.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == 0)
            return null;

        var registration = new Registration(edgeWindow, onDpiChanged);

        // Apply styles immediately to the already-created HWND before first Show().
        var currentStyle = unchecked((uint)GetWindowLongPtr(hwnd, GwlStyle).ToInt64());
        var currentExStyle = unchecked((uint)GetWindowLongPtr(hwnd, GwlExStyle).ToInt64());
        var (nextStyle, nextExStyle) = ApplyStyles(currentStyle, currentExStyle);
        SetWindowLongPtr(hwnd, GwlStyle, unchecked((nint)(nuint)nextStyle));
        SetWindowLongPtr(hwnd, GwlExStyle, unchecked((nint)(nuint)nextExStyle));
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);

        return registration;
    }

    public static bool TryGetNativeRect(Window edgeWindow, out NativeRect rect)
    {
        rect = default;
        if (!OperatingSystem.IsWindows()) return false;
        if (edgeWindow.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == 0)
            return false;
        return GetWindowRect(hwnd, out rect);
    }

    public static void EnforceNativeBounds(Window edgeWindow, PixelPoint position, int physicalWidth, int physicalHeight)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (edgeWindow.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == 0)
            return;

        SetWindowPos(
            hwnd,
            HwndTopmost,
            position.X,
            position.Y,
            Math.Max(1, physicalWidth),
            Math.Max(1, physicalHeight),
            SwpNoActivate | SwpNoOwnerZOrder);
    }

    private sealed class Registration : IDisposable
    {
        private readonly Window window;
        private readonly Action? onDpiChanged;
        private readonly Win32Properties.CustomWindowStylesCallback stylesCallback;
        private readonly Win32Properties.CustomWndProcHookCallback wndProcCallback;
        private bool disposed;

        public Registration(Window window, Action? onDpiChanged)
        {
            this.window = window;
            this.onDpiChanged = onDpiChanged;
            stylesCallback = ApplyStyles;
            wndProcCallback = ProcessWndProc;
            Win32Properties.AddWindowStylesCallback(window, stylesCallback);
            Win32Properties.AddWndProcHookCallback(window, wndProcCallback);
        }

        private nint ProcessWndProc(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo && lParam != 0)
            {
                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                PatchMinMaxInfo(ref info);
                Marshal.StructureToPtr(info, lParam, fDeleteOld: false);
                handled = true;
                return 0;
            }
            if (msg == WmMouseActivate)
            {
                handled = true;
                return MaNoActivate;
            }
            if (msg == WmDpiChanged && !disposed)
            {
                // Let Avalonia process WM_DPICHANGED (updating scaling and applying OS suggested rect),
                // then notify DrawerShell to re-assert exact right-edge bounds once the message returns.
                onDpiChanged?.Invoke();
            }
            return 0;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Win32Properties.RemoveWindowStylesCallback(window, stylesCallback);
            Win32Properties.RemoveWndProcHookCallback(window, wndProcCallback);
        }
    }
}
