using Jarvis.Core;
using Jarvis.Core.Mind;
using Jarvis.Shell.Interop;
using Jarvis.Shell.Render;

namespace Jarvis.Shell;

/// <summary>Design harness: draws one scene from a file over the real desktop, for judging and screenshots. No core, no data.</summary>
public static class Preview
{
    public static int Run(string[] args)
    {
        string? Arg(string n) { var i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--core") is { } kind) return Core(kind, double.Parse(Arg("--ms") ?? "4000"), Arg("--stats"), args.Contains("--mute"), args.Contains("--reduced"));
        var scene = Json.Read<Scene>(File.ReadAllText(Arg("--preview")!)).Checked(Arg("--media") ?? Path.GetTempPath());
        using var gpu = new Gpu(); using var type = new Typeset(gpu.DWrite, Assets.Font);
        var d = Screen.Primary; var win = new OverlayWindow(gpu, "JARVIS", d.X, d.Y, d.W, d.H, true);
        _ = new SceneView(gpu, type, win.Root, d.Scale, d.W / d.Scale, d.H / d.Scale, scene, false);
        win.Show();
        Native.SetTimer(win.Handle, 1, uint.Parse(Arg("--ms") ?? "4000"), 0);
        win.OnMessage = (m, _, _) => { if (m == Native.WM_TIMER) Native.PostQuitMessage(0); return null; };
        while (Native.GetMessage(out var msg, 0, 0, 0) > 0) { Native.TranslateMessage(ref msg); Native.DispatchMessage(ref msg); }
        return 0;
    }

    /// <summary>Runs the optical core by itself and writes measured frame times.</summary>
    static int Core(string kind, double ms, string? stats, bool mute, bool reduced)
    {
        using var gpu = new Gpu(); using var sounds = new Sounds { Muted = mute }; if (!mute) sounds.Prepare();
        var d = Screen.Primary; using var win = new OverlayWindow(gpu, "JARVIS", d.X, d.Y, d.W, d.H, true); win.Show();
        using var a = new Aperture(gpu, sounds, win.Root, d.Scale, reduced); var c = new System.Numerics.Vector2(d.W / d.Scale / 2, d.H / d.Scale / 2);
        var w = System.Diagnostics.Stopwatch.StartNew(); var log = new List<string>(); a.Reached += n => log.Add($"{n}@{w.ElapsedMilliseconds}"); var deepened = false;
        if (kind == "wake") a.Wake(c, 460, new(c.X, 15)); else if (kind == "deep") a.Deepen(c, 460); else a.Open(c, 460);
        while (w.ElapsedMilliseconds < ms)
        {
            while (Native.PeekMessage(out var m, 0, 0, 0, 1)) { Native.TranslateMessage(ref m); Native.DispatchMessage(ref m); }
            if (kind == "both" && !deepened && w.ElapsedMilliseconds > 1500) { deepened = true; a.Deepen(c, 460); }
            if (w.ElapsedMilliseconds > ms - 900 && kind != "wake") a.Close();
            if (a.State == Optic.Gone) Thread.Sleep(5); else a.Frame();
        }
        if (stats == null) return 0;
        var f = a.Frames.Skip(5).OrderBy(x => x).ToArray();
        File.WriteAllText(stats, f.Length == 0 ? "no frames" : $"{kind}: frames {f.Length}, median {f[f.Length / 2]:0.00} ms, p95 {f[(int)(f.Length * .95)]:0.00} ms, p99 {f[(int)(f.Length * .99)]:0.00} ms, max {f[^1]:0.00} ms, working set {Environment.WorkingSet / 1048576} MB; cues {string.Join(' ', log)}");
        return 0;
    }
}

public static class Assets
{
    public static string Root { get; } = Find();
    public static string Font => Path.Combine(Root, "fonts", "Anek.ttf");
    static string Find()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) { var p = Path.Combine(d.FullName, "assets"); if (File.Exists(Path.Combine(p, "fonts", "Anek.ttf"))) return p; }
        throw new FileNotFoundException("The assets folder is missing next to JARVIS.");
    }
}

/// <summary>A monitor's working geometry in physical pixels, with its own scaling.</summary>
public sealed record Screen(int X, int Y, int W, int H, float Scale)
{
    static Screen From(nint m)
    {
        var i = new Native.MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() }; Native.GetMonitorInfo(m, ref i); Native.GetDpiForMonitor(m, 0, out var dpi, out _);
        // Design units assume a 1080-line screen, so a 1440p or 4K display keeps the same composition.
        var scale = Math.Max(dpi / 96f, i.Monitor.Height / 1080f);
        return new(i.Monitor.Left, i.Monitor.Top, i.Monitor.Width, i.Monitor.Height, scale);
    }
    public static Screen Primary => From(Native.MonitorFromPoint(default, 1));
    /// <summary>Where the owner is working: the monitor holding the foreground window.</summary>
    public static Screen Active => From(Native.MonitorFromWindow(Native.GetForegroundWindow(), 1));
}
