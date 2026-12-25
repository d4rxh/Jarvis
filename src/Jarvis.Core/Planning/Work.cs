using Jarvis.Core.Store;

namespace Jarvis.Core.Planning;

public enum Status { Todo, Doing, Waiting, Done, Dropped }
public enum Actor { Owner, Jarvis, Other }

public sealed record WorkTask(string Id, string Title, string? Project, string Stage, Status Status, int Estimate, int? Actual, DateTimeOffset? Due, bool Hard, int Weight, Actor Actor,
    Certainty Certainty, string Source, DateTimeOffset Created, DateTimeOffset Updated, DateTimeOffset? Started, DateTimeOffset? Done, string? WaitingOn)
{
    public bool Open => Status is Status.Todo or Status.Doing or Status.Waiting;
}
public sealed record Deal(string Id, string Brand, string? Project, string Status, string[] Deliverables, DateTimeOffset? Deadline, double? Amount, string? Currency, Certainty Certainty, string Source, DateTimeOffset Updated, DateTimeOffset? LastInbound, DateTimeOffset? LastOutbound);
public sealed record Payment(string Id, string Deal, string Status, double Amount, string Currency, DateTimeOffset? Due, string? Evidence);

/// <summary>The content pipeline. Default minutes are only a first guess; they give way to the owner's measured times.</summary>
public static class Pipeline
{
    public static readonly (string Stage, string Verb, int Minutes, Actor Actor)[] Stages =
    [
        ("idea", "Settle the idea for", 20, Actor.Owner), ("research", "Research", 60, Actor.Owner), ("script", "Write the script for", 90, Actor.Owner), ("recording", "Record", 90, Actor.Owner),
        ("editing", "Edit", 180, Actor.Owner), ("thumbnail", "Make the thumbnail for", 45, Actor.Owner), ("seo", "Prepare title and description for", 20, Actor.Jarvis), ("approval", "Get approval on", 15, Actor.Other),
        ("scheduled", "Schedule", 10, Actor.Owner), ("published", "Publish", 5, Actor.Owner), ("analysis", "Review performance of", 20, Actor.Jarvis),
    ];
    public static int Default(string stage) => Stages.FirstOrDefault(s => s.Stage == stage) is { Stage: not null } s ? s.Minutes : 45;
}

public sealed class Work(Db db, EventLog events, Memory memory, IClock clock)
{
    static WorkTask Map(Row r) => new(r.Str("id"), r.Str("title"), r.StrN("project"), r.Str("stage"), r.Enum<Status>("status"), (int)r.Int("estimate"), r.IntN("actual"), r.TimeN("due"), r.Bool("hard"), (int)r.Int("weight"),
        r.Enum<Actor>("actor"), r.Enum<Certainty>("certainty"), r.Str("source"), r.Time("created"), r.Time("updated"), r.TimeN("started"), r.TimeN("done"), r.StrN("waiting_on"));

    public List<WorkTask> All(bool open = true) => db.Query($"SELECT * FROM tasks {(open ? "WHERE status IN ('todo','doing','waiting')" : "")} ORDER BY due IS NULL, due, created", null, Map);
    public WorkTask? Get(string id) => db.Query("SELECT * FROM tasks WHERE id=$id", new { id }, Map).FirstOrDefault();
    public List<(string Task, string Needs)> Deps() => db.Query("SELECT task,needs FROM deps", null, r => (r.Str("task"), r.Str("needs")));

    public WorkTask? Find(string words)
    {
        var want = Memory.Norm(words).Split(' ').Where(w => w.Length > 2).ToHashSet();
        if (want.Count == 0) return null;
        var scored = All().Select(t => (t, s: Memory.Norm(t.Title + " " + memory.ById(t.Project)?.Name).Split(' ').ToHashSet().Count(want.Contains))).Where(x => x.s > 0).OrderByDescending(x => x.s).ToList();
        // Only act on an unambiguous reference.
        return scored.Count == 0 || scored.Count > 1 && scored[0].s == scored[1].s ? null : scored[0].t;
    }

