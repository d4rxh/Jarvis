using System.Diagnostics;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Jarvis.Core.Mind;
using Microsoft.Win32;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Jarvis.Hands;

/// <summary>
/// Notices what the PC is being used for. It reads window titles and device-in-use flags; it never records the screen,
/// never reads keystrokes, and keeps only the host of a web address, never the full address.
/// </summary>
public sealed class Eyes
{
    static readonly string[] Recorders = ["obs64", "obs32", "recordly", "camtasia", "camrecorder", "bandicam", "screenrec", "loom", "nvidia share"];
    static readonly string[] Renderers = ["ffmpeg", "aerender", "adobe media encoder", "handbrake", "handbrakecli"];
    static readonly HashSet<string> Browsers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen"];
    (nint H, string Title, string? Host) _host; Doing _was = Doing.Unknown; DateTimeOffset _since = DateTimeOffset.Now; DateTimeOffset _heavy; bool _rendering, _downloading;

    public static double Idle => unchecked((uint)Environment.TickCount - Win.LastInput()) / 1000.0;

    public Presence Look(IReadOnlyCollection<string> projectWords, DateTimeOffset now)
    {
        var f = Desk.Front(); Window w;
        if (f == null) w = new("", "");
        else
        {
            var full = Win.SHQueryUserNotificationState(out var s) == 0 && s is 2 or 3 or 4;
            w = new(f.App, f.Title, f.Path, Browsers.Contains(f.App.ToLowerInvariant()) ? Host(f) : null, full);
        }
        var mic = InUse("microphone"); var cap = InUse("graphicsCaptureProgrammatic").Concat(InUse("graphicsCaptureWithoutBorder")).ToList();
        var recording = mic.Concat(cap).Any(a => Recorders.Any(r => a.Contains(r, StringComparison.OrdinalIgnoreCase)));
        if (now - _heavy > TimeSpan.FromSeconds(20)) { _heavy = now; _rendering = Busy(); _downloading = Downloading(); }
        var act = f != null && Desk.Own.Contains(f.Pid) ? new Jarvis.Core.Mind.Activity(_was, .3, "JARVIS is in front", w) : ActivityReader.Read(w, projectWords, Idle);
        if (act.Kind != _was) { _was = act.Kind; _since = now; }
        return new(now, act, now - _since, recording, _rendering, _downloading, mic.Any(a => !a.Contains("itachi", StringComparison.OrdinalIgnoreCase)), Idle);
    }

    /// <summary>Programs Windows itself says are using a device right now.</summary>
    static List<string> InUse(string device)
    {
        var list = new List<string>();
        using var root = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{device}");
        if (root == null) return list;
        void Scan(RegistryKey k) { foreach (var n in k.GetSubKeyNames()) { if (n == "NonPackaged") continue; using var a = k.OpenSubKey(n); if (a?.GetValue("LastUsedTimeStart") is long and > 0 && a.GetValue("LastUsedTimeStop") is 0L) list.Add(n); } }
        Scan(root); using var np = root.OpenSubKey("NonPackaged"); if (np != null) Scan(np);
        return list;
    }

