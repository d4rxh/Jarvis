using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Jarvis.Hands;

[StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
[StructLayout(LayoutKind.Sequential)]
public struct Box
{
    public int Left, Top, Right, Bottom;
    public readonly int W => Right - Left;
    public readonly int H => Bottom - Top;
}

static class Win
{
    public delegate bool EnumProc(nint h, nint l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, nint l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint h, int c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out Box r);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint h, uint f);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint h, uint f);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint h, int i);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] public static extern bool PostMessage(nint h, uint m, nint w, nint l);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint h, int a, out int v, int s);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(nint c);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int s);

    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint Size, Time; }
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    public static uint LastInput() { var i = new LASTINPUTINFO { Size = 8 }; GetLastInputInfo(ref i); return i.Time; }

    [StructLayout(LayoutKind.Explicit)] public struct INPUT { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public MOUSEINPUT M; [FieldOffset(8)] public KEYBDINPUT K; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int X, Y; public uint Data, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }

    public static string Title(nint h) { var s = new StringBuilder(512); GetWindowTextW(h, s, 512); return s.ToString(); }
    public static string Class(nint h) { var s = new StringBuilder(128); GetClassNameW(h, s, 128); return s.ToString(); }
    public static uint Pid(nint h) { GetWindowThreadProcessId(h, out var p); return p; }

    [DllImport("kernel32.dll", SetLastError = true)] static extern nint OpenProcess(uint a, bool i, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint h, int f, StringBuilder s, ref int n);
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(nint hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] static extern nint SetClipboardData(uint uFormat, nint hMem);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint GlobalLock(nint hMem);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalUnlock(nint hMem);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint GlobalFree(nint hMem);

    public static bool SetClipboardText(string text)
    {
        var done = false;
        var t = new Thread(() =>
        {
            for (int attempt = 0; attempt < 5 && !done; attempt++)
            {
                if (!OpenClipboard(0)) { Thread.Sleep(20); continue; }
                nint hMem = 0;
                try
                {
                    EmptyClipboard();
                    var bytes = Encoding.Unicode.GetBytes(text + "\0");
                    hMem = GlobalAlloc(0x0002, (nuint)bytes.Length);
                    if (hMem == 0) break;
                    var ptr = GlobalLock(hMem);
                    if (ptr == 0) break;
                    try { Marshal.Copy(bytes, 0, ptr, bytes.Length); } finally { GlobalUnlock(hMem); }
                    if (SetClipboardData(13 /* CF_UNICODETEXT */, hMem) != 0) { hMem = 0; done = true; }
                }
                finally { if (hMem != 0) GlobalFree(hMem); CloseClipboard(); }
            }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(1500);
        return done;
    }
    /// <summary>Works for elevated processes too, where Process.MainModule throws.</summary>
    public static string? PathOf(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid); if (h == 0) return null;
        try { var s = new StringBuilder(1024); var n = 1024; return QueryFullProcessImageNameW(h, 0, s, ref n) ? s.ToString() : null; } finally { CloseHandle(h); }
    }
}

public sealed record Win32Window(nint Handle, string Title, string App, string? Path, uint Pid, bool Minimized);

/// <summary>Finds, focuses and arranges top-level windows.</summary>
public static class Desk
{
    /// <summary>Windows that belong to JARVIS itself. Nothing in this library will press, type into or close them.</summary>
    public static HashSet<uint> Own { get; } = [(uint)Environment.ProcessId];
    static readonly Dictionary<string, string> Described = [];

    public static List<Win32Window> All()
    {
        var list = new List<Win32Window>();
        Win.EnumWindows((h, _) =>
        {
            if (!Win.IsWindowVisible(h) || Win.GetWindow(h, 4) != 0) return true;
            if ((Win.GetWindowLongPtr(h, -20) & 0x80) != 0) return true;                       // tool windows
            if (Win.DwmGetWindowAttribute(h, 14, out var cloaked, 4) == 0 && cloaked != 0) return true; // on another desktop, or suspended
            var t = Win.Title(h); if (t.Length == 0 || Win.Class(h) is "Progman" or "WorkerW") return true;
            list.Add(Of(h)); return true;
        }, 0);
        return list;
    }

    public static Win32Window Of(nint h) { var pid = Win.Pid(h); var p = Win.PathOf(pid); return new(h, Win.Title(h), p == null ? "" : System.IO.Path.GetFileNameWithoutExtension(p), p, pid, Win.IsIconic(h)); }
    public static Win32Window? Front() { var h = Win.GetForegroundWindow(); return h == 0 ? null : Of(h); }

    /// <summary>The window the owner is working in: the one in front, or the one right behind when JARVIS's own typing bar or cockpit is in front.</summary>
    public static Win32Window? Working()
    {
        var f = Front() is { } x && !Own.Contains(x.Pid) && x.Title.Length > 0 ? x : null; if (f != null && Solid(f.Handle)) return f;
        var l = All().Where(w => !w.Minimized && !Own.Contains(w.Pid)).ToList(); return l.FirstOrDefault(w => Solid(w.Handle)) ?? f ?? l.FirstOrDefault();
    }

