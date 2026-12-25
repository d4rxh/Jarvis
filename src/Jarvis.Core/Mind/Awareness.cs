using System.Text.RegularExpressions;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;

namespace Jarvis.Core.Mind;

public enum Doing { Unknown, Work, Research, Entertainment, Communication, Game, Recording, Rendering, Away }
public sealed record Window(string App, string Title, string? Path = null, string? Host = null, bool Fullscreen = false);
public sealed record Activity(Doing Kind, double Confidence, string Why, Window Window);

/// <summary>
/// Decides what the owner is doing from the app, window title and site. It is deliberately hard to convince that
/// something is entertainment: a wrong "procrastinating" costs trust, a wrong "unknown" costs nothing.
/// </summary>
public static partial class ActivityReader
{
    static readonly HashSet<string> Browsers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen"];
    static readonly HashSet<string> WorkApps = ["code", "devenv", "cursor", "windsurf", "rider64", "pycharm64", "blender", "afterfx", "adobe premiere pro", "premiere", "resolve", "photoshop", "illustrator", "figma", "filmora", "wondershare filmora", "capcut", "audacity", "notepad", "notepad++", "winword", "excel", "powerpnt", "windowsterminal", "pwsh", "obsidian", "notion", "claude", "codex", "antigravity"];
    static readonly HashSet<string> Recorders = ["obs64", "obs32", "recordly", "camtasia", "camrecorder", "bandicam", "sharex", "screenrec", "loom"];
    static readonly HashSet<string> Renderers = ["ffmpeg", "aerender", "adobe media encoder", "handbrakecli", "handbrake"];
    static readonly HashSet<string> Talk = ["discord", "slack", "teams", "ms-teams", "zoom", "whatsapp", "whatsapp.root", "telegram", "skype", "webex"];
    static readonly HashSet<string> Players = ["vlc", "mpc-hc64", "mpc-be64", "potplayermini64", "netflix", "spotify", "primevideo", "crunchyroll"];
    static readonly string[] FunHosts = ["netflix.com", "crunchyroll.com", "primevideo.com", "hotstar.com", "jiocinema.com", "twitch.tv", "hianime", "aniwatch", "9anime", "gogoanime", "instagram.com", "tiktok.com", "facebook.com", "9gag.com", "zee5.com", "sonyliv.com"];
    static readonly string[] WorkHosts = ["studio.youtube.com", "github.com", "docs.google.com", "drive.google.com", "mail.google.com", "calendar.google.com", "claude.ai", "chatgpt.com", "aistudio.google.com", "gemini.google.com", "vidiq.com", "huggingface.co", "stackoverflow.com", "arxiv.org", "localhost", "canva.com", "figma.com", "learn.microsoft.com"];

