using Jarvis.Core.Store;

namespace Jarvis.Core.Planning;

public sealed record Span(DateTimeOffset Start, DateTimeOffset End) { public double Minutes => (End - Start).TotalMinutes; }
public sealed record Routine(TimeOnly Home, TimeOnly Start, TimeOnly End)
{
    public static Routine From(Settings s) => new(s.Time("routine.home", "13:00"), s.Time("routine.start", "15:00"), s.Time("routine.end", "21:00"));
    public bool Personal(DateTimeOffset t) { var c = TimeOnly.FromDateTime(t.LocalDateTime); return c >= Home && c < Start; }
    public bool Working(DateTimeOffset t) { var c = TimeOnly.FromDateTime(t.LocalDateTime); return c >= Start && c < End; }
}

/// <summary>The owner's real working time: routine hours minus calendar commitments. All scheduling arithmetic happens here.</summary>
public sealed class WorkTime(Routine routine, IReadOnlyList<Span> busy)
{
    static DateTimeOffset At(DateTime day, TimeOnly t) { var d = day.Date + t.ToTimeSpan(); return new(d, TimeZoneInfo.Local.GetUtcOffset(d)); }

    public IEnumerable<Span> Day(DateTime day)
    {
        var end = routine.End > routine.Start ? At(day, routine.End) : At(day.AddDays(1), routine.End);
        var cur = At(day, routine.Start);
        foreach (var b in busy.Where(b => b.End > cur && b.Start < end).OrderBy(b => b.Start))
        {
            if (b.Start > cur) yield return new(cur, b.Start);
            if (b.End > cur) cur = b.End;
        }
        if (cur < end) yield return new(cur, end);
    }

    public IEnumerable<Span> From(DateTimeOffset t)
    {
        for (int i = 0; i < 120; i++)
            foreach (var s in Day(t.LocalDateTime.Date.AddDays(i)))
                if (s.End > t) yield return s.Start >= t ? s : new(t, s.End);
    }

    public double Between(DateTimeOffset a, DateTimeOffset b) => b <= a ? 0 : From(a).TakeWhile(s => s.Start < b).Sum(s => ((s.End < b ? s.End : b) - s.Start).TotalMinutes);

    /// <summary>The latest moment work can start and still finish by <paramref name="by"/>.</summary>
    public DateTimeOffset Back(DateTimeOffset by, double minutes)
    {
        for (int i = 0; i < 120; i++)
            foreach (var s in Day(by.LocalDateTime.Date.AddDays(-i)).Reverse())
            {
                if (s.Start >= by) continue;
                var end = s.End < by ? s.End : by;
                var have = (end - s.Start).TotalMinutes;
                if (have >= minutes) return end.AddMinutes(-minutes);
                minutes -= have;
            }
        return by.AddDays(-120);
    }
}

public sealed record Block(string Task, string Title, DateTimeOffset Start, DateTimeOffset End);
public sealed record Outlook(WorkTask Task, DateTimeOffset Finish, DateTimeOffset? MustFinish, DateTimeOffset? MustStart, double? SlackMinutes, string[] BlockedBy)
{
    public bool Late => SlackMinutes < 0;
}
public sealed record Plan(DateTimeOffset At, List<Block> Blocks, List<Outlook> Outlooks, double OpenMinutes)
{
    /// <summary>Ready tasks whose project misses a date if nothing more gets done today, most urgent first.</summary>
    public List<Outlook> NeedsToday { get; init; } = [];
    public IEnumerable<Block> On(DateTime day) => Blocks.Where(b => b.Start.LocalDateTime.Date == day.Date);
    public Outlook? For(string id) => Outlooks.FirstOrDefault(o => o.Task.Id == id);
}

/// <summary>
/// Deterministic, dependency-aware scheduling. No language model decides what is due: it is arithmetic over tasks,
/// learned durations and free time, so the same facts always give the same answer and every answer can be explained.
/// </summary>
public static class Planner
{
    const double Overhead = 1.15;       // switching, breaks, small surprises
    const int ReplyHours = 24;          // a brand rarely answers sooner
    static double Minutes(WorkTask t) => Math.Max(5, t.Estimate * Overhead);

    public static Plan Make(DateTimeOffset now, IReadOnlyList<WorkTask> tasks, IReadOnlyList<(string Task, string Needs)> deps, WorkTime time)
    {
        var plan = Pass(now, tasks, deps, time);
        var midnight = now.LocalDateTime.Date.AddDays(1);
        var idle = Pass(new(midnight, TimeZoneInfo.Local.GetUtcOffset(midnight)), tasks, deps, time);
        // A task matters today if doing nothing until tomorrow makes it, or anything in its project, late.
        var lost = idle.Outlooks.Where(o => o.Late).SelectMany(o => new[] { o.Task.Id, o.Task.Project }).OfType<string>().ToHashSet();
        return plan with { NeedsToday = [.. plan.Outlooks.Where(o => o.Task.Actor == Actor.Owner && o.Task.Status != Status.Waiting && o.BlockedBy.Length == 0 && (lost.Contains(o.Task.Id) || o.Task.Project is { } p && lost.Contains(p)))] };
    }