    /// <summary>
    /// Whether a click somewhere on this window would reach it. Some programs keep a see-through window over the whole
    /// screen; it can count as the one in front while the owner is looking at, and talking about, the window under it.
    /// </summary>
    static bool Solid(nint h)
    {
        if (!Win.GetWindowRect(h, out var r)) return false;
        foreach (var fy in new[] { .5, .2, .8, .03, .96 }) foreach (var fx in new[] { .5, .25, .75, .08, .92 }) if (Win.GetAncestor(Win.WindowFromPoint(new Point { X = r.Left + (int)(r.W * fx), Y = r.Top + (int)(r.H * fy) }), 2) == h) return true;
        return false;
    }

    /// <summary>The name a person would use: "Google Chrome", not "chrome".</summary>
    public static string Name(Win32Window w)
    {
        if (w.Path == null) return w.App;
        lock (Described) { if (!Described.TryGetValue(w.Path, out var d)) { try { d = FileVersionInfo.GetVersionInfo(w.Path).FileDescription; } catch (FileNotFoundException) { } Described[w.Path] = d = (string.IsNullOrWhiteSpace(d) ? w.App : d).Replace(".Root", ""); } return d; }
    }

    public static Win32Window? Find(string app)
    {
        var q = Match.Norm(app);
        return All().Where(w => !Own.Contains(w.Pid)).Select(w => (w, s: Math.Max(Match.Score(q, Name(w)), Math.Max(Match.Score(q, w.App), Match.Score(q, w.Title) * .8)))).Where(x => x.s >= .72).OrderByDescending(x => x.s).Select(x => x.w).FirstOrDefault();
    }

    /// <returns>True only when the window is really in front afterwards.</returns>
    public static async Task<bool> Focus(nint h, CancellationToken c = default)
    {
        if (Win.IsIconic(h)) Win.ShowWindow(h, 9);
        for (int i = 0; i < 6; i++)
        {
            if (Win.GetForegroundWindow() == h) return true;
            if (!Win.SetForegroundWindow(h))
            {
                var mine = Win.GetCurrentThreadId(); var theirs = Win.GetWindowThreadProcessId(Win.GetForegroundWindow(), out _);
                Win.AttachThreadInput(mine, theirs, true); Win.SetForegroundWindow(h); Win.AttachThreadInput(mine, theirs, false);
            }
            await Task.Delay(60, c);
        }
        return Win.GetForegroundWindow() == h;
    }

    public static async Task<bool> Minimize(nint h, CancellationToken c = default) { Win.ShowWindow(h, 6); await Task.Delay(120, c); return Win.IsIconic(h); }
    public static async Task<bool> Restore(nint h, CancellationToken c = default) { Win.ShowWindow(h, 9); await Task.Delay(120, c); return !Win.IsIconic(h); }
    /// <summary>Asks politely, exactly like pressing the close button, so an unsaved document still gets to object.</summary>
    public static async Task<bool> Close(nint h, CancellationToken c = default) { Win.PostMessage(h, 0x10, 0, 0); for (int i = 0; i < 15 && Win.IsWindow(h); i++) await Task.Delay(100, c); return !Win.IsWindow(h); }
}

/// <summary>Compares what was said with what something is called.</summary>
public static class Match
{
    public static string Norm(string s) { var b = new StringBuilder(); foreach (var ch in s.ToLowerInvariant()) b.Append(char.IsLetterOrDigit(ch) || ch is '+' or '#' || char.GetUnicodeCategory(ch) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark ? ch : ' '); return string.Join(' ', b.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)); }

    public static double Score(string said, string name)
    {
        var a = Norm(said); var b = Norm(name); if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        var x = a.Split(' '); var y = b.Split(' ');
        if (b.StartsWith(a + " ")) return .93;
        if (x.All(y.Contains)) return .80 + .12 * x.Length / y.Length;
        if (a.Replace(" ", "") == b.Replace(" ", "")) return .97;
        if (y.Length <= x.Length && y.All(x.Contains) && b.Length > 3) return .76;
        if (a.Length >= 4 && x.All(w => y.Any(v => v.StartsWith(w)))) return .74;
        // Speech recognition mishears names by a letter or two.
        if (a.Length >= 5 && Distance(a, b) is var d && d <= Math.Max(1, a.Length / 6)) return .78;
        return x.Count(y.Contains) / (double)Math.Max(x.Length, y.Length) * .7;
    }

    static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 3) return 99;
        var p = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++) { var prev = p[0]; p[0] = i; for (int j = 1; j <= b.Length; j++) { var t = p[j]; p[j] = Math.Min(Math.Min(p[j] + 1, p[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1)); prev = t; } }
        return p[b.Length];
    }
}
