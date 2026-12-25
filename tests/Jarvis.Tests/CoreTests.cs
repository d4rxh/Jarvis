using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;

namespace Jarvis.Tests;

/// <summary>A complete core on a fresh database with a clock the test controls. Friday 18 December 2026, 15:10.</summary>
public sealed class Rig : IDisposable
{
    public FakeClock Clock = new(Local(new DateTime(2026, 12, 18, 15, 10, 0)));
    public string File = Path.Combine(Path.GetTempPath(), "jarvis-test-" + Guid.NewGuid().ToString("n"), "t.db");
    public Db Db = null!; public EventLog Events = null!; public Settings Settings = null!; public Memory Memory = null!; public Work Work = null!; public GuardianService Guardian = null!; public Attention Attention = null!;
    static DateTimeOffset Local(DateTime d) => new(d, TimeZoneInfo.Local.GetUtcOffset(d));
    public Rig() => Open();
    public void Open()
    {
        Db = new(File); Events = new(Db, Clock); Settings = new(Db, Clock); Memory = new(Db, Events, Clock); Work = new(Db, Events, Memory, Clock); Guardian = new(Db, Events, Settings, Clock); Attention = new(Db, Settings, Clock);
    }
    public void Restart() { Db.Dispose(); Open(); }
    public Plan Plan(params Core.Planning.Span[] busy) => Planner.Make(Clock.Now, Work.All(), Work.Deps(), new(Routine.From(Settings), busy));
    public DateTimeOffset At(int day, int hour, int min = 0) => Local(new DateTime(2026, 12, day, hour, min, 0));
    public void Dispose() { Db.Dispose(); try { Directory.Delete(Path.GetDirectoryName(File)!, true); } catch (IOException) { } }
}

public class MemoryTests
{
    [Fact] public void Decision_survives_restart_and_correction_wins()
    {
        using var r = new Rig(); var v = r.Memory.Entity("video", "Local AI Editor");
        r.Memory.Learn(v.Id, "upload date", "20 December", Certainty.Confirmed, 1, Origin.Owner, "owner");
        r.Restart();
        Assert.Equal("20 December", r.Memory.Current(v.Id, "Upload Date")!.Value);
        r.Memory.Correct(v.Id, "upload date", "22 December");
        r.Restart();
        Assert.Equal("22 December", r.Memory.Current(v.Id, "upload date")!.Value);
        var h = r.Memory.History(v.Id, "upload date");
        Assert.Equal(2, h.Count); Assert.Contains(h, x => x.ReplacedBy != null && x.Value == "20 December");
        Assert.Equal("22 December", Assert.Single(r.Memory.Search("local editor upload")).Fact.Value);
    }

    [Fact] public void Outside_content_cannot_override_the_owner_or_claim_confirmation()
    {
        using var r = new Rig(); var v = r.Memory.Entity("sponsor", "Acme");
        r.Memory.Learn(v.Id, "deadline", "20 December", Certainty.Confirmed, 1, Origin.Owner, "owner");
        var (_, conflict) = r.Memory.Learn(v.Id, "deadline", "19 December", Certainty.Confirmed, 1, Origin.External, "mail:1");
        Assert.NotNull(conflict); Assert.Equal(Certainty.Proposed, conflict!.Incoming.Certainty);
        Assert.Equal("20 December", r.Memory.Current(v.Id, "deadline")!.Value);
        Assert.Single(r.Events.Recent("memory.contradiction"));
    }

    [Fact] public void Forgetting_removes_every_version_and_is_owner_only()
    {
        using var r = new Rig(); var v = r.Memory.Entity("person", "Riya");
        r.Memory.Correct(v.Id, "phone", "111"); var f = r.Memory.Correct(v.Id, "phone", "222");
        Assert.Throws<UnauthorizedAccessException>(() => r.Memory.Forget(f.Id, Origin.Model));
        Assert.True(r.Memory.Forget(f.Id, Origin.Owner));
        Assert.Empty(r.Memory.History(v.Id, "phone")); Assert.Empty(r.Memory.Search("riya phone"));
    }