    static bool Busy() { foreach (var n in Renderers) { var p = Process.GetProcessesByName(n); foreach (var x in p) x.Dispose(); if (p.Length > 0) return true; } return false; }
    static bool Downloading()
    {
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        try { return Directory.Exists(d) && Directory.EnumerateFiles(d).Any(f => Path.GetExtension(f) is ".crdownload" or ".part" or ".partial" && DateTime.Now - File.GetLastWriteTime(f) < TimeSpan.FromMinutes(2)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    string? Host(Win32Window f)
    {
        if (_host.H == f.Handle && _host.Title == f.Title) return _host.Host;
        string? host = null;
        try
        {
            var root = Uia.Auto.ElementFromHandle(f.Handle);
            var cond = Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_EditControlTypeId);
            var bar = root.FindFirst(TreeScope.TreeScope_Descendants, cond);
            if (bar?.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern v && v.CurrentValue is { Length: > 3 } url && !url.Contains(' '))
                host = Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) ? u.Host : null;
        }
        catch (COMException) { }
        _host = (f.Handle, f.Title, host); return host;
    }
}

/// <summary>Reads text from pixels, for the few places that don't describe themselves. Nothing is saved or sent.</summary>
public static class Ocr
{
    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, uint op);
    [DllImport("gdi32.dll")] static extern int GetDIBits(nint dc, nint b, uint start, uint n, byte[] bits, ref BITMAPINFOHEADER i, uint use);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint o);
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public uint Size; public int W, H; public ushort Planes, Bits; public uint Comp, Image; public int Xp, Yp; public uint Used, Important; }

    public sealed record Word(string Text, int X, int Y, int W, int H, int Line);

    static byte[] Grab(int x, int y, int w, int h)
    {
        var sc = GetDC(0); var dc = CreateCompatibleDC(sc); var bmp = CreateCompatibleBitmap(sc, w, h); var old = SelectObject(dc, bmp);
        try
        {
            BitBlt(dc, 0, 0, w, h, sc, x, y, 0x00CC0020); var i = new BITMAPINFOHEADER { Size = 40, W = w, H = -h, Planes = 1, Bits = 32 }; var px = new byte[w * h * 4];
            SelectObject(dc, old); GetDIBits(sc, bmp, 0, (uint)h, px, ref i, 0); for (int k = 3; k < px.Length; k += 4) px[k] = 255; return px;
        }
        finally { DeleteObject(bmp); DeleteDC(dc); _ = ReleaseDC(0, sc); }
    }

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    /// <summary>Saves the main screen as a picture. It never replaces a file.</summary>
    public static async Task Save(string path)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1); using var bmp = SoftwareBitmap.CreateCopyFromBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(Grab(0, 0, w, h)), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
        await using var f = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite); var e = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, f.AsRandomAccessStream()); e.SetSoftwareBitmap(bmp); await e.FlushAsync();
    }

    [DllImport("user32.dll")] static extern bool PrintWindow(nint h, nint dc, uint flags);
    /// <summary>A window's own picture, so nothing lying over it gets in the way. Null when the window won't draw itself.</summary>
    static byte[]? Own(nint h, int w, int hh)
    {
        var sc = GetDC(0); var dc = CreateCompatibleDC(sc); var bmp = CreateCompatibleBitmap(sc, w, hh); var old = SelectObject(dc, bmp);
        try { var ok = PrintWindow(h, dc, 2); var i = new BITMAPINFOHEADER { Size = 40, W = w, H = -hh, Planes = 1, Bits = 32 }; var px = new byte[w * hh * 4]; SelectObject(dc, old); GetDIBits(sc, bmp, 0, (uint)hh, px, ref i, 0); var any = false; for (int k = 0; k < px.Length; k += 4) { any |= (px[k] | px[k + 1] | px[k + 2]) != 0; px[k + 3] = 255; } return ok && any ? px : null; }
        finally { DeleteObject(bmp); DeleteDC(dc); _ = ReleaseDC(0, sc); }
    }

    public static async Task<List<Word>> Read(nint window)
    {
        if (!Win.GetWindowRect(window, out var b) || b.W < 8 || b.H < 8 || b.W > OcrEngine.MaxImageDimension || b.H > OcrEngine.MaxImageDimension) return [];
        var own = await Task.Run(() => Own(window, b.W, b.H)); var l = await Read(b, own);
        // Copied from the screen instead, the picture can hold other windows: only words that really belong to this one count.
        return own != null ? l : [.. l.Where(x => Win.GetAncestor(Win.WindowFromPoint(new Point { X = x.X + x.W / 2, Y = x.Y + x.H / 2 }), 2) == window)];
    }

    /// <summary>The words on a PDF's first page, read here on this PC. Empty when it is locked or unreadable.</summary>
    public static async Task<string> FirstPage(string path, CancellationToken c = default)
    {
        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages(); if (engine == null) return ""; var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask(c); var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file).AsTask(c); if (pdf.PageCount == 0) return "";
            using var page = pdf.GetPage(0); using var s = new Windows.Storage.Streams.InMemoryRandomAccessStream(); await page.RenderToStreamAsync(s, new() { DestinationWidth = 1300 }).AsTask(c); var d = await BitmapDecoder.CreateAsync(s).AsTask(c); if (d.PixelHeight > OcrEngine.MaxImageDimension) return "";
            using var bmp = await d.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore).AsTask(c); return (await engine.RecognizeAsync(bmp).AsTask(c)).Text;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or IOException or ArgumentException or InvalidOperationException) { return ""; }
    }

    public static async Task<List<Word>> Read(Box b, byte[]? picture = null)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? throw new InvalidOperationException("Windows has no text-recognition language installed.");
        int w = Math.Min(b.W, (int)OcrEngine.MaxImageDimension), h = Math.Min(b.H, (int)OcrEngine.MaxImageDimension); if (w < 8 || h < 8) return [];
        using var bmp = SoftwareBitmap.CreateCopyFromBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(picture ?? Grab(b.Left, b.Top, w, h)), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
        var r = await engine.RecognizeAsync(bmp);
        return [.. r.Lines.SelectMany((l, i) => l.Words.Select(x => new Word(x.Text, b.Left + (int)x.BoundingRect.X, b.Top + (int)x.BoundingRect.Y, (int)x.BoundingRect.Width, (int)x.BoundingRect.Height, i)))];
    }
}
