using Jarvis.Shell.Interop;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace Jarvis.Shell.Render;

/// <summary>A borderless window with no pixels of its own: only the visuals attached to <see cref="Root"/> exist.</summary>
public sealed class OverlayWindow : IDisposable
{
    const string Class = "JarvisSurface";
    static readonly WndProc Proc = Dispatch;
    static readonly Dictionary<nint, OverlayWindow> Map = [];
    static bool _registered;
    readonly DesktopWindowTarget _target;

    public nint Handle { get; }
    public ContainerVisual Root { get; }
    public bool Visible { get; private set; }
    /// <summary>Return non-null to handle a message.</summary>
    public Func<uint, nint, nint, nint?>? OnMessage { get; set; }

    public OverlayWindow(Gpu gpu, string title, int x, int y, int w, int h, bool clickThrough, bool activatable = false)
    {
        if (!_registered)
        {
            var c = new WNDCLASSEX { Size = System.Runtime.InteropServices.Marshal.SizeOf<WNDCLASSEX>(), ClassName = Class, Instance = Native.GetModuleHandle(null),
                WndProc = System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(Proc), Cursor = Native.LoadCursor(0, 32512) };
            if (Native.RegisterClassEx(ref c) == 0) throw new System.ComponentModel.Win32Exception();
            _registered = true;
        }
        var ex = Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW;
        if (clickThrough) ex |= Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED;
        if (!activatable) ex |= Native.WS_EX_NOACTIVATE;
        Handle = Native.CreateWindowEx(ex, Class, title, Native.WS_POPUP, x, y, w, h, 0, 0, Native.GetModuleHandle(null), 0);
        if (Handle == 0) throw new System.ComponentModel.Win32Exception();
        Map[Handle] = this;
        if (clickThrough) Native.SetLayeredWindowAttributes(Handle, 0, 255, 2);
        int on = 1;
        Native.DwmSetWindowAttribute(Handle, 17, ref on, 4); // DWMWA_USE_HOSTBACKDROPBRUSH
        _target = gpu.CreateTarget(Handle);
        Root = gpu.Compositor.CreateContainerVisual();
        Root.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        _target.Root = Root;
    }

    public void Show(bool activate = false)
    {
        Native.ShowWindow(Handle, activate ? Native.SW_SHOW : Native.SW_SHOWNOACTIVATE);
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        Visible = true;
    }

    public void Hide() { Native.ShowWindow(Handle, Native.SW_HIDE); Visible = false; }
    public void Move(int x, int y, int w, int h) => Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);

    static nint Dispatch(nint h, uint m, nint w, nint l)
    {
        if (Map.TryGetValue(h, out var win))
        {
            try { if (win.OnMessage?.Invoke(m, w, l) is { } r) return r; }
            catch (Exception e) { Log.Error("window message", e); }
        }
        return m == Native.WM_MOUSEACTIVATE && (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE) & Native.WS_EX_NOACTIVATE) != 0 ? 3 : Native.DefWindowProc(h, m, w, l);
    }

    public void Dispose() { _target.Dispose(); Map.Remove(Handle); Native.DestroyWindow(Handle); }
}