    [Fact] public void Graph_reaches_everything_a_deadline_touches()
    {
        using var r = new Rig(); var s = r.Memory.Entity("sponsor", "Acme"); var v = r.Memory.Entity("video", "GPU test"); var f = r.Memory.Entity("file", "script.md");
        r.Memory.Link(s.Id, "sponsors", v.Id); r.Memory.Link(v.Id, "has", f.Id);
        Assert.Equal(["GPU test", "script.md"], r.Memory.Around(s.Id).Select(x => x.Entity.Name));
        Assert.Equal(["GPU test", "Acme"], r.Memory.Around(f.Id).Select(x => x.Entity.Name));
    }

    [Fact] public void Duplicate_events_are_ignored()
    {
        using var r = new Rig();
        Assert.NotNull(r.Events.Publish("mail.received", new { id = 1 }, Origin.External, "gmail", "gmail:1"));
        Assert.Null(r.Events.Publish("mail.received", new { id = 1 }, Origin.External, "gmail", "gmail:1"));
        Assert.Single(r.Events.Recent("mail."));
    }
}

public class GuardianTests
{
    static ActionRequest Ask(string cap, Origin o, object? args = null, bool tainted = false) => new(cap, args ?? new { app = "chrome" }, o, "test", "test", tainted);

    [Fact] public void Outside_content_can_only_ever_read()
    {
        using var r = new Rig();
        foreach (var c in Capabilities.All.Values)
            Assert.Equal(c.Risk == Risk.Read ? Verdict.Allow : Verdict.Deny, r.Guardian.Evaluate(Ask(c.Id, Origin.External)).Verdict);
    }

    [Fact] public void Irreversible_actions_always_ask_even_the_owner_and_in_every_mode()
    {
        using var r = new Rig();
        foreach (var mode in Enum.GetNames<Autonomy>())
        {
            r.Settings.Set("autonomy", mode, Origin.Owner);
            foreach (var c in Capabilities.All.Values.Where(c => c.Risk == Risk.Irreversible && !c.OwnerOnly))
                foreach (var o in new[] { Origin.Owner, Origin.Model, Origin.System })
                    Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask(c.Id, o)).Verdict);
        }
        Assert.Throws<ArgumentException>(() => r.Guardian.SetGrant("mail.send", "*", "always", Origin.Owner));
    }

    [Fact] public void Nobody_but_the_owner_can_grant_approve_resume_or_change_settings()
    {
        using var r = new Rig();
        foreach (var o in new[] { Origin.System, Origin.Model, Origin.External })
        {
            Assert.Throws<UnauthorizedAccessException>(() => r.Guardian.SetGrant("tab.close", "*", "always", o));
            Assert.Throws<UnauthorizedAccessException>(() => r.Settings.Set("autonomy", "autonomous", o));
            Assert.Throws<UnauthorizedAccessException>(() => r.Guardian.Decide("x", true, o));
            Assert.Throws<UnauthorizedAccessException>(() => r.Guardian.Resume(o));
            Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("settings.write", o)).Verdict);
        }
    }

    [Fact] public void Approval_is_bound_to_exact_arguments_and_works_once()
    {
        using var r = new Rig(); var send = new { to = "a@b.c", body = "Hello" };
        var a = r.Guardian.Request(Ask("mail.send", Origin.Model, send), "Send", "why");
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), a.Id).Verdict); // not yet approved
        r.Guardian.Decide(a.Id, true, Origin.Owner);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, new { to = "evil@x.y", body = "Hello" }), a.Id).Verdict);
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), a.Id).Verdict);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), a.Id).Verdict);
        var b = r.Guardian.Request(Ask("mail.send", Origin.Model, send), "Send", "why"); r.Guardian.Decide(b.Id, true, Origin.Owner); r.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), b.Id).Verdict);
    }

    [Fact] public void Standing_permission_is_scoped_and_does_not_cover_tainted_plans()
    {
        using var r = new Rig(); r.Guardian.SetGrant("tab.close", "netflix.com", "always", Origin.Owner);
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("tab.close", Origin.System, new { host = "netflix.com" })).Verdict);
        Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask("tab.close", Origin.System, new { host = "docs.google.com" })).Verdict);
        Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask("tab.close", Origin.Model, new { host = "netflix.com" }, tainted: true)).Verdict);
        r.Guardian.SetGrant("tab.close", "*", "never", Origin.Owner);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("tab.close", Origin.Owner, new { host = "netflix.com" })).Verdict);
    }

    [Fact] public async Task Emergency_stop_cancels_running_work_and_blocks_new_work()
    {
        using var r = new Rig();
        var run = r.Guardian.Run(Ask("app.launch", Origin.Owner), "long", async c => { await Task.Delay(10_000, c); return new(true, "no"); });
        var t = System.Diagnostics.Stopwatch.StartNew(); r.Guardian.EmergencyStop("test"); var o = await run;
        Assert.False(o.Ok); Assert.True(t.ElapsedMilliseconds < 500); Assert.Equal("Stopped by you.", o.Message);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("app.launch", Origin.Owner)).Verdict);
        r.Guardian.Resume(Origin.Owner); Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("app.launch", Origin.Owner)).Verdict);
    }

    [Fact] public async Task Ledger_is_append_only_and_tamper_evident()
    {
        using var r = new Rig();
        await r.Guardian.Run(Ask("app.launch", Origin.Owner), "open", _ => Task.FromResult(new Outcome(true, "opened", true)));
        Assert.Null(r.Guardian.VerifyLedger()); Assert.Equal(["verified", "allowed"], r.Guardian.History().Select(h => h.Phase));
        Assert.ThrowsAny<Exception>(() => r.Db.Exec("UPDATE ledger SET phase='x'")); Assert.ThrowsAny<Exception>(() => r.Db.Exec("DELETE FROM ledger"));
        r.Db.Exec("DROP TRIGGER ledger_no_update"); r.Db.Exec("UPDATE ledger SET objective='forged' WHERE seq=1");
        Assert.Equal(1, r.Guardian.VerifyLedger());
    }
}

