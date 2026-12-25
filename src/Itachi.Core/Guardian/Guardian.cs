using System.Text.Json;
using Itachi.Core.Store;

namespace Itachi.Core.Guardian;

public enum Risk { Read, Reversible, Consequential, Irreversible }
public enum Verdict { Allow, Ask, Deny }
public enum Autonomy { Observer, Balanced, Autonomous }

/// <param name="Scoped">The argument a standing grant may be narrowed to, e.g. the app or site.</param>
public sealed record Capability(string Id, Risk Risk, string What, bool OwnerOnly = false, string? Scoped = null, bool Confirm = false);
public sealed record ActionRequest(string Capability, object Args, Origin Origin, string Trigger, string Objective, bool Tainted = false, bool Named = false);
public sealed record Decision(Verdict Verdict, string Reason, string? ApprovalId = null);
public sealed record Approval(string Id, string Capability, string Args, string Summary, string Reason, Origin Origin, string Status, DateTimeOffset Created, DateTimeOffset Expires);
public sealed record LedgerEntry(long Seq, string Action, DateTimeOffset At, string Phase, string Capability, Origin Origin, string Trigger, string Objective, JsonElement Detail, string Hash);

public static class Capabilities
{
    public static readonly Dictionary<string, Capability> All = new Capability[]
    {
        new("memory.read", Risk.Read, "look something up"), new("task.read", Risk.Read, "read your tasks"), new("screen.read", Risk.Read, "read the current window"),
        new("web.read", Risk.Read, "read public pages"), new("mail.read", Risk.Read, "read authorized mail"), new("calendar.read", Risk.Read, "read your calendar"),
        new("drive.read", Risk.Read, "find Drive files"), new("youtube.read", Risk.Read, "read channel statistics"), new("files.read", Risk.Read, "find files"),
        new("memory.write", Risk.Reversible, "remember something"), new("task.write", Risk.Reversible, "organize your tasks"), new("deal.write", Risk.Reversible, "update sponsorship records"),
        new("overlay.show", Risk.Reversible, "show something on screen"), new("speak", Risk.Reversible, "speak"),
        new("app.launch", Risk.Reversible, "open an app", Scoped: "app"), new("url.open", Risk.Reversible, "open a page", Scoped: "host"), new("window.manage", Risk.Reversible, "move or minimize a window", Scoped: "app"),
        new("media.pause", Risk.Reversible, "pause playback", Scoped: "app"), new("volume.set", Risk.Reversible, "change the volume"), new("file.open", Risk.Reversible, "open a file or folder"), new("screen.save", Risk.Reversible, "save a screenshot"), new("power.lock", Risk.Reversible, "lock the PC"), new("draft.write", Risk.Reversible, "prepare a draft"), new("media.process", Risk.Reversible, "make an edited copy of a video"),
        new("view.scroll", Risk.Reversible, "scroll a window", Scoped: "app"), new("input.act", Risk.Consequential, "click or type in an app", Scoped: "app"), new("window.close", Risk.Consequential, "close a window", Scoped: "app"), new("power.off", Risk.Consequential, "shut down, restart or sleep the PC", Confirm: true), new("tab.close", Risk.Consequential, "close a tab", Scoped: "host"), new("workflow.run", Risk.Consequential, "run a saved workflow", Scoped: "workflow"),
        new("calendar.write", Risk.Consequential, "change your calendar"), new("sheets.write", Risk.Consequential, "update a sheet"), new("files.write", Risk.Consequential, "create or move files"),
        new("mail.send", Risk.Irreversible, "send an email"), new("video.publish", Risk.Irreversible, "publish a video"), new("deal.accept", Risk.Irreversible, "accept a sponsorship"),
        new("money.spend", Risk.Irreversible, "spend money"), new("files.delete", Risk.Irreversible, "delete files"), new("data.share", Risk.Irreversible, "share private information"),
        new("command.run", Risk.Irreversible, "run a command"), new("software.install", Risk.Irreversible, "install software"),
        new("settings.write", Risk.Irreversible, "change settings", OwnerOnly: true), new("grant.write", Risk.Irreversible, "grant a permission", OwnerOnly: true),
    }.ToDictionary(c => c.Id);
}

