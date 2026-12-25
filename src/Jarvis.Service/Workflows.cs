using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Mind;

namespace Jarvis.Service;

public sealed record Workflow(string Name, string[] Steps, int Runs, int Failures);

/// <summary>
/// The owner's own phrases for several commands in a row. Each step is a sentence JARVIS already understands, checked when
/// it is saved, and each goes through the guardian by itself when it runs; a workflow can't do anything its steps couldn't.
/// </summary>
public sealed partial class Workflows(Kernel k)
{
    /// <summary>Steps that make sense unattended. Blind typing and clicking, approvals, and anything that changes settings are left out on purpose.</summary>
    static readonly HashSet<string> Usable = ["app.open", "url.open", "workspace", "media.pause", "quiet.on", "quiet.off", "agenda", "next.video", "blocking", "issues", "replies", "deals", "payments", "remaining", "search", "find.recording", "silence", "subtitles", "sync", "task.add", "task.start", "task.done", "break", "status", "profile", "volume", "media.skip", "youtube", "file.open", "window", "remind", "weather", "screenshot", "scroll"];

    [GeneratedRegex(@"^(?:when(?:ever)? i say|jab (?:main |mai )?(?:bolu|bolun|kahu|kahun)|जब मैं (?:बोलूँ|बोलूं|कहूँ|कहूं))\s+[""“']?(?<n>[^,:""”]{3,40}?)[""”']?\s*(?:[,:]|\s(?:to|toh|then|do|तो)\s)\s*(?:(?:then|do|to|toh|तो)\s+)?(?<s>.+)$", RegexOptions.IgnoreCase)] private static partial Regex Teach();
    [GeneratedRegex(@"^(?:forget|delete|remove) (?:the |my )?[""“']?(?<n>.+?)[""”']? (?:workflow|routine)[.!]*$", RegexOptions.IgnoreCase)] private static partial Regex Drop();
    [GeneratedRegex(@"^(?:run|start|do) (?:the |my )?[""“']?(?<n>.+?)[""”']? (?:workflow|routine)[.!]*$", RegexOptions.IgnoreCase)] private static partial Regex Run();
    [GeneratedRegex(@"^(?:show |list |what are )?(?:my |the )?(?:saved )?(?:workflows|routines)[?.!]*$", RegexOptions.IgnoreCase)] private static partial Regex Show();
    [GeneratedRegex(@"\s*[,;،]\s*(?:and then |then |and |phir |aur |फिर |और )?|\s+(?:and then|then|phir|uske baad|और फिर|फिर|उसके बाद)\s+", RegexOptions.IgnoreCase)] private static partial Regex Split();

    static string Norm(string s) => Regex.Replace(s.Trim().TrimEnd('.', '!', '?', '।').ToLowerInvariant(), @"\s+", " ");

    /// <summary>Recognises teaching, running, listing and forgetting. Anything else stays with the ordinary commands.</summary>
    public Intent? Read(string text)
    {
        var t = Router.Strip(text); var lang = Router.Language(text); Intent I(string n, params (string, string)[] s) => new(n, lang, s.ToDictionary(x => x.Item1, x => x.Item2));
        if (Teach().Match(t) is { Success: true } a) return I("workflow.save", ("name", Norm(a.Groups["n"].Value)), ("steps", a.Groups["s"].Value.TrimEnd('.', '!')));
        if (Drop().Match(t) is { Success: true } d) return I("workflow.forget", ("name", Norm(d.Groups["n"].Value))); if (Show().IsMatch(t)) return I("workflow.list");
        var n = Run().Match(t) is { Success: true } r ? Norm(r.Groups["n"].Value) : Norm(t); return n.Length <= 40 && Find(n) != null ? I("workflow.run", ("name", n)) : null;
    }

    Workflow Map(Core.Store.Row r) => new(r.Str("name"), Json.Read<string[]>(r.Str("body")), (int)r.Int("runs"), (int)r.Int("failures"));
    public List<Workflow> All() => k.Db.Query("SELECT * FROM workflows ORDER BY name", null, Map);
    public Workflow? Find(string name) => k.Db.Query("SELECT * FROM workflows WHERE name=$n", new { n = Norm(name) }, Map).FirstOrDefault();