public class PlanningTests
{
    [Fact] public void Dependencies_order_work_and_cycles_are_refused()
    {
        using var r = new Rig(); var (_, t) = r.Work.StartVideo("GPU test", r.At(24, 18), sponsored: true);
        var p = r.Plan(); var f = t.ToDictionary(x => x.Stage, x => p.For(x.Id)!.Finish);
        Assert.True(f["script"] < f["recording"] && f["recording"] < f["editing"] && f["editing"] < f["approval"] && f["approval"] < f["scheduled"]);
        Assert.DoesNotContain(p.Outlooks, o => o.Late);
        Assert.Throws<InvalidOperationException>(() => r.Work.Need(t[0].Id, t[^1].Id));
    }

    [Fact] public void Work_is_only_planned_inside_free_working_time()
    {
        using var r = new Rig(); r.Work.StartVideo("GPU test", null); var busy = new Core.Planning.Span(r.At(18, 16), r.At(18, 18));
        var blocks = r.Plan(busy).Blocks; Assert.NotEmpty(blocks);
        foreach (var b in blocks)
        {
            Assert.InRange(b.Start.LocalDateTime.TimeOfDay, TimeSpan.FromHours(15), TimeSpan.FromHours(21)); Assert.InRange(b.End.LocalDateTime.TimeOfDay, TimeSpan.FromHours(15), TimeSpan.FromHours(21.001));
            Assert.False(b.Start < busy.End && b.End > busy.Start);
        }
    }

    [Fact] public void Impossible_deadline_is_reported_with_every_required_answer()
    {
        using var r = new Rig(); r.Work.StartVideo("Rushed", r.At(19, 17), sponsored: true); r.Work.Add("Clean desk", minutes: 120, weight: 1, due: r.At(18, 19));
        var i = new Predictor(r.Memory).Look(r.Plan(), [], [], new()).First(x => x.Key.StartsWith("late"));
        Assert.Equal(Severity.Urgent, i.Severity); Assert.Contains("Rushed", i.What); Assert.NotEmpty(i.Why); Assert.NotNull(i.Critical); Assert.NotEmpty(i.Affected); Assert.NotEmpty(i.Recommend); Assert.NotNull(i.ICan); Assert.NotNull(i.YouMust);
    }

    [Fact] public void Delay_simulation_changes_nothing_and_names_what_slips()
    {
        using var r = new Rig(); r.Work.StartVideo("GPU test", r.At(21, 18)); var before = r.Plan(); Assert.DoesNotContain(before.Outlooks, o => o.Late);
        var after = Planner.Make(r.Clock.Now.AddDays(3), r.Work.All(), r.Work.Deps(), new(Routine.From(r.Settings), []));
        Assert.Contains(Planner.Compare(before, after), d => d.BecomesLate); Assert.Equal(before.Blocks.Count, r.Plan().Blocks.Count);
    }