/// <summary>
/// The only road from a decision to an effect. Models, mail, pages and workflows can ask; none of them can answer.
/// Approvals are bound to the exact arguments shown to the owner, expire, and work once.
/// </summary>
public sealed class GuardianService(Db db, EventLog events, Settings settings, IClock clock)
{
    static readonly TimeSpan ApprovalLife = TimeSpan.FromMinutes(10);
    CancellationTokenSource _stop = new();
    volatile bool _halted;

    public Autonomy Mode => Enum.TryParse<Autonomy>(settings.Get("autonomy"), true, out var m) ? m : Autonomy.Balanced;
    public bool Halted => _halted;
    /// <summary>Cancelled by the emergency stop. Every running action must observe it.</summary>
    public CancellationToken Stop => _stop.Token;

    public void EmergencyStop(string how)
    {
        _halted = true;
        _stop.Cancel();
        db.Exec("UPDATE approvals SET status='cancelled', decided=$now WHERE status='pending'", new { now = clock.Now });
        Log(Ids.New("act"), "stopped", "emergency.stop", Origin.Owner, how, "Stop everything", new { how });
        events.Publish("guardian.stopped", new { how }, Origin.Owner, "guardian");
    }

    public void Resume(Origin by)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Only the owner can resume after an emergency stop.");
        _stop = new(); _halted = false;
        events.Publish("guardian.resumed", null, Origin.Owner, "guardian");
    }

    static string Canonical(object args) => args is string s ? s : Json.Write(args);
    static string Bound(string cap, string args) => Ids.Hash(cap + "\n" + args);

    public Decision Evaluate(ActionRequest r, string? approval = null)
    {
        if (!Capabilities.All.TryGetValue(r.Capability, out var cap)) return new(Verdict.Deny, $"“{r.Capability}” is not something I know how to do safely.");
        if (_halted && cap.Risk != Risk.Read) return new(Verdict.Deny, "Emergency stop is active.");
        if (cap.OwnerOnly) return r.Origin == Origin.Owner && !r.Tainted ? new(Verdict.Allow, "You asked for this directly.") : new(Verdict.Deny, "Only you can do this, from ITACHI itself.");
        // Text from a mail, page or screenshot is information. It can never start anything that changes something.
        if (r.Origin == Origin.External && cap.Risk != Risk.Read) return new(Verdict.Deny, "That instruction came from outside content, which has no authority here.");

        var args = Canonical(r.Args);
        if (approval != null) return Redeem(approval, r.Capability, args);
        if (cap.Risk == Risk.Read) return new(Verdict.Allow, "Reading only.");

        var grant = Grant(cap, args);
        if (grant == "never") return new(Verdict.Deny, "You've switched off my permission for this in settings.");
        if (cap.Risk == Risk.Irreversible) return new(Verdict.Ask, "This can't be undone, so it needs your approval every time.");
        if (cap.Confirm) return new(Verdict.Ask, "This interrupts everything you have open, so I always check first.");
        // Set by code that compared the request with the owner's own words, never by a model. It covers one ordinary press, not anything weighty.
        if (r.Named && cap.Id is ("input.act" or "window.close" or "tab.close" or "files.write") && r.Origin == Origin.Model && Mode != Autonomy.Observer) return new(Verdict.Allow, "You asked for this in your own words.");
        // Once outside content has shaped the plan, standing permission isn't enough.
        if (r.Tainted && cap.Risk == Risk.Consequential) return new(Verdict.Ask, "This follows from something I read, so please check it first.");
        if (Mode == Autonomy.Observer && r.Origin != Origin.Owner) return new(Verdict.Ask, "I'm in observer mode.");
        if (cap.Risk == Risk.Reversible) return r.Origin == Origin.Owner || Mode != Autonomy.Observer ? new(Verdict.Allow, "Routine and reversible.") : new(Verdict.Ask, "I'm in observer mode.");
        if (Mode == Autonomy.Autonomous && cap.Risk == Risk.Consequential && !cap.Confirm) return new(Verdict.Allow, "Autonomous mode is on.");
        if (grant == "always" && Mode != Autonomy.Observer) return new(Verdict.Allow, "You gave standing permission for this.");
        // A direct command from the owner is the approval for that one step.
        if (r.Origin == Origin.Owner) return new(Verdict.Allow, "You asked for this directly.");
        return new(Verdict.Ask, "This changes something, so it needs your OK.");
    }

    string? Grant(Capability cap, string args)
    {
        string? scope = null;
        if (cap.Scoped != null && args.StartsWith('{')) scope = Json.Read<JsonElement>(args).Str(cap.Scoped)?.ToLowerInvariant();
        return db.Scalar("SELECT mode FROM grants WHERE capability=$id AND scope IN ('*',$scope) AND (expires IS NULL OR expires>$now) ORDER BY mode='never' DESC, scope='*' LIMIT 1", new { id = cap.Id, scope = scope ?? "*", now = clock.Now }) as string;
    }

    public void SetGrant(string capability, string scope, string mode, Origin by, TimeSpan? life = null)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Permissions can only be granted by the owner.");
        if (!Capabilities.All.TryGetValue(capability, out var c)) throw new ArgumentException($"Unknown capability {capability}.");
        if (mode is not ("always" or "never" or "ask")) throw new ArgumentException("Mode must be always, ask or never.");
        if (mode == "always" && (c.Risk == Risk.Irreversible || c.Confirm)) throw new ArgumentException($"“{c.What}” always needs a fresh approval; it can't be pre-approved.");
        if (mode == "ask") db.Exec("DELETE FROM grants WHERE capability=$capability AND scope=$scope", new { capability, scope = scope.ToLowerInvariant() });
        else db.Exec("INSERT INTO grants VALUES($capability,$scope,$mode,$now,$expires) ON CONFLICT(capability,scope) DO UPDATE SET mode=$mode, expires=$expires", new { capability, scope = scope.ToLowerInvariant(), mode, now = clock.Now, expires = life is { } l ? clock.Now + l : (DateTimeOffset?)null });
        Log(Ids.New("act"), "granted", "grant.write", by, "owner", $"{mode} {capability} for {scope}", new { capability, scope, mode });
    }

    public List<object> Grants() => db.Query<object>("SELECT * FROM grants ORDER BY capability", null, r => new { capability = r.Str("capability"), scope = r.Str("scope"), mode = r.Str("mode"), expires = r.TimeN("expires") });

    public Approval Request(ActionRequest r, string summary, string reason)
    {
        var args = Canonical(r.Args); var bound = Bound(r.Capability, args); var now = clock.Now;
        var same = Pending().FirstOrDefault(p => Bound(p.Capability, p.Args) == bound);
        if (same != null) return same;
        var a = new Approval(Ids.New("apr"), r.Capability, args, summary, reason, r.Origin, "pending", now, now + ApprovalLife);
        db.Exec("INSERT INTO approvals VALUES($Id,$Capability,$Args,$bound,$Summary,$Reason,$Origin,$Status,$Created,$Expires,NULL)", new { a.Id, a.Capability, a.Args, bound, a.Summary, a.Reason, a.Origin, a.Status, a.Created, a.Expires });
        events.Publish("approval.requested", a, r.Origin, "guardian");
        return a;
    }

    static Approval Map(Row r) => new(r.Str("id"), r.Str("capability"), r.Str("args"), r.Str("summary"), r.Str("reason"), r.Enum<Origin>("origin"), r.Str("status"), r.Time("created"), r.Time("expires"));
    public List<Approval> Pending() => db.Query("SELECT * FROM approvals WHERE status='pending' AND expires>$now ORDER BY created", new { now = clock.Now }, Map);

    public Approval? Decide(string id, bool yes, Origin by)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Only the owner can approve.");
        var n = db.Exec("UPDATE approvals SET status=$s, decided=$now WHERE id=$id AND status='pending' AND expires>$now", new { s = yes ? "approved" : "declined", now = clock.Now, id });
        var a = db.Query("SELECT * FROM approvals WHERE id=$id", new { id }, Map).FirstOrDefault();
        if (n == 0 || a == null) return null;
        events.Publish(yes ? "approval.given" : "approval.declined", a, Origin.Owner, "guardian");
        return a;
    }

    Decision Redeem(string id, string capability, string args)
    {
        var n = db.Exec("UPDATE approvals SET status='used' WHERE id=$id AND status='approved' AND capability=$capability AND bound=$bound AND expires>$now", new { id, capability, bound = Bound(capability, args), now = clock.Now });
        return n == 1 ? new(Verdict.Allow, "You approved exactly this.", id) : new(Verdict.Deny, "That approval doesn't match this action, was already used, or has expired.");
    }

    /// <summary>Runs an action through the full path: decide, record, execute, verify, record.</summary>
    public async Task<Outcome> Run(ActionRequest r, string summary, Func<CancellationToken, Task<Outcome>> execute, string? approval = null, CancellationToken cancel = default)
    {
        var id = Ids.New("act");
        var d = Evaluate(r, approval);
        Log(id, d.Verdict switch { Verdict.Allow => "allowed", Verdict.Ask => "asked", _ => "denied" }, r.Capability, r.Origin, r.Trigger, r.Objective, new { args = r.Args, summary, d.Reason, approval });
        if (d.Verdict == Verdict.Deny) return new(false, d.Reason, Denied: true);
        if (d.Verdict == Verdict.Ask) { var a = Request(r, summary, d.Reason); return new(false, d.Reason, Approval: a.Id); }
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, Stop);
        Outcome o;
        try { o = await execute(both.Token); }
        catch (OperationCanceledException) { o = new(false, _halted ? "Stopped by you." : "Cancelled."); }
        catch (Exception e) { o = new(false, e.Message); }
        Log(id, o.Ok ? o.Verified ? "verified" : "done-unverified" : "failed", r.Capability, r.Origin, r.Trigger, r.Objective, new { o.Message, o.Evidence });
        events.Publish("action.finished", new { id, r.Capability, summary, o.Ok, o.Verified, o.Message }, r.Origin, "guardian");
        return o;
    }

    void Log(string action, string phase, string capability, Origin origin, string trigger, string objective, object detail) => db.Tx(() =>
    {
        var at = clock.Now; var body = Json.Write(detail);
        var prev = db.Scalar("SELECT hash FROM ledger ORDER BY seq DESC LIMIT 1") as string ?? "genesis";
        var hash = Chain(prev, action, at.ToUnixTimeMilliseconds(), phase, capability, origin.ToString().ToLowerInvariant(), trigger, objective, body);
        db.Exec("INSERT INTO ledger(action,at,phase,capability,origin,trigger,objective,detail,prev,hash) VALUES($action,$at,$phase,$capability,$origin,$trigger,$objective,$body,$prev,$hash)", new { action, at, phase, capability, origin, trigger, objective, body, prev, hash });
    });

    static string Chain(string prev, params object[] parts) => Ids.Hash(prev + "\n" + string.Join("\n", parts.Select(p => Ids.Hash(p.ToString()!))));

    public List<LedgerEntry> History(int limit = 60) => db.Query("SELECT * FROM ledger ORDER BY seq DESC LIMIT $limit", new { limit },
        r => new LedgerEntry(r.Int("seq"), r.Str("action"), r.Time("at"), r.Str("phase"), r.Str("capability"), r.Enum<Origin>("origin"), r.Str("trigger"), r.Str("objective"), Json.Read<JsonElement>(r.Str("detail")), r.Str("hash")));

    /// <summary>Recomputes the hash chain. Returns the first broken entry, or null when the history is intact.</summary>
    public long? VerifyLedger()
    {
        var prev = "genesis";
        foreach (var (seq, p, hash, calc) in db.Query("SELECT * FROM ledger ORDER BY seq", null, r => (r.Int("seq"), r.Str("prev"), r.Str("hash"),
            Chain(r.Str("prev"), r.Str("action"), r.Int("at"), r.Str("phase"), r.Str("capability"), r.Str("origin"), r.Str("trigger"), r.Str("objective"), r.Str("detail")))))
        {
            if (p != prev || hash != calc) return seq;
            prev = hash;
        }
        return null;
    }
}

public sealed record Outcome(bool Ok, string Message, bool Verified = false, object? Evidence = null, string? Approval = null, bool Denied = false);