    [GeneratedRegex(@"\b(anime|episode|ep\.? ?\d+|amv|season \d|full movie|movie clip|trailer|official (music )?video|lyrics?|song|songs|lofi|funny|comedy|stand ?up|vlog|prank|memes?|highlights|reaction|reacts|gameplay|let'?s play|walkthrough|playthrough|roast|web series|drama|cricket|ipl|wwe|shorts|one piece|naruto|jujutsu|demon slayer|attack on titan|dragon ball|bleach|solo leveling)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Fun();
    [GeneratedRegex(@"\b(tutorials?|how to|guide|course|lecture|explained|documentation|docs|api|review|benchmark|comparison|vs\.?|ai|llms?|gpt|claude|gemini|openai|anthropic|agents?|python|javascript|typescript|rust|c\+\+|c#|code|coding|programming|developer|github|build|building|built|setup|install|workflow|automation|gpu|rtx|nvidia|cpu|pc build|editing|premiere|after effects|davinci|blender|thumbnail|seo|youtube (growth|algorithm|studio)|monetization|sponsorship|tech|technology|robot|robotics|raspberry|arduino|linux|windows 11|software|app|startup|research|science|physics|math|class \d+|cbse|jee|ncert|maths?|chemistry|biology)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Learn();

    public static Activity Read(Window w, IReadOnlyCollection<string> projectWords, double idleSeconds = 0)
    {
        var app = w.App.ToLowerInvariant().Replace(".exe", ""); var title = w.Title; var host = w.Host?.ToLowerInvariant() ?? "";
        Activity A(Doing d, double c, string why) => new(d, c, why, w);
        if (Recorders.Contains(app)) return A(Doing.Recording, .9, "a recorder is in front");
        if (Renderers.Contains(app)) return A(Doing.Rendering, .9, "a render is running");
        if (idleSeconds > 300 && !w.Fullscreen && !Players.Contains(app) && !title.Contains("YouTube")) return A(Doing.Away, .8, "no input for a while");
        if (w.Path?.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) == true || w.Path?.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase) == true || w.Path?.Contains(@"\Riot Games\", StringComparison.OrdinalIgnoreCase) == true) return A(Doing.Game, .95, "a game is in front");
        if (Talk.Contains(app)) return A(Doing.Communication, .9, "a conversation app");
        if (WorkApps.Any(a => app == a || app.StartsWith(a + " "))) return A(Doing.Work, .85, "a work app");
        if (Players.Contains(app)) return Judge(w, projectWords, .7, "a media player");
        if (!Browsers.Contains(app)) return A(Doing.Unknown, .3, "an app I don't recognise");

        if (WorkHosts.Any(host.Contains) || title.Contains("YouTube Studio") || title.Contains("Gmail") || title.Contains("GitHub") || title.Contains("Google Docs") || title.Contains("Google Sheets")) return A(Doing.Work, .85, "a work site");
        if (host.Contains("meet.google.com") || title.StartsWith("Meet - ") || title.Contains("Google Meet")) return A(Doing.Communication, .95, "a call");
        if (FunHosts.Any(host.Contains) || Regex.IsMatch(title, @"\b(Netflix|Crunchyroll|Prime Video|Hotstar|Twitch|HiAnime|Instagram)\b", RegexOptions.IgnoreCase)) return Judge(w, projectWords, .85, "a streaming or social site");
        if (host.Contains("youtube.com") || title.Contains("YouTube")) return Judge(w, projectWords, 0, "YouTube");
        return Learn().IsMatch(title) || Overlap(title, projectWords) > 0 ? A(Doing.Research, .7, "reading about your topics") : A(Doing.Unknown, .35, "browsing");
    }

    static Activity Judge(Window w, IReadOnlyCollection<string> projects, double prior, string place)
    {
        var t = Regex.Replace(w.Title, @"(^\(\d+\)\s*)|(\s*-\s*YouTube.*$)", "", RegexOptions.IgnoreCase);
        if (Overlap(t, projects) is var n and > 0) return new(Doing.Research, Math.Min(.95, .75 + n * .1), $"{place}, and it matches a current project", w);
        var learn = Learn().Count(t); var fun = Fun().Count(t);
        // Mixed signals stay unknown: "AI anime generator tutorial" is work for this owner.
        if (learn > 0) return new(fun > learn ? Doing.Unknown : Doing.Research, fun > 0 ? .5 : .75, $"{place}, and the title looks like learning", w);
        if (fun > 0) return new(Doing.Entertainment, Math.Min(.95, Math.Max(prior, .8) + .05 * (fun - 1)), $"{place}, and the title looks like entertainment", w);
        return prior >= .85 ? new(Doing.Entertainment, prior, place, w) : new(Doing.Unknown, .4, $"{place}, but I can't tell what it is", w);
    }

    static int Overlap(string title, IReadOnlyCollection<string> words) { var t = Memory.Norm(title).Split(' ').ToHashSet(); return words.Count(t.Contains); }
    static readonly HashSet<string> Common = ["video", "with", "that", "this", "from", "your", "what", "best", "make", "made", "using", "about", "into", "real", "full", "first", "episode", "every", "build", "only"];
    public static string[] Keywords(IEnumerable<string> names) => [.. names.SelectMany(n => Memory.Norm(n).Split(' ')).Where(w => w.Length > 3 && !Common.Contains(w)).Distinct()];
}

public enum Quiet { None, Quiet, DoNotDisturb, Recording, Meeting, Gaming, Privacy, Break }

/// <param name="RecordingNow">A recorder is capturing, anywhere on the PC, not only in front.</param>
public sealed record Presence(DateTimeOffset Now, Activity Activity, TimeSpan Lasted, bool RecordingNow = false, bool RenderingNow = false, bool DownloadingNow = false, bool MicInUse = false, double IdleSeconds = 0);

/// <summary>One gate for every unprompted word. Nothing in JARVIS may speak without passing through here.</summary>
public sealed class Attention(Db db, Settings settings, IClock clock)
{
    public (Quiet Mode, string? Why) Mode(Presence? p)
    {
        if (Enum.TryParse<Quiet>(settings.Get("quiet.mode"), true, out var m) && m != Quiet.None && (settings.Get("quiet.until") is not { } u || DateTimeOffset.Parse(u, System.Globalization.CultureInfo.InvariantCulture) > clock.Now)) return (m, "you asked for it");
        if (p == null) return (Quiet.None, null);
        if (p.RecordingNow || p.Activity.Kind == Doing.Recording) return (Quiet.Recording, "a recording is running");
        if (p.Activity.Kind == Doing.Communication && p.MicInUse) return (Quiet.Meeting, "you're on a call");
        if (p.Activity.Kind == Doing.Game) return (Quiet.Gaming, "you're in a game");
        return (Quiet.None, null);
    }

    public (bool Speak, bool Show, string Why) Allow(string key, Severity severity, Presence? p, TimeSpan? repeatAfter = null, bool routine = false)
    {
        var (mode, why) = Mode(p);
        if (mode is Quiet.Recording) return (false, false, why!);              // on-screen text would be captured too
        if (mode is Quiet.DoNotDisturb or Quiet.Privacy) return (false, false, why!);
        if (mode is Quiet.Meeting or Quiet.Gaming or Quiet.Break) return (false, severity == Severity.Urgent, why!);
        var last = db.Scalar("SELECT at FROM spoken WHERE key=$key", new { key }) as long?;
        if (last is { } l && clock.Now - DateTimeOffset.FromUnixTimeMilliseconds(l) < (repeatAfter ?? (severity == Severity.Urgent ? TimeSpan.FromHours(3) : TimeSpan.FromHours(20)))) return (false, false, "already said");
        var r = Routine.From(settings);
        if (!routine && r.Personal(clock.Now) && severity != Severity.Urgent) return (false, false, "personal time");
        if (!routine && severity == Severity.Info) return (false, true, "not worth interrupting for");
        var recent = Convert.ToInt32(db.Scalar("SELECT COUNT(*) FROM spoken WHERE at>$t", new { t = clock.Now.AddHours(-1) }));
        if (!routine && severity != Severity.Urgent && recent >= 3) return (false, true, "enough interruptions this hour");
        return (mode != Quiet.Quiet, true, mode == Quiet.Quiet ? "quiet mode" : "useful now");
    }

    public void Said(string key) => db.Exec("INSERT INTO spoken(key,at,count) VALUES($key,$now,1) ON CONFLICT(key) DO UPDATE SET at=$now, count=count+1", new { key, now = clock.Now });
    /// <summary>Learns which interruptions earn their place.</summary>
    public void Feedback(string key, bool helpful) => db.Exec($"UPDATE spoken SET {(helpful ? "helpful=helpful+1" : "dismissed=dismissed+1")} WHERE key=$key", new { key });
    public (int Helpful, int Dismissed) Record(string prefix) => db.Query("SELECT COALESCE(SUM(helpful),0) h, COALESCE(SUM(dismissed),0) d FROM spoken WHERE key LIKE $p", new { p = prefix + "%" }, r => ((int)r.Int("h"), (int)r.Int("d")))[0];
}

public enum Discipline { Disabled, Gentle, Contextual, Enforced }
public enum Push { Remind, Intervene, Enforce }
public sealed record Intervention(Push Push, string Key, Outlook Task, string[] Steps, string Why);

public sealed class DisciplineKeeper(Settings settings, Attention attention, IClock clock)
{
    DateTimeOffset? _noticed, _told; int _dismissed; DateTime _day; DateTimeOffset _snooze;
    public Discipline Mode => Enum.TryParse<Discipline>(settings.Get("discipline"), true, out var m) ? m : Discipline.Gentle;
    public string[] Authorized => settings.Get("discipline.apps", "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public void Dismiss() { _dismissed++; _snooze = clock.Now.AddMinutes(_dismissed >= 2 ? 600 : 30); _noticed = _told = null; attention.Feedback("discipline", false); }
    public void Break(TimeSpan t) { _snooze = clock.Now + t; _noticed = _told = null; }

    /// <summary>Returns null whenever there is any reasonable doubt. The order of these checks is the policy.</summary>
    public Intervention? Consider(Presence p, Plan plan)
    {
        var now = clock.Now;
        if (_day != now.LocalDateTime.Date) { _day = now.LocalDateTime.Date; _dismissed = 0; _noticed = _told = null; }
        if (Mode == Discipline.Disabled || now < _snooze) return null;
        var routine = Routine.From(settings);
        if (!routine.Working(now) || now.LocalDateTime.TimeOfDay < routine.Start.ToTimeSpan() + TimeSpan.FromMinutes(10)) return null;
        if (attention.Mode(p).Mode != Quiet.None) return null;
        if (p.Activity.Kind is not (Doing.Entertainment or Doing.Game) || p.Activity.Confidence < .8) { _noticed = _told = null; return null; }
        if (p.Lasted < TimeSpan.FromMinutes(3)) return null;

        // Only real work that actually has to happen today justifies saying anything.
        var due = plan.NeedsToday.FirstOrDefault();
        if (due == null) return null;

        _noticed ??= now;
        var key = "discipline";
        if (_told == null) { _told = now; return new(Push.Remind, key, due, [], p.Activity.Why); }
        if (Mode == Discipline.Gentle) return null;
        if (now - _told < TimeSpan.FromMinutes(Mode == Discipline.Enforced ? 2 : 10)) return null;

        var allowed = Authorized.Any(a => p.Activity.Window.App.Contains(a, StringComparison.OrdinalIgnoreCase) || p.Activity.Window.Host?.Contains(a, StringComparison.OrdinalIgnoreCase) == true || p.Activity.Window.Title.Contains(a, StringComparison.OrdinalIgnoreCase));
        _told = now.AddMinutes(25); // long gap before anything further, whatever happens now
        if (Mode == Discipline.Enforced && allowed && !p.RecordingNow && !p.RenderingNow && !p.DownloadingNow && p.Activity.Kind == Doing.Entertainment)
            return new(Push.Enforce, key, due, ["media.pause", "window.minimize", "workspace.prepare"], p.Activity.Why);
        return new(Push.Intervene, key, due, ["workspace.prepare"], p.Activity.Why);
    }
}
