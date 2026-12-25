using System.Runtime.InteropServices;

namespace Jarvis.Shell.Interop;

[StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
[StructLayout(LayoutKind.Sequential)] public struct RECT
{
    public int Left, Top, Right, Bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
}

[StructLayout(LayoutKind.Sequential)] public struct MSG { public nint Hwnd; public uint Message; public nint WParam, LParam; public uint Time; public POINT Pt; }

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct WNDCLASSEX
{
    public int Size; public uint Style; public nint WndProc; public int ClsExtra, WndExtra; public nint Instance, Icon, Cursor, Background;
    public string? MenuName; public string ClassName; public nint IconSm;
}

public delegate nint WndProc(nint hwnd, uint msg, nint w, nint l);

/// <summary>The small set of user32/dwmapi entry points the shell needs. Nothing here sends input; that lives in Jarvis.Hands.</summary>
public static partial class Native
{
    public const uint WS_POPUP = 0x80000000;
    public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000,
        WS_EX_NOREDIRECTIONBITMAP = 0x200000, WS_EX_NOACTIVATE = 0x8000000;
    public const int GWL_EXSTYLE = -20;
    public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80;
    public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_SHOW = 5;
    public const uint WM_DESTROY = 2, WM_PAINT = 0xF, WM_CLOSE = 0x10, WM_ERASEBKGND = 0x14, WM_MOUSEACTIVATE = 0x21, WM_SETCURSOR = 0x20, WM_DISPLAYCHANGE = 0x7E,
        WM_KEYDOWN = 0x100, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_TIMER = 0x113, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202,
        WM_RBUTTONUP = 0x205, WM_MOUSEWHEEL = 0x20A, WM_MOUSELEAVE = 0x2A3, WM_DPICHANGED = 0x2E0, WM_HOTKEY = 0x312, WM_KILLFOCUS = 8, WM_APP = 0x8000,
        WM_SETTINGCHANGE = 0x1A, WM_POWERBROADCAST = 0x218, WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16, WM_IME_COMPOSITION = 0x10F;
    public const nint HWND_TOPMOST = -1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowEx(int ex, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] public static extern nint DefWindowProc(nint h, uint m, nint w, nint l);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(nint h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(nint h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern nint SetWindowLongPtr(nint h, int i, nint v);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] public static extern int GetMessage(out MSG m, nint h, uint a, uint b);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] public static extern bool PeekMessage(out MSG m, nint h, uint a, uint b, uint remove);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] public static extern nint DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] public static extern bool PostMessage(nint h, uint m, nint w, nint l);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] public static extern nint LoadCursor(nint inst, nint name);
    [DllImport("user32.dll")] public static extern nint SetCursor(nint c);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(nint h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint h);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] public static extern nint SetFocus(nint h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] public static extern nint SetTimer(nint h, nint id, uint ms, nint proc);
    [DllImport("user32.dll")] public static extern bool KillTimer(nint h, nint id);
    [DllImport("user32.dll")] public static extern nint MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint h, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern short GetKeyState(int vk);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] public static extern bool GetMonitorInfo(nint m, ref MONITORINFO i);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint m, int type, out uint x, out uint y);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(nint h, int attr, ref int v, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandle(string? n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SystemParametersInfoW")] public static extern bool SystemParametersInfo(uint a, uint p, out int v, uint f);

    [StructLayout(LayoutKind.Sequential)] struct TRACK { public int Size; public uint Flags; public nint Hwnd; public uint Hover; }
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACK t);
    public static void TrackLeave(nint h) { var t = new TRACK { Size = Marshal.SizeOf<TRACK>(), Flags = 2, Hwnd = h }; TrackMouseEvent(ref t); }

    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)] public struct DispatcherQueueOptions { public int Size, ThreadType, ApartmentType; }
    [DllImport("CoreMessaging.dll")] public static extern int CreateDispatcherQueueController(DispatcherQueueOptions o, out nint controller);
}

/// <summary>Direct vtable calls for the classic-COM side of Windows.UI.Composition (CsWinRT cannot cast to these interfaces).</summary>
public static unsafe class CompInterop
{
    static readonly Guid DesktopInterop = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
    static readonly Guid Interop = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
    static readonly Guid SurfaceInterop = new("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE");

    static nint Query(object o, Guid iid)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((WinRT.IWinRTObject)o).NativeObject.ThisPtr, in iid, out var p));
        return p;
    }

    public static nint CreateDesktopWindowTarget(object compositor, nint hwnd, bool topmost)
    {
        var p = Query(compositor, DesktopInterop);
        try { nint r; Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)(*(void***)p)[3])(p, hwnd, topmost ? 1 : 0, &r)); return r; }
        finally { Marshal.Release(p); }
    }

    public static nint SurfaceForSwapChain(object compositor, nint chain)
    {
        var p = Query(compositor, Interop);
        try { nint r; Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(void***)p)[4])(p, chain, &r)); return r; }
        finally { Marshal.Release(p); }
    }

    public static nint CreateGraphicsDevice(object compositor, nint device)
    {
        var p = Query(compositor, Interop);
        try { nint r; Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(void***)p)[5])(p, device, &r)); return r; }
        finally { Marshal.Release(p); }
    }

    public static void Draw(object surface, Guid iid, Action<nint, POINT> paint)
    {
        var p = Query(surface, SurfaceInterop);
        try
        {
            nint dc; POINT off;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, RECT*, Guid*, nint*, POINT*, int>)(*(void***)p)[3])(p, null, &iid, &dc, &off));
            try { paint(dc, off); }
            finally { Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int>)(*(void***)p)[4])(p)); }
        }
        finally { Marshal.Release(p); }
    }
}