    static Plan Pass(DateTimeOffset now, IReadOnlyList<WorkTask> tasks, IReadOnlyList<(string Task, string Needs)> deps, WorkTime time)
    {
        var open = tasks.Where(t => t.Open).ToDictionary(t => t.Id);
        var needs = deps.Where(d => open.ContainsKey(d.Task) && open.ContainsKey(d.Needs)).ToLookup(d => d.Task, d => d.Needs);
        var feeds = deps.Where(d => open.ContainsKey(d.Task) && open.ContainsKey(d.Needs)).ToLookup(d => d.Needs, d => d.Task);

        // Backward: the latest each task may finish and start so that nothing after it slips.
        var mustEnd = new Dictionary<string, DateTimeOffset?>(); var mustStart = new Dictionary<string, DateTimeOffset?>();
        DateTimeOffset? Latest(string id)
        {
            if (mustEnd.TryGetValue(id, out var known)) return known;
            var t = open[id]; var e = t.Due;
            foreach (var f in feeds[id]) { Latest(f); if (mustStart[f] is { } s && (e == null || s < e)) e = s; }
            mustEnd[id] = e;
            mustStart[id] = e is not { } end ? null : t.Actor switch { Actor.Owner => time.Back(end, Minutes(t)), Actor.Other => end.AddHours(-ReplyHours), _ => end.AddMinutes(-Minutes(t)) };
            return e;
        }
        foreach (var id in open.Keys) Latest(id);

        // Forward: one owner, one thing at a time, most urgent ready task first.
        var finish = new Dictionary<string, DateTimeOffset>(); var blocks = new List<Block>();
        var left = open.Values.ToList(); var cursor = now;
        while (left.Count > 0)
        {
            var ready = left.Where(t => needs[t.Id].All(finish.ContainsKey)).ToList();
            if (ready.Count == 0) break; // cycles are refused on entry; this only guards hand-edited data
            DateTimeOffset Free(WorkTask t) => needs[t.Id].Select(n => finish[n]).Append(now).Max();
            foreach (var t in ready.Where(t => t.Actor != Actor.Owner || t.Status == Status.Waiting).ToList())
            {
                finish[t.Id] = t.Actor == Actor.Other || t.Status == Status.Waiting ? Free(t).AddHours(ReplyHours) : Free(t).AddMinutes(Minutes(t));
                left.Remove(t); ready.Remove(t);
            }
            if (ready.Count == 0) continue;
            var soon = ready.Where(t => Free(t) <= cursor).ToList();
            if (soon.Count == 0) { cursor = ready.Min(Free); continue; }
            var pick = soon.OrderByDescending(t => t.Status == Status.Doing).ThenBy(t => mustStart[t.Id] ?? DateTimeOffset.MaxValue).ThenByDescending(t => t.Weight).ThenBy(t => t.Created).First();
            var todo = Minutes(pick);
            foreach (var s in time.From(cursor))
            {
                var take = Math.Min(todo, s.Minutes);
                if (take < 1) continue;
                blocks.Add(new(pick.Id, pick.Title, s.Start, s.Start.AddMinutes(take)));
                todo -= take; cursor = s.Start.AddMinutes(take);
                if (todo < 1) break;
            }
            finish[pick.Id] = cursor;
            left.Remove(pick);
        }

        var looks = open.Values.Select(t =>
        {
            var f = finish.GetValueOrDefault(t.Id, now.AddYears(1));
            double? slack = mustEnd[t.Id] is { } e ? f <= e ? time.Between(f, e) : -Math.Max(1, t.Actor == Actor.Owner ? time.Between(e, f) : (f - e).TotalMinutes) : null;
            return new Outlook(t, f, mustEnd[t.Id], mustStart[t.Id], slack, [.. needs[t.Id]]);
        }).OrderBy(o => o.MustStart ?? DateTimeOffset.MaxValue).ToList();
        return new(now, blocks, looks, open.Values.Where(t => t.Actor == Actor.Owner).Sum(Minutes));
    }

    /// <summary>“What happens if I delay this?” Runs the same planner on a changed copy; nothing is saved.</summary>
    public static List<(WorkTask Task, DateTimeOffset Was, DateTimeOffset Now, bool BecomesLate)> Compare(Plan before, Plan after) =>
        [.. after.Outlooks.Select(a => (a, b: before.For(a.Task.Id))).Where(x => x.b != null && (x.a.Finish - x.b.Finish).TotalMinutes > 15 || x.b is { Late: false } && x.a.Late)
            .Select(x => (x.a.Task, x.b!.Finish, x.a.Finish, !x.b.Late && x.a.Late))];
}

