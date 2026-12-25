using System.Runtime.InteropServices;

namespace Jarvis.Spatial;

/// <summary>Real readings: processor and memory from Windows, the card from NVIDIA's own library.</summary>
public sealed unsafe partial class Vitals
{
    [StructLayout(LayoutKind.Sequential)] struct Mem { public uint Size, Load; public ulong Total, Free, P1, P2, P3, P4, P5; }
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user); [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref Mem m);
    [DllImport("nvml", EntryPoint = "nvmlInit_v2")] static extern int NvInit(); [DllImport("nvml", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int NvDev(uint i, out nint d); [DllImport("nvml", EntryPoint = "nvmlDeviceGetUtilizationRates")] static extern int NvUse(nint d, uint* two); [DllImport("nvml", EntryPoint = "nvmlDeviceGetTemperature")] static extern int NvHeat(nint d, int which, out uint c);
    long _i, _k, _u; nint _d; readonly bool _nv;
    public Vitals() { try { _nv = NvInit() == 0 && NvDev(0, out _d) == 0; } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { } Read(); }
    [StructLayout(LayoutKind.Sequential)] struct Core { public long Idle, Kernel, User, Dpc, Intr; public uint Count, Pad; }
    [StructLayout(LayoutKind.Sequential)] struct Power { public byte Ac, Flag, Percent, Saver; public uint Life, Full; }
    [DllImport("ntdll")] static extern int NtQuerySystemInformation(int what, Core* at, int size, out int got); [DllImport("kernel32")] static extern bool GetSystemPowerStatus(out Power p);
    Core[] _was = []; long _rx = -1, _tx, _at; int _beat; System.Net.NetworkInformation.NetworkInterface? _net;
    /// <summary>The slower, wider readings the cockpit shows: every core, the network card in use, the drives and the battery.</summary>
    public void Fill(Readings o)
    {
        var (c, r, g, h) = Read(); o.Cpu = c; o.Ram = r; o.Gpu = g; o.Heat = h; var now = new Core[Environment.ProcessorCount]; int got; fixed (Core* p = now) if (NtQuerySystemInformation(8, p, now.Length * sizeof(Core), out got) != 0) now = []; else if (got / sizeof(Core) < now.Length) now = now[..(got / sizeof(Core))];
        if (_was.Length == now.Length && now.Length > 0) { var v = new float[now.Length]; for (int i = 0; i < v.Length; i++) { double all = now[i].Kernel + now[i].User - _was[i].Kernel - _was[i].User; v[i] = all > 0 ? (float)Math.Clamp(1 - (now[i].Idle - _was[i].Idle) / all, 0, 1) : 0; } o.Cores = v; } _was = now;
        if (_beat % 20 == 0)
        {
            _net = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0); _rx = -1;
            o.Drives = [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 2e9).Select(d => new Readings.Drive(d.Name[..1], d.TotalSize - d.AvailableFreeSpace, d.TotalSize))];
        }
        if (_net != null) { var s = _net.GetIPStatistics(); var t = System.Diagnostics.Stopwatch.GetTimestamp(); if (_rx >= 0) { var dt = (t - _at) / (double)System.Diagnostics.Stopwatch.Frequency; o.Down = Math.Max(0, s.BytesReceived - _rx) / dt; o.Up = Math.Max(0, s.BytesSent - _tx) / dt; } (_rx, _tx, _at) = (s.BytesReceived, s.BytesSent, t); }
        if (GetSystemPowerStatus(out var b) && (b.Flag & 128) == 0 && b.Percent <= 100) { o.Battery = b.Percent; o.Charging = b.Ac == 1; } else o.Battery = -1; _beat++; o.Beat = _beat;
    }
    public (float Cpu, float Ram, float Gpu, string Heat) Read()
    {
        GetSystemTimes(out var i, out var k, out var u); double all = k - _k + (u - _u), idle = i - _i; (_i, _k, _u) = (i, k, u); var m = new Mem { Size = (uint)sizeof(Mem) }; GlobalMemoryStatusEx(ref m); float g = 0; var h = "–"; if (_nv) { var two = stackalloc uint[2]; if (NvUse(_d, two) == 0) g = two[0] / 100f; if (NvHeat(_d, 0, out var c) == 0) h = c + "°"; }
        return ((float)(all > 0 ? Math.Clamp(1 - idle / all, 0, 1) : 0), m.Load / 100f, g, h);
    }
}

/// <summary>
/// How bright and how busy the desktop is around a window, so its glass can be dense over a page of text and thin over a quiet one.
/// Only a few hundred pixels from a thin frame outside the window are read, in memory, and nothing is kept.
/// </summary>
public static unsafe class Backdrop
{
    [DllImport("user32")] static extern nint GetDC(nint h); [DllImport("user32")] static extern int ReleaseDC(nint h, nint dc); [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint d); [DllImport("gdi32")] static extern nint CreateDIBSection(nint d, BMI* b, uint u, out nint bits, nint s, uint o); [DllImport("gdi32")] static extern nint SelectObject(nint d, nint o); [DllImport("gdi32")] static extern bool DeleteObject(nint o); [DllImport("gdi32")] static extern bool DeleteDC(nint d); [DllImport("gdi32")] static extern int SetStretchBltMode(nint d, int m); [DllImport("gdi32")] static extern bool StretchBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, int sw, int sh, uint rop);
    [StructLayout(LayoutKind.Sequential)] struct BMI { public int Size, W, H; public short Planes, Bits; public int C, I, X, Y, U, Im; public int Pad; }
    public static float[] Read((float X, float Y, float W, float H)[] at, int sw, int sh)
    {
        var r = new float[at.Length]; var scr = GetDC(0); var mem = CreateCompatibleDC(scr); var b = new BMI { Size = 40, W = 96, H = -4, Planes = 1, Bits = 32 }; var dib = CreateDIBSection(scr, &b, 0, out var bits, 0, 0); var old = SelectObject(mem, dib); SetStretchBltMode(mem, 3);
        for (int i = 0; i < at.Length; i++)
        {
            int x = (int)at[i].X, y = (int)at[i].Y, w = (int)at[i].W, h = (int)at[i].H, n = 0; (int X, int Y, int W, int H)[] s = [(x, y - 30, w, 8), (x, y + h + 24, w, 8), (x - 34, y, 8, h), (x + w + 28, y, 8, h)]; new Span<uint>((void*)bits, 384).Clear(); var use = new List<int>();
            foreach (var q in s) { if (q.X >= 0 && q.Y >= 0 && q.X + q.W <= sw && q.Y + q.H <= sh) { StretchBlt(mem, 0, n, 96, 1, scr, q.X, q.Y, q.W, q.H, 0xCC0020); use.Add(n); } n++; }
            float sum = 0, sq = 0; foreach (var k in use) for (int j = 0; j < 96; j++) { var p = ((uint*)bits)[k * 96 + j]; var v = ((p >> 16 & 255) * .30f + (p >> 8 & 255) * .59f + (p & 255) * .11f) / 255; sum += v; sq += v * v; }
            float c = 96f * use.Count, mean = use.Count > 0 ? sum / c : .3f, busy = use.Count > 0 ? MathF.Sqrt(Math.Max(0, sq / c - mean * mean)) : 0; r[i] = Math.Max(mean, .18f + busy * 3.2f); // text behind glass disturbs reading as much as brightness does
        }
        SelectObject(mem, old); DeleteObject(dib); DeleteDC(mem); ReleaseDC(0, scr); return r;
    }
}