    /// <summary>Returns the steps, or explains which part can't be used. Nothing is guessed.</summary>
    public (string[] Steps, string? Problem) Check(string name, string steps)
    {
        var s = Split().Split(steps).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
        if (Router.Read(name) is { Name: not "knowledge" } || Norm(name) is "yes" or "no") return (s, $"“{name}” already means something to me. Pick another phrase."); if (s.Length is 0 or > 10) return (s, "Give me between one and ten steps.");
        foreach (var x in s) { var i = Router.Read(x); if (i == null) return (s, $"I don't understand the step “{x}”. Word it the way you'd normally ask me."); if (!Usable.Contains(i.Name)) return (s, $"“{x}” isn't something I'll do unattended, so it can't be a step."); }
        return (s, null);
    }
    public void Save(string name, string[] steps) => k.Db.Exec("INSERT INTO workflows(id,name,body,updated) VALUES($id,$n,$b,$now) ON CONFLICT(name) DO UPDATE SET body=$b, updated=$now", new { id = Ids.New("wf"), n = Norm(name), b = Json.Write(steps), now = k.Clock.Now });
    public bool Forget(string name) => k.Db.Exec("DELETE FROM workflows WHERE name=$n", new { n = Norm(name) }) > 0;
    public void Ran(string name, bool ok) => k.Db.Exec("UPDATE workflows SET runs=runs+1, failures=failures+$f WHERE name=$n", new { n = Norm(name), f = ok ? 0 : 1 });

    /// <summary>
    /// Two or more openings the owner asked for in the same order, close together, on at least three different days.
    /// Only commands given to JARVIS are looked at; what happens inside other apps is never recorded.
    /// </summary>
    public string[]? Habit()
    {
        var from = k.Clock.Now.AddDays(-30); var asked = k.Db.Query("SELECT at,text FROM turns WHERE who='owner' AND at>$from ORDER BY at,id", new { from }, r => (At: r.Time("at"), Text: r.Str("text"))).Select(x => (x.At, I: Router.Read(x.Text))).Where(x => x.I?.Name is "app.open" or "url.open").Select(x => (x.At, Step: "open " + Norm(x.I!["app"] ?? x.I["site"]!))).ToList();
        var seen = new Dictionary<string, HashSet<DateTime>>();
        for (var i = 0; i < asked.Count; i++) for (var n = 2; n <= 4 && i + n <= asked.Count; n++)
        {
            var run = asked.GetRange(i, n); if (run[^1].At - run[0].At > TimeSpan.FromMinutes(10) || run.Select(x => x.Step).Distinct().Count() != n) break; var key = string.Join("|", run.Select(x => x.Step)); if (!seen.TryGetValue(key, out var days)) seen[key] = days = []; days.Add(run[0].At.LocalDateTime.Date);
        }
        var known = All().Select(w => string.Join("|", w.Steps.Select(Norm))).ToHashSet(); return seen.Where(x => x.Value.Count >= 3 && !known.Contains(x.Key)).OrderByDescending(x => x.Key.Count(c => c == '|')).ThenByDescending(x => x.Value.Count).Select(x => x.Key.Split('|')).FirstOrDefault();
    }
}

/// <summary>How much of the PC JARVIS may use. A value the owner set by hand always wins over the profile.</summary>
public static class Profile
{
    public static readonly string[] Names = ["eco", "balanced", "performance"];
    static string Of(Core.Store.Settings s) => s.Get("profile", "balanced") is { } p && Names.Contains(p) ? p : "balanced";
    /// <summary>Minutes before an unused model gives the graphics card back.</summary>
    public static double Release(Core.Store.Settings s) => s.Get("mind.release") is { } own && double.TryParse(own, out var n) ? n : Of(s) switch { "eco" => 3, "performance" => 180, _ => 20 };
    /// <summary>Seconds before a loaded model lets go of its memory but stays ready.</summary>
    public static double Sleep(Core.Store.Settings s) => s.Get("mind.idle") is { } own && double.TryParse(own, out var n) ? n : Of(s) switch { "eco" => 45, "performance" => 7200, _ => 240 };
}