public enum Severity { Info, Attention, Urgent }

/// <summary>The seven answers every warning owes the owner.</summary>
public sealed record Issue(string Key, Severity Severity, string What, string Why, DateTimeOffset? Critical, string[] Affected, string Recommend, string? ICan, string? YouMust);

public sealed record Surroundings(double? FreeGb = null, IReadOnlyList<(string Id, string Detail)>? BrokenConnectors = null);

public sealed class Predictor(Memory memory)
{
    static string When(DateTimeOffset t, DateTimeOffset now) => Phrase.Day(t, now);

    public List<Issue> Look(Plan plan, List<Deal> deals, List<Payment> payments, Surroundings around)
    {
        var now = plan.At; var found = new List<Issue>();

        // One issue per late chain, described by its end point and the step that has to move.
        foreach (var chain in plan.Outlooks.Where(o => o.Late && o.Task.Due != null))
        {
            var project = memory.ById(chain.Task.Project)?.Name;
            var upstream = plan.Outlooks.Where(o => o.Task.Project != null && o.Task.Project == chain.Task.Project).ToList();
            var next = upstream.Where(o => o.BlockedBy.Length == 0).OrderBy(o => o.MustStart).FirstOrDefault() ?? chain;
            var flexible = plan.Outlooks.Where(o => o.Task.Project != chain.Task.Project && !o.Task.Hard && o.Task.Actor == Actor.Owner && o.Finish < chain.Finish).OrderBy(o => o.Task.Weight).FirstOrDefault();
            var over = TimeSpan.FromMinutes(-chain.SlackMinutes!.Value);
            found.Add(new($"late:{chain.Task.Id}", chain.Task.Hard || (chain.Task.Due - now) < TimeSpan.FromDays(2) ? Severity.Urgent : Severity.Attention,
                $"{project ?? chain.Task.Title} is on course to miss {When(chain.Task.Due!.Value, now)}.",
                $"About {Phrase.Length(upstream.Where(o => o.Task.Actor == Actor.Owner).Sum(o => o.Task.Estimate) is var m and > 0 ? m : chain.Task.Estimate)} of work remains and it runs over by {Phrase.Length(over.TotalMinutes)} of working time.",
                next.MustStart, [.. upstream.Where(o => o.Late).Select(o => o.Task.Title)],
                flexible != null ? $"Move “{flexible.Task.Title}” after it, and start with “{next.Task.Title}”." : $"Start “{next.Task.Title}” now, or ask for a later date.",
                flexible != null ? "I can rearrange the flexible work." : chain.Task.Hard ? "I can draft a note asking for more time." : "I can move the date.", next.Task.Actor == Actor.Owner ? next.Task.Title : null));
        }

        // Tight but still possible: warn while it is cheap to fix.
        foreach (var o in plan.Outlooks.Where(o => !o.Late && o.Task.Due is { } d && d - now < TimeSpan.FromDays(3) && o.SlackMinutes < 90 && o.Task.Actor == Actor.Owner))
            found.Add(new($"tight:{o.Task.Id}", Severity.Attention, $"{memory.ById(o.Task.Project)?.Name ?? o.Task.Title} has almost no slack before {When(o.Task.Due!.Value, now)}.", $"Only {Phrase.Length(o.SlackMinutes!.Value)} of spare working time.", o.MustStart, [o.Task.Title], "Keep today clear for it.", "I can protect the time.", null));

        foreach (var o in plan.Outlooks.Where(o => o.Task.Stage == "thumbnail" && o.MustFinish is { } e && e - now < TimeSpan.FromHours(30)))
            found.Add(new($"thumb:{o.Task.Id}", Severity.Attention, $"{memory.ById(o.Task.Project)?.Name ?? "The next upload"} still has no thumbnail.", "It is the last thing you want to rush.", o.MustStart, [o.Task.Title], "Make it before the final export.", "I can gather reference ideas.", "Design choice"));

        foreach (var o in plan.Outlooks.Where(o => (o.Task.Stage == "approval" || o.Task.Status == Status.Waiting) && now - o.Task.Updated > TimeSpan.FromDays(2) && o.BlockedBy.Length == 0))
            found.Add(new($"waiting:{o.Task.Id}", Severity.Attention, $"Still waiting{(o.Task.WaitingOn is { } w ? " on " + w : "")}: {o.Task.Title}.", $"No movement for {(int)(now - o.Task.Updated).TotalDays} days.", o.MustFinish, [o.Task.Title], "Send a short follow-up.", "I can draft it.", "Approve sending"));

        foreach (var d in deals)
        {
            var brand = memory.ById(d.Brand)?.Name ?? "A sponsor";
            if (d.LastInbound is { } i && (d.LastOutbound == null || d.LastOutbound < i) && now - i > TimeSpan.FromHours(20))
                found.Add(new($"reply:{d.Id}:{i.ToUnixTimeSeconds()}", now - i > TimeSpan.FromDays(3) ? Severity.Urgent : Severity.Attention, $"{brand} is waiting for your reply.", $"Their last message came {Phrase.Ago(i, now)}.", null, [], "Answer today.", "I can draft a reply.", "Approve sending"));
            if (d.Certainty != Certainty.Confirmed)
                found.Add(new($"confirm:{d.Id}:{d.Deadline?.ToUnixTimeSeconds()}", Severity.Info, $"{brand}’s terms aren’t confirmed.", "I read them from a message, so I’m treating them as a proposal.", d.Deadline, [], "Check the deliverables and date.", null, "Confirm or correct them"));
            if (d.Certainty == Certainty.Confirmed && d.Deadline is { } dl && d.Project == null)
                found.Add(new($"unplanned:{d.Id}", Severity.Attention, $"{brand} has a deadline but no video yet.", $"It is due {When(dl, now)}.", dl.AddDays(-5), [], "Choose the video for it.", "I can build the production plan.", "Pick the concept"));
        }

        foreach (var p in payments.Where(p => p.Due < now))
            found.Add(new($"pay:{p.Id}", now - p.Due > TimeSpan.FromDays(14) ? Severity.Urgent : Severity.Attention, $"{memory.ById(deals.FirstOrDefault(d => d.Id == p.Deal)?.Brand)?.Name ?? "A sponsor"} hasn’t paid {Phrase.Money(p.Amount, p.Currency)}.", $"It was due {Phrase.Ago(p.Due!.Value, now)}, and I have no evidence of payment.", null, [], "Send a payment reminder.", "I can draft it.", "Approve sending, or tell me it arrived"));

        if (around.FreeGb is < 25 and var gb)
            found.Add(new("disk", gb < 10 ? Severity.Urgent : Severity.Attention, $"Only {gb:0} GB free on your working drive.", "A render can fail halfway without room for its files.", null, [], "Clear old render folders before the next export.", "I can list the largest folders.", "Choose what to delete"));
        foreach (var (id, detail) in around.BrokenConnectors ?? [])
            found.Add(new($"connector:{id}", Severity.Attention, $"{id} stopped syncing.", detail, null, [], "Reconnect it.", null, "Sign in again"));

        return [.. found.OrderByDescending(f => f.Severity).ThenBy(f => f.Critical ?? DateTimeOffset.MaxValue)];
    }
}