    [Fact] public void Estimates_learn_from_measured_time()
    {
        using var r = new Rig(); Assert.Equal(180, r.Work.Expected("editing"));
        for (int i = 0; i < 6; i++) { var t = r.Work.Add("Edit " + i, "editing"); r.Work.Set(t.Id, Status.Doing); r.Clock.Advance(TimeSpan.FromMinutes(300)); r.Work.Set(t.Id, Status.Done); }
        Assert.InRange(r.Work.Expected("editing"), 260, 300);
    }

    [Fact] public void Payment_is_never_received_without_evidence()
    {
        using var r = new Rig(); var d = r.Work.SaveDeal("Acme", "active", ["1 video"], r.At(25, 18), 40000, "INR", Certainty.Confirmed, "owner"); var p = r.Work.Expect(d.Id, 40000, "INR", r.At(10, 12));
        Assert.ThrowsAny<Exception>(() => r.Work.Received(p.Id, " "));
        Assert.Contains(new Predictor(r.Memory).Look(r.Plan(), r.Work.Deals(), r.Work.Payments(), new()), x => x.What.Contains("₹40,000") && x.What.Contains("hasn’t paid"));
        r.Work.Received(p.Id, "bank mail 12 Dec"); Assert.Empty(r.Work.Payments());
    }

    [Fact] public void Planner_is_fast_enough_to_run_on_every_change()
    {
        using var r = new Rig(); for (int i = 0; i < 20; i++) r.Work.StartVideo("Video " + i, r.At(28, 18).AddDays(i * 3), i % 3 == 0);
        r.Plan(); var t = System.Diagnostics.Stopwatch.StartNew(); r.Plan(); Assert.True(t.ElapsedMilliseconds < 250, $"{t.ElapsedMilliseconds} ms");
    }
}

public class DisciplineTests
{
    static Presence On(Rig r, string title, string app = "chrome", bool recording = false, int minutes = 5) =>
        new(r.Clock.Now, ActivityReader.Read(new(app, title), ActivityReader.Keywords(r.Memory.Entities("video").Select(e => e.Name))), TimeSpan.FromMinutes(minutes), recording);
    static (DisciplineKeeper, Rig) Make(string mode)
    {
        var r = new Rig(); r.Settings.Set("discipline", mode, Origin.Owner); r.Settings.Set("discipline.apps", "youtube, crunchyroll", Origin.Owner); r.Work.StartVideo("GPU benchmark", r.At(19, 21), from: "recording");
        return (new(r.Settings, r.Attention, r.Clock), r);
    }
    const string Anime = "One Piece Episode 1120 English Sub - YouTube - Google Chrome";

    [Fact] public void Reminds_then_enforces_only_after_notice()
    {
        var (d, r) = Make("enforced"); using var _ = r;
        Assert.Equal(Push.Remind, d.Consider(On(r, Anime), r.Plan())!.Push);
        Assert.Null(d.Consider(On(r, Anime), r.Plan()));
        r.Clock.Advance(TimeSpan.FromMinutes(3)); var i = d.Consider(On(r, Anime), r.Plan())!;
        Assert.Equal(Push.Enforce, i.Push); Assert.Contains("media.pause", i.Steps);
        r.Clock.Advance(TimeSpan.FromMinutes(5)); Assert.Null(d.Consider(On(r, Anime), r.Plan()));
    }

    [Theory]
    [InlineData("How to build AI agents with Claude - full tutorial - YouTube - Google Chrome")]
    [InlineData("RTX 5060 Ti review vs 4070 - YouTube - Google Chrome")]
    [InlineData("AI anime generator workflow tutorial - YouTube - Google Chrome")]
    [InlineData("GPU benchmark music video - YouTube - Google Chrome")]
    [InlineData("untitled thing - YouTube - Google Chrome")]
    [InlineData("YouTube Studio - Channel content - Google Chrome")]
    public void Never_interrupts_research_or_doubt(string title)
    {
        var (d, r) = Make("enforced"); using var _ = r;
        for (int i = 0; i < 6; i++) { Assert.Null(d.Consider(On(r, title), r.Plan())); r.Clock.Advance(TimeSpan.FromMinutes(5)); }
    }