    public WorkTask Add(string title, string stage = "general", string? project = null, int? minutes = null, DateTimeOffset? due = null, bool hard = false, int weight = 2, Actor actor = Actor.Owner,
        Certainty certainty = Certainty.Confirmed, string source = "owner", string? waitingOn = null, params string[] needs)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A task needs a title.");
        var now = clock.Now;
        var t = new WorkTask(Ids.New("tsk"), title.Trim(), project, stage, waitingOn != null ? Status.Waiting : Status.Todo, minutes ?? Expected(stage), null, due, hard, Math.Clamp(weight, 1, 5), actor, certainty, source, now, now, null, null, waitingOn);
        db.Tx(() =>
        {
            db.Exec("INSERT INTO tasks VALUES($Id,$Title,$Project,$Stage,$Status,$Estimate,$Actual,$Due,$Hard,$Weight,$Actor,$Certainty,$Source,$Created,$Updated,$Started,$Done,$WaitingOn)", t);
            foreach (var n in needs) Need(t.Id, n);
        });
        events.Publish("task.added", new { t.Id, t.Title, t.Due }, Origin.System, source);
        return t;
    }

    public void Need(string task, string needs)
    {
        if (task == needs || Reaches(needs, task)) throw new InvalidOperationException("That would make the tasks wait on each other forever.");
        db.Exec("INSERT INTO deps VALUES($task,$needs) ON CONFLICT DO NOTHING", new { task, needs });
    }

    bool Reaches(string from, string to) => db.Scalar("WITH RECURSIVE w(id) AS (SELECT $from UNION SELECT d.needs FROM deps d JOIN w ON d.task=w.id) SELECT 1 FROM w WHERE id=$to LIMIT 1", new { from, to }) != null;

    public WorkTask Set(string id, Status status, int? actual = null, string? waitingOn = null)
    {
        var t = Get(id) ?? throw new KeyNotFoundException("No such task.");
        var now = clock.Now;
        // Only trust a measured duration when the task was actually started and finished in one plausible sitting.
        var measured = actual ?? (status == Status.Done && t.Started is { } s && (now - s).TotalMinutes is > 2 and < 600 ? (int)(now - s).TotalMinutes : null);
        db.Exec("UPDATE tasks SET status=$status, updated=$now, started=CASE WHEN $status='doing' THEN COALESCE(started,$now) ELSE started END, done=CASE WHEN $status='done' THEN $now ELSE NULL END, actual=COALESCE($measured,actual), waiting_on=$waitingOn WHERE id=$id",
            new { id, status, now, measured, waitingOn });
        events.Publish("task." + status.ToString().ToLowerInvariant(), new { id, t.Title }, Origin.System, "work");
        return Get(id)!;
    }

    public void Move(string id, DateTimeOffset? due) { db.Exec("UPDATE tasks SET due=$due, updated=$now WHERE id=$id", new { id, due, now = clock.Now }); events.Publish("task.moved", new { id, due }, Origin.System, "work"); }
    public void Estimate(string id, int minutes) => db.Exec("UPDATE tasks SET estimate=$minutes, updated=$now WHERE id=$id", new { id, minutes, now = clock.Now });

    /// <summary>Learned duration: the owner's median for this kind of work, blended with the default until there is enough evidence.</summary>
    public int Expected(string stage)
    {
        var past = db.Query("SELECT actual FROM tasks WHERE stage=$stage AND status='done' AND actual IS NOT NULL ORDER BY done DESC LIMIT 12", new { stage }, r => (double)r.Int("actual"));
        var prior = Pipeline.Default(stage);
        if (past.Count == 0) return prior;
        past.Sort();
        var median = past.Count % 2 == 1 ? past[past.Count / 2] : (past[past.Count / 2 - 1] + past[past.Count / 2]) / 2;
        var trust = past.Count / (past.Count + 2.0);
        return (int)Math.Round(trust * median + (1 - trust) * prior);
    }

    /// <summary>Creates a whole production chain for a video, each stage waiting on the one before.</summary>
    public (Entity Video, List<WorkTask> Tasks) StartVideo(string title, DateTimeOffset? upload, bool sponsored = false, string from = "script", string source = "owner", Certainty certainty = Certainty.Confirmed)
    {
        var video = memory.Entity("video", title);
        var made = new List<WorkTask>();
        db.Tx(() =>
        {
            string? script = null, edit = null, approval = null;
            var first = Array.FindIndex(Pipeline.Stages, s => s.Stage == from);
            foreach (var (stage, verb, _, actor) in Pipeline.Stages.Skip(Math.Max(0, first)))
            {
                if (stage == "approval" && !sponsored) continue;
                if (stage is "published" or "analysis") continue;
                string[] needs = stage switch
                {
                    "thumbnail" or "seo" => script != null ? [script] : [], // these can run beside the edit
                    "approval" => [edit!],
                    "scheduled" => [.. made.Where(m => m.Stage is "thumbnail" or "seo").Select(m => m.Id).Append(approval ?? edit).OfType<string>()],
                    _ => made.Count > 0 ? [made[^1].Id] : [],
                };
                var t = Add($"{verb} “{title}”", stage, video.Id, due: stage == "scheduled" ? upload : null, hard: sponsored && stage == "scheduled", weight: sponsored ? 4 : 3, actor: actor, certainty: certainty, source: source, needs: needs);
                made.Add(t);
                if (stage == "script") script = t.Id; else if (stage == "editing") edit = t.Id; else if (stage == "approval") approval = t.Id;
            }
        });
        return (video, made);
    }

    static Deal MapDeal(Row r) => new(r.Str("id"), r.Str("brand"), r.StrN("project"), r.Str("status"), Json.Read<string[]>(r.Str("deliverables")), r.TimeN("deadline"), r.NumN("amount"), r.StrN("currency"), r.Enum<Certainty>("certainty"), r.Str("source"), r.Time("updated"), r.TimeN("last_inbound"), r.TimeN("last_outbound"));
    public List<Deal> Deals(bool active = true) => db.Query($"SELECT * FROM deals {(active ? "WHERE status NOT IN ('closed','declined')" : "")} ORDER BY deadline IS NULL, deadline", null, MapDeal);

    /// <summary>Records what a message says about a sponsorship. It stays "proposed" until the owner confirms it.</summary>
    public Deal SaveDeal(string brand, string status, string[] deliverables, DateTimeOffset? deadline, double? amount, string? currency, Certainty certainty, string source, DateTimeOffset? inbound = null)
    {
        var b = memory.Entity("sponsor", brand); var now = clock.Now;
        var cur = Deals().FirstOrDefault(d => d.Brand == b.Id);
        var id = cur?.Id ?? Ids.New("dea");
        if (cur == null)
            db.Exec("INSERT INTO deals VALUES($id,$brand,NULL,$status,$dl,$deadline,$amount,$currency,$certainty,$source,$now,$now,$inbound,NULL)", new { id, brand = b.Id, status, dl = Json.Write(deliverables), deadline, amount, currency, certainty, source, now, inbound });
        else
        {
            if (cur.Deadline is { } was && deadline is { } want && Math.Abs((was - want).TotalHours) > 12)
                events.Publish("deal.deadline-changed", new { id, brand = b.Name, was, now = want, source }, Origin.External, source);
            db.Exec("UPDATE deals SET status=$status, deliverables=CASE WHEN $dl='[]' THEN deliverables ELSE $dl END, deadline=COALESCE($deadline,deadline), amount=COALESCE($amount,amount), currency=COALESCE($currency,currency), certainty=CASE WHEN $deadline IS NOT NULL AND $deadline<>deadline THEN $certainty ELSE certainty END, source=$source, updated=$now, last_inbound=COALESCE($inbound,last_inbound) WHERE id=$id",
                new { id, status, dl = Json.Write(deliverables), deadline, amount, currency, certainty, source, now, inbound });
        }
        return db.Query("SELECT * FROM deals WHERE id=$id", new { id }, MapDeal)[0];
    }

    public void LinkDeal(string deal, string video) { db.Exec("UPDATE deals SET project=$video WHERE id=$deal", new { deal, video }); var d = Deals(false).First(x => x.Id == deal); memory.Link(d.Brand, "sponsors", video); }
    public void Replied(string deal) => db.Exec("UPDATE deals SET last_outbound=$now WHERE id=$deal", new { deal, now = clock.Now });
    public void ConfirmDeal(string deal, Origin by) { if (by != Origin.Owner) throw new UnauthorizedAccessException("Only the owner can confirm a sponsorship."); db.Exec("UPDATE deals SET certainty='confirmed', status='active', updated=$now WHERE id=$deal", new { deal, now = clock.Now }); }

    public Payment Expect(string deal, double amount, string currency, DateTimeOffset? due, string status = "expected")
    {
        var p = new Payment(Ids.New("pay"), deal, status, amount, currency, due, null);
        db.Exec("INSERT INTO payments VALUES($Id,$Deal,$Status,$Amount,$Currency,$Due,NULL,$now,$now)", new { p.Id, p.Deal, p.Status, p.Amount, p.Currency, p.Due, now = clock.Now });
        return p;
    }
    /// <summary>The database itself refuses "received" without evidence.</summary>
    public void Received(string payment, string evidence) => db.Exec("UPDATE payments SET status='received', evidence=$evidence, updated=$now WHERE id=$payment", new { payment, evidence = string.IsNullOrWhiteSpace(evidence) ? null : evidence, now = clock.Now });
    public List<Payment> Payments(bool open = true) => db.Query($"SELECT * FROM payments {(open ? "WHERE status<>'received'" : "")} ORDER BY due", null, r => new Payment(r.Str("id"), r.Str("deal"), r.Str("status"), r.Num("amount"), r.Str("currency"), r.TimeN("due"), r.StrN("evidence")));
}