/// <summary>Small human phrasings shared by speech and screen.</summary>
public static class Phrase
{
    static readonly System.Globalization.CultureInfo C = System.Globalization.CultureInfo.InvariantCulture;
    public static string Clock(DateTimeOffset t) => t.LocalDateTime.Minute == 0 ? t.LocalDateTime.ToString("h tt", C) : t.LocalDateTime.ToString("h:mm tt", C);
    public static string Day(DateTimeOffset t, DateTimeOffset now)
    {
        var days = (t.LocalDateTime.Date - now.LocalDateTime.Date).Days;
        return days switch { 0 => "today", 1 => "tomorrow", -1 => "yesterday", > 1 and < 7 => t.LocalDateTime.ToString("dddd", C), _ => t.LocalDateTime.ToString("d MMMM", C) };
    }
    public static string Length(double minutes)
    {
        var m = (int)Math.Round(Math.Max(1, minutes));
        if (m < 60) return m == 1 ? "a minute" : $"{m} minutes";
        var h = Math.Round(m / 30.0) / 2;
        return h == 1 ? "an hour" : h == 1.5 ? "an hour and a half" : h % 1 == 0 ? $"{h:0} hours" : $"{Math.Floor(h):0} and a half hours";
    }
    public static string Ago(DateTimeOffset t, DateTimeOffset now) { var d = now - t; return d.TotalHours < 1 ? "just now" : d.TotalHours < 20 ? $"{d.TotalHours:0} hours ago" : d.TotalDays < 1.8 ? "yesterday" : $"{d.TotalDays:0} days ago"; }
    public static string Money(double a, string? c) => (c?.ToUpperInvariant()) switch { "INR" => "₹" + a.ToString("N0", new System.Globalization.CultureInfo("en-IN")), "USD" => "$" + a.ToString("N0", C), "EUR" => "€" + a.ToString("N0", C), "GBP" => "£" + a.ToString("N0", C), _ => $"{a.ToString("N0", C)} {c}" };
    public static string List(IEnumerable<string> items) { var a = items.ToArray(); return a.Length switch { 0 => "", 1 => a[0], 2 => $"{a[0]} and {a[1]}", _ => string.Join(", ", a[..^1]) + " and " + a[^1] }; }
}
