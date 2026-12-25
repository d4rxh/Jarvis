using System.Numerics;
using Jarvis.Shell.Interop;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.DirectX;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace Jarvis.Shell.Render;

/// <summary>
/// Owns the GPU devices and the Windows compositor. Everything on screen is a retained visual animated by DWM itself,
/// so motion stays smooth at the display's refresh rate even while this process is busy, and costs nothing when still.
/// </summary>
public sealed class Gpu : IDisposable
{
    readonly nint _dispatcher;
    readonly ID3D11Device _d3d;
    readonly ID2D1Device _d2dDevice;
    public ID3D11Device D3D => _d3d;
    public ID2D1Factory1 D2D { get; }
    public IDWriteFactory5 DWrite { get; }
    public Compositor Compositor { get; }
    public CompositionGraphicsDevice Graphics { get; }

    public Gpu()
    {
        var o = new Native.DispatcherQueueOptions { Size = 12, ThreadType = 2, ApartmentType = 0 };
        System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(Native.CreateDispatcherQueueController(o, out _dispatcher));
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, [Vortice.Direct3D.FeatureLevel.Level_11_0], out ID3D11Device? d3d).CheckError();
        D2D = Vortice.Direct2D1.D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.MultiThreaded);
        _d3d = d3d!;
        using var dxgi = _d3d.QueryInterface<IDXGIDevice>();
        _d2dDevice = D2D.CreateDevice(dxgi);
        DWrite = Vortice.DirectWrite.DWrite.DWriteCreateFactory<IDWriteFactory5>();
        Compositor = new Compositor();
        var g = CompInterop.CreateGraphicsDevice(Compositor, _d2dDevice.NativePointer);
        Graphics = CompositionGraphicsDevice.FromAbi(g);
        System.Runtime.InteropServices.Marshal.Release(g);
    }

    public DesktopWindowTarget CreateTarget(nint hwnd)
    {
        var t = CompInterop.CreateDesktopWindowTarget(Compositor, hwnd, true);
        var target = DesktopWindowTarget.FromAbi(t);
        System.Runtime.InteropServices.Marshal.Release(t);
        return target;
    }

    /// <summary>Draws once with Direct2D into a composition surface. Coordinates are physical pixels.</summary>
    public CompositionDrawingSurface Draw(int w, int h, Action<ID2D1DeviceContext> paint)
    {
        var s = Graphics.CreateDrawingSurface2(new SizeInt32(Math.Max(1, w), Math.Max(1, h)), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
        Redraw(s, paint);
        return s;
    }

    public static void Redraw(CompositionDrawingSurface s, Action<ID2D1DeviceContext> paint)
    {
        CompInterop.Draw(s, typeof(ID2D1DeviceContext).GUID, (p, off) =>
        {
            using var dc = new ID2D1DeviceContext(p);
            dc.SetDpi(96, 96);
            dc.Transform = Matrix3x2.CreateTranslation(off.X, off.Y);
            dc.Clear(new Vortice.Mathematics.Color4(0, 0, 0, 0));
            dc.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
            paint(dc);
        });
    }

    public void Dispose() { Graphics.Dispose(); Compositor.Dispose(); DWrite.Dispose(); _d2dDevice.Dispose(); D2D.Dispose(); _d3d.Dispose(); }
}
