using System.Diagnostics;
using Jarvis.Core.Mind;
using Jarvis.Hands;

namespace Jarvis.Live;

/// <summary>Control tests on the real desktop, against the practice window only. Prints one line per check with timing.</summary>
public static class Program
{
    static int _bad; static readonly List<string> Moves = [];
    sealed class Recorder : IPointer { public int Move(int x, int y) { Moves.Add($"{x},{y}"); return 30; } public void Press() => Moves.Add("press"); public void Scroll(int x, int y, bool down) => Moves.Add(down ? "wheel down" : "wheel up"); public void Mark(string k, Target t, string? l) => Moves.Add(k); public void Clear() => Moves.Add("clear"); }

    static async Task Check(string what, Func<Task<(bool, string)>> f)
    {
        var w = Stopwatch.StartNew(); bool ok; string d;
        try { (ok, d) = await f(); } catch (Exception e) { (ok, d) = (false, e.GetType().Name + ": " + e.Message); }
        if (!ok) _bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what,-46} {w.ElapsedMilliseconds,5} ms  {d}");
    }

    /// <summary>Seeing, scrolling and pressing on a page that looks like YouTube, in a browser of its own with an empty profile. The owner's browser is never touched.</summary>
    static async Task<int> Web_(string chrome, string page, string profile)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8; HandsService.InputArmed = true; using var app = Process.Start(new ProcessStartInfo(chrome) { UseShellExecute = false, ArgumentList = { "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check", "--mute-audio", "--disable-sync", "--window-position=200,60", "--window-size=1500,900", "--new-window", new Uri(page).AbsoluteUri } })!; nint h = 0;
        for (int i = 0; i < 150 && h == 0; i++) { await Task.Delay(100); h = Desk.All().FirstOrDefault(w => w.Title.StartsWith("YouTube test page"))?.Handle ?? 0; } if (h == 0) { Console.WriteLine("the test browser didn't open"); try { app.Kill(true); } catch (InvalidOperationException) { } return 1; }
        var hands = new HandsService(new Recorder()); string Title() => Desk.Of(h).Title; Func<string, Task<(bool, string)>> opens(string expect) => async said => { var (t, o, n) = await hands.Hunt(said, h, 8); if (t == null) return (false, "not found; " + string.Join(" | ", o.Select(x => x.Kind + " " + x.Name))); var r = await hands.Press(t); for (int i = 0; i < 20 && !Title().Contains(expect); i++) await Task.Delay(50); /* the title follows the press */ return (r.Ok && r.Verified && Title().Contains(expect), $"{n} scrolls; {r.Message}; title: {Title()}"); };
        try
        {
            await Task.Delay(1200); await Desk.Focus(h);
            await Check("sees the page", async () => { var s = await hands.Look(h); var l = s.Things.Where(t => t.Kind == "link").ToList(); return (l.Count >= 8 && l[0].Name.StartsWith("OPEN Skydive"), $"{s.Things.Count} things, {l.Count} links, {s.Ms} ms; first: {l.FirstOrDefault()?.Name}"); });
            await Check("looks again", async () => { var s = await hands.Look(h); return (true, $"{s.Ms} ms"); });
            await Check("'the skydiving video'", () => opens("OPEN Skydive")("the skydiving video"));
            await Check("'स्काईडाइव वाला वीडियो'", () => opens("OPEN Skydive")("स्काईडाइव वाला वीडियो"));
            await Check("'गोवा ट्रिप'", () => opens("गोवा")("गोवा ट्रिप"));
            await Check("by number", async () => { var s = await hands.Look(h); var i = s.Things.FindIndex(t => t.Name.StartsWith("Two cats")); var r = await hands.Press(hands.Numbered(i + 1)!); return (r.Verified && Title().Contains("Two cats"), r.Message); });
            await Check("a button on the page", () => opens("Subscribe now")("subscribe now"));
            // The page tells where it really is, in screen pixels, so the measurement can be checked.
            async Task<int> At() { await Task.Delay(500); var s = await hands.Look(h); return s.Things.Select(t => t.Name).FirstOrDefault(n => n.StartsWith("Position ")) is { } p ? int.Parse(p[9..]) : -1; }
            async Task<(bool, string)> Measured(bool down, double pages) { var a = await At(); var o = await hands.Scroll(down, pages, h); var b = await At(); var e = System.Text.Json.JsonSerializer.SerializeToElement(o.Evidence); var px = e.GetProperty("pixels").GetDouble(); return (o.Ok && o.Verified && Math.Abs(Math.Abs(b - a) - px) <= 4, $"{o.Message} really {b - a}, measured {e}"); }
            await Check("measures a scroll down exactly", () => Measured(true, .6)); await Check("measures another", () => Measured(true, .6)); await Check("measures a scroll up exactly", () => Measured(false, .6));
            await Check("scrolls down", async () => { var o = await hands.Scroll(true, .75, h); return (o.Ok && o.Verified, o.Message + " " + System.Text.Json.JsonSerializer.Serialize(o.Evidence)); });
            await Check("scrolls up a little", async () => { var o = await hands.Scroll(false, .3, h); return (o.Ok && o.Verified, o.Message + " " + System.Text.Json.JsonSerializer.Serialize(o.Evidence)); });
            await Check("scrolls to the bottom", async () => { var o = await hands.ScrollEnd(true, h); return (o.Ok && o.Message.Contains("bottom"), o.Message); });
            await Check("says when it can't go further", async () => { var o = await hands.Scroll(true, .75, h); return (!o.Ok, o.Message); });
            await Check("scrolls to the top", async () => { var o = await hands.ScrollEnd(false, h); return (o.Ok && o.Message.Contains("top"), o.Message); });
            await Check("scrolls again from the top", async () => { var o = await hands.Scroll(true, .8, h); return (o.Ok && o.Verified, o.Message + " " + System.Text.Json.JsonSerializer.Serialize(o.Evidence)); });
            await Check("finds a video far down by itself", () => opens("Underwater cave")("the cave diving film"));
            await Check("back to the top after a press", async () => { var o = await hands.Scroll(false, 5, h); var e = await hands.ScrollEnd(false, h); return (e.Message.Contains("top") || o.Ok, o.Message + " " + System.Text.Json.JsonSerializer.Serialize(o.Evidence) + " / " + e.Message); });
            await Check("two equal titles are a question", async () => { var (t, o, _) = await hands.Hunt("twin title", h, 3); return (t == null && o.Count == 2, (t == null ? "" : "picked " + t.Name + " ") + string.Join(" | ", o.Select(x => x.Name))); });
            await Check("brings a minimised window up and sees it", async () => { await Desk.Minimize(h); var was = Desk.Of(h).Minimized; var s = await hands.Look(h, default, true, true); return (was && !Desk.Of(h).Minimized && s.Things.Count(t => t.Kind == "link") >= 8, $"{s.Things.Count} things, {s.Texts.Count} texts, {s.Ms} ms"); });
            await Check("something that isn't there", async () => { var (t, o, n) = await hands.Hunt("volcano documentary", h, 2); return (t == null && o.Count == 0, $"{n} scrolls"); });
        }
        finally { await Desk.Close(h); await Task.Delay(1500); try { if (!app.HasExited) app.Kill(true); } catch (InvalidOperationException) { } }
        Console.WriteLine(_bad == 0 ? "all passed" : $"{_bad} failed"); return _bad;
    }

    public static async Task<int> Main(string[] args)
    {
        if (args[0] == "see")
        {   // only looks, and prints how much was seen, never what: other people's messages may be on screen
            var w = Desk.Find(args[1]); if (w == null) { Console.WriteLine("not open"); return 1; } if (w.Minimized) { Console.WriteLine($"{Desk.Name(w)} is minimised; left alone, since looking would bring it up"); return 1; } HandsService.InputArmed = true; var s = await new HandsService(new Recorder()).Look(w.Handle, default, true);
            Console.WriteLine($"{Desk.Name(w)}: {s.Things.Count} things ({string.Join(", ", s.Things.GroupBy(t => t.Kind).Select(g => $"{g.Count()} {g.Key}"))}), {s.Texts.Count} texts, {s.Side} of {s.All.Count} in the side column, {s.Ms} ms; working window: {(Desk.Working() is { } f ? Desk.Name(f) : "none")}"); return 0;
        }
        if (args[0] == "web") return await Web_(args[1], args[2], args[3]);
        var exe = args[0]; using var app = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!; nint h = 0;
        for (int i = 0; i < 80 && h == 0; i++) { await Task.Delay(100); h = Desk.All().FirstOrDefault(w => w.Pid == app.Id)?.Handle ?? 0; }
        HandsService.InputArmed = true; var hands = new HandsService(new Recorder());
        try
        {
            await Check("finds and focuses the practice window", async () => { var w = Desk.Find("JARVIS practice window"); return (w != null && await Desk.Focus(h), w?.Title ?? "not found"); });
            await Check("presses a button and verifies", async () => { var o = await hands.Press("export settings", h); var l = HandsService.Labels(h); return (o.Ok && o.Verified, o.Message); });
            await Check("pointer arrives before the press", () => Task.FromResult((Moves.IndexOf("press") > 0 && Moves[0] == "box", string.Join(" ", Moves))));
            await Check("partial name finds the right control", async () => { var o = await hands.Press("render", h); return (o.Ok && o.Verified, o.Message); });
            await Check("ambiguous name asks instead of guessing", async () => { var o = await hands.Press("duplicate", h); return (!o.Ok && o.Message.Contains("Which one"), o.Message); });
            await Check("no effect is reported honestly", async () => { var o = await hands.Press("does nothing", h); return (o.Ok && !o.Verified, o.Message); });
            await Check("disabled control is not pressed", async () => { try { var o = await hands.Press("disabled action", h); return (!o.Ok, o.Message); } catch (InvalidOperationException e) { return (true, e.Message); } });
            await Check("toggles a checkbox", async () => { var o = await hands.Press("hardware encoding", h); return (o.Ok && o.Verified, o.Message); });
            await Check("types Unicode into a named field", async () => { var o = await hands.Type("RTX 5060 Ti: क्या यह सही है?", "video title", h); return (o.Ok && o.Verified, o.Message); });
            await Check("refuses a password field", async () => { try { var o = await hands.Type("secret", "account password", h); return (!o.Ok && o.Message.Contains("password field"), o.Message); } catch (InvalidOperationException e) { return (e.Message.Contains("password field"), e.Message); } });
            await Check("text recognition finds painted text", async () => { await Desk.Focus(h); var (t, _) = await hands.Find("upload footage", h); return (t?.Method == "ocr", t == null ? "not found" : $"{t.Name} at {t.X},{t.Y} by {t.Method}"); });
            await Check("real click on painted text, cursor returned", async () => { var o = await hands.Press("upload footage", h); return (o.Ok && o.Verified, o.Message); });
            await Check("sees everything in the window, numbered", async () => { var s = await hands.Look(h); return (s.Things.Any(t => t.Name == "Render queue") && s.Things.All(t => !t.Name.Contains("password", StringComparison.OrdinalIgnoreCase)) && s.Things.All(t => t.Name != "Disabled action"), $"{s.Things.Count} things in {s.Ms} ms"); });
            await Check("presses by number", async () => { var s = await hands.Look(h); var n = s.Things.FindIndex(t => t.Name == "Render queue") + 1; var t = hands.Numbered(n); var o = await hands.Press(t!); return (o.Ok && o.Message.Contains("Render queue"), o.Message); });
            await Check("missing control says so", async () => { var o = await hands.Press("teleport", h); return (!o.Ok, o.Message); });
            await Check("refuses approval shortcuts", async () => { var o = await hands.Keys("ctrl+alt+y", h); return (!o.Ok, o.Message); });
            await Check("refuses its own windows", async () => { Desk.Own.Add((uint)app.Id); try { var o = await hands.Press("export settings", h); return (false, o.Message); } catch (InvalidOperationException e) { return (true, e.Message); } finally { Desk.Own.Remove((uint)app.Id); } });
            await Check("cancel stops before pressing", async () => { using var c = new CancellationTokenSource(); c.Cancel(); try { await hands.Press("export settings", h, c.Token); return (false, "pressed"); } catch (OperationCanceledException) { return (true, "cancelled"); } });
            await Check("minimize and restore", async () => (await Desk.Minimize(h) && await Desk.Restore(h), ""));
            await Check("lists installed apps", () => { var a = HandsService.Apps(); return Task.FromResult((a.Count > 20, $"{a.Count} apps")); });
            await Check("reads what the PC is doing", () => { var p = new Eyes().Look(["benchmark"], DateTimeOffset.Now); return Task.FromResult((true, $"{p.Activity.Kind} ({p.Activity.Why}), recording {p.RecordingNow}, rendering {p.RenderingNow}, mic {p.MicInUse}, idle {p.IdleSeconds:0}s")); });
            await Check("closes politely", async () => (await Desk.Close(h), ""));
        }
        finally { if (!app.HasExited) app.Kill(); }
        Console.WriteLine(_bad == 0 ? "all passed" : $"{_bad} failed"); return _bad;
    }
}