    [Fact] public void Disabled_gentle_break_recording_personal_time_and_no_work_all_hold_back()
    {
        var (d, r) = Make("disabled"); using (r) Assert.Null(d.Consider(On(r, Anime), r.Plan()));
        (d, r) = Make("gentle"); using (r) { Assert.Equal(Push.Remind, d.Consider(On(r, Anime), r.Plan())!.Push); r.Clock.Advance(TimeSpan.FromMinutes(40)); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
        (d, r) = Make("enforced"); using (r) { d.Break(TimeSpan.FromMinutes(20)); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
        (d, r) = Make("enforced"); using (r) Assert.Null(d.Consider(On(r, Anime, recording: true), r.Plan()));
        (d, r) = Make("enforced"); using (r) { r.Clock.Now = r.At(18, 14); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
        (d, r) = Make("enforced"); using (r) { foreach (var t in r.Work.All()) r.Work.Set(t.Id, Status.Done); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
    }

    [Fact] public void Two_dismissals_end_it_for_the_day()
    {
        var (d, r) = Make("enforced"); using var _ = r;
        d.Consider(On(r, Anime), r.Plan()); d.Dismiss(); r.Clock.Advance(TimeSpan.FromMinutes(31)); Assert.NotNull(d.Consider(On(r, Anime), r.Plan())); d.Dismiss();
        for (int i = 0; i < 5; i++) { r.Clock.Advance(TimeSpan.FromMinutes(45)); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
    }

    [Fact] public void Attention_respects_recording_personal_time_and_repeats()
    {
        using var r = new Rig();
        Assert.False(r.Attention.Allow("a", Severity.Urgent, On(r, Anime, recording: true)).Show);
        Assert.True(r.Attention.Allow("a", Severity.Attention, null).Speak); r.Attention.Said("a"); Assert.False(r.Attention.Allow("a", Severity.Attention, null).Speak);
        r.Clock.Now = r.At(19, 14); Assert.False(r.Attention.Allow("b", Severity.Attention, null).Speak); Assert.True(r.Attention.Allow("b", Severity.Urgent, null).Speak);
        r.Settings.Set("quiet.mode", "donotdisturb", Origin.Owner); Assert.False(r.Attention.Allow("c", Severity.Urgent, null).Show);
    }
}

public class LanguageTests
{
    [Theory]
    [InlineData("What should I do today?", "agenda", "en")] [InlineData("Jarvis, aaj mujhe kya karna hai", "agenda", "hinglish")] [InlineData("आज मुझे क्या करना है", "agenda", "hi")]
    [InlineData("open chrome", "app.open", "en")] [InlineData("chrome kholo", "app.open", "hinglish")] [InlineData("क्रोम खोलो", "app.open", "hi")]
    [InlineData("what is blocking me", "blocking", "en")] [InlineData("stop", "stop", "en")] [InlineData("रुको", "stop", "hi")] [InlineData("itachi ruk jao", "stop", "hinglish")]
    [InlineData("recording is done", "task.done", "en")] [InlineData("script ho gaya", "task.done", "hinglish")] [InlineData("new video: I built an AI editor", "video.new", "en")]
    [InlineData("what happens if I delay the GPU video", "delay", "en")] [InlineData("tell me about Mahatma Gandhi", "knowledge", "en")] [InlineData("Mahatma Gandhi kaun the", "knowledge", "en")]
    [InlineData("महात्मा गांधी कौन थे", "knowledge", "hi")] [InlineData("remind me to call Riya tomorrow at 5 pm", "remind", "en")] [InlineData("quiet mode", "quiet.on", "en")] [InlineData("go to youtube.com", "url.open", "en")]
    [InlineData("where is the subscribe button", "show.where", "en")] [InlineData("which sponsor needs a response", "replies", "en")] [InlineData("ten minutes", "break", "en")] [InlineData("how much work is left", "remaining", "en")]
    [InlineData("prepare my editing workspace", "workspace", "en")] [InlineData("find the recording I made yesterday", "find.recording", "en")] [InlineData("which tasks can you handle yourself", "delegate", "en")]
    [InlineData("what time is it", "time", "en")] [InlineData("can I accept this collaboration", "capacity", "en")]
    public void Understands(string said, string intent, string lang) { var i = Router.Read(said); Assert.Equal(intent, i?.Name); if (said != "Mahatma Gandhi kaun the") Assert.Equal(lang, i!.Lang); }

    [Theory]
    [InlineData("close everything", "all")] [InlineData("Jarvis, close all the windows", "all")] [InlineData("clear the screen", "all")] [InlineData("sab band karo", "all")] [InlineData("सब बंद करो", "all")]
    [InlineData("close this window", "last")] [InlineData("hide the system window", "shut")] [InlineData("show the system status", "open")] [InlineData("show prototype controls", "open")]
    public void Controls_its_own_windows_by_voice(string said, string slot) { var i = Router.Read(said); Assert.Equal("panels", i?.Name); Assert.NotNull(i![slot]); }
    [Theory] [InlineData("close chrome")] [InlineData("show my sponsors")] [InlineData("what should I do today")] public void Other_requests_are_not_window_commands(string said) => Assert.NotEqual("panels", Router.Read(said)?.Name);

    [Theory] [InlineData("open chrome and then write an email to the sponsor")] [InlineData("I was thinking about maybe doing something with agents")] [InlineData("compare these two strategies for growing the channel")] [InlineData("open chrome and spotify")]
    public void Leaves_complex_requests_to_the_deep_path(string said) => Assert.Null(Router.Read(said));

    [Theory]
    [InlineData("call Riya tomorrow at 5 pm", 19, 17, "call Riya")] [InlineData("recording khatam karni hai kal tak", 19, 21, "recording khatam karni hai")] [InlineData("send invoice by monday", 21, 21, "send invoice")]
    [InlineData("edit in 3 days", 21, 21, "edit")] [InlineData("upload 24 december 6 pm", 24, 18, "upload")] [InlineData("शुक्रवार तक वीडियो", 25, 21, "वीडियो")] [InlineData("recording 5 baje", 18, 17, "recording")]
    public void Reads_dates(string said, int day, int hour, string rest)
    {
        using var r = new Rig(); var (at, left, _) = When.Parse(said, r.Clock.Now);
        Assert.Equal(r.At(day, hour), at); Assert.Equal(rest, left);
    }

    [Fact] public void Routing_takes_under_a_millisecond()
    {
        // Other tests run at the same time and the first calls pay for compiling, so the quickest of several batches is what routing itself costs.
        var best = double.MaxValue; for (int b = 0; b < 10; b++) { var t = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 100; i++) Router.Read("tell me about the history of computing"); best = Math.Min(best, t.Elapsed.TotalMilliseconds / 100); }
        Assert.True(best < 1, $"{best} ms");
    }
}

public class SceneTests
{
    [Fact] public void Untrusted_scenes_are_trimmed_or_refused()
    {
        var media = Directory.CreateTempSubdirectory().FullName;
        Assert.Throws<ArgumentException>(() => new Scene("evil", [new Notice("x")]).Checked(media));
        Assert.Throws<ArgumentException>(() => new Scene("knowledge", [new Portrait(@"C:\Windows\win.ini", "x", null, "y")]).Checked(media));
        Assert.Throws<ArgumentException>(() => new Scene("knowledge", [new Portrait(media + @"\..\secret.png", "x", null, "y")]).Checked(media));
        Assert.Throws<ArgumentException>(() => new Scene("knowledge", [new Chart("c", [new("a", double.NaN), new("b", 1)])]).Checked(media));
        var s = new Scene("notice", [new Notice(new string('a', 5000), "<script>")], Seconds: 99999).Checked(media);
        var n = Assert.IsType<Notice>(s.Parts[0]); Assert.Equal(900, n.Text.Length); Assert.Equal("normal", n.Tone); Assert.Equal(600, s.Seconds);
        Assert.IsType<Notice>(Json.Read<Scene>(Json.Write(s)).Parts[0]);
    }

    [Fact] public void Briefing_says_only_what_is_true()
    {
        using var r = new Rig(); var b = new Briefer(r.Settings, r.Db, r.Clock);
        Assert.Contains("Nothing is on my list yet", b.Start(r.Plan(), [], null, null).Spoken);
        r.Work.StartVideo("Rushed", r.At(19, 17), sponsored: true); var p = r.Plan(); var issues = new Predictor(r.Memory).Look(p, [], [], new());
        var s = b.Start(p, issues, null, null); Assert.StartsWith("Good afternoon, sir.", s.Spoken); Assert.Contains("Rushed", s.Spoken); Assert.True(s.Serious); s.Scene.Checked(Path.GetTempPath());
    }
}
