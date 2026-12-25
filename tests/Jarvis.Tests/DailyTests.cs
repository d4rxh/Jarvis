using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;
using Jarvis.Service;

namespace Jarvis.Tests;

/// <summary>What everyday commands really do. Nothing here opens an app, plays anything or presses a key: those are tried by hand.</summary>
public class DailyTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-day-" + Guid.NewGuid().ToString("n")); readonly FakeClock _clock; readonly Scripted _mind = new("local"); readonly Kernel k;
    public DailyTests() { var d = new DateTime(2026, 12, 18, 15, 10, 0); _clock = new(new(d, TimeZoneInfo.Local.GetUtcOffset(d))); k = new(_dir, _clock, _ => [_mind]); }
    Task<Reply> Ask(string t, string via = "cli") => k.Assistant.Ask(t, via, false);
    public void Dispose() { k.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Theory]
    [InlineData("set a timer for 10 minutes", "timer", 15, 20, 18, "")]
    [InlineData("10 minute ka timer lagao", "timer", 15, 20, 18, "")]
    [InlineData("remind me in 20 minutes to check the render", "note", 15, 30, 18, "Check the render")]
    [InlineData("remind me to call mom at 7", "note", 19, 0, 18, "Call mom")]
    [InlineData("remind me to call Riya tomorrow at 5 pm", "note", 17, 0, 19, "Call Riya")]
    [InlineData("wake me up at 7", "wake", 7, 0, 19, "")]
    public void The_time_and_the_matter_are_taken_apart(string said, string kind, int h, int m, int day, string what)
    {
        var w = Assistant.When_(said, kind, _clock.Now)!.Value; Assert.Equal((h, m, day), (w.At.LocalDateTime.Hour, w.At.LocalDateTime.Minute, w.At.LocalDateTime.Day)); Assert.Equal(what, w.What);
    }

    [Fact] public async Task A_timer_rings_once_and_can_be_listed_cancelled_and_undone()
    {
        var r = await Ask("set a timer for 10 minutes"); Assert.True(r.Ok, r.Text); Assert.Contains("10 min", r.Text); Assert.Single(k.Reminders.Waiting()); Assert.Empty(k.Work.All());
        Assert.Contains("Timer", (await Ask("what reminders do I have")).Text); await k.Reminders.Due(); Assert.Single(k.Reminders.Waiting());
        _clock.Now += TimeSpan.FromMinutes(10.1); await k.Reminders.Due(); Assert.Empty(k.Reminders.Waiting()); Assert.Single(k.Events.Recent("reminder.due", 10)); await k.Reminders.Due(); Assert.Single(k.Events.Recent("reminder.due", 10));
        await Ask("set a timer for 5 minutes"); await Ask("undo"); Assert.Empty(k.Reminders.Waiting()); await Ask("set a timer for 5 minutes"); await Ask("cancel the timer"); Assert.Empty(k.Reminders.Waiting()); Assert.Equal(0, _mind.Calls);
    }

    [Fact] public async Task A_reminder_survives_a_restart_and_waits_while_recording()
    {
        await Ask("remind me in 20 minutes to check the render"); _clock.Now += TimeSpan.FromHours(2); using var again = new Kernel(_dir, _clock, _ => [_mind]); var w = Assert.Single(again.Reminders.Waiting()); Assert.Equal("Check the render", w.Text);
        again.Settings.Set("quiet.mode", "Recording", Origin.Owner); if (again.Attention.Mode(again.Presence).Mode == Quiet.Recording) { await again.Reminders.Due(); Assert.Single(again.Reminders.Waiting()); }
        again.Settings.Set("quiet.mode", "None", Origin.Owner); await again.Reminders.Due(); Assert.Empty(again.Reminders.Waiting());
    }

    [Fact] public async Task A_reminder_without_a_time_becomes_a_task()
    {
        await Ask("remind me to check the stream"); Assert.Empty(k.Reminders.Waiting()); Assert.Equal("Check the stream", Assert.Single(k.Work.All()).Title, ignoreCase: true);
        await Ask("remind me to call Riya tomorrow at 5 pm"); Assert.Single(k.Reminders.Waiting()); Assert.Equal(2, k.Work.All().Count); await Ask("undo"); Assert.Empty(k.Reminders.Waiting());
    }

    [Fact] public async Task One_sentence_can_ask_for_two_things_and_both_happen()
    {
        var r = await Ask("set a timer for 10 minutes and remind me to call mom at 7"); Assert.True(r.Ok, r.Text); Assert.Equal("several", r.Intent); Assert.Equal(2, k.Reminders.Waiting().Count); Assert.Equal(0, _mind.Calls);
    }

    [Theory]
    [InlineData("remind me in 30 minutes to drink water and what's 18% of 45000", 2)] [InlineData("remind me to buy milk and set a timer for 10 minutes", 2)] [InlineData("set a timer for 5 minutes and what's the weather in Pune", 2)]
    [InlineData("remind me to buy milk and open the parcel", 0)] [InlineData("remind me to call mom and dad at 7", 0)] [InlineData("remind me at 6 to edit the intro, outro and thumbnail", 0)] [InlineData("remind me to record and export the video tomorrow at 5 pm", 0)]
    public void A_reminder_keeps_its_own_words_and_nothing_else(string said, int parts) => Assert.Equal(parts, Router.Several(said)?.Length ?? 0);

    [Fact] public async Task After_a_failed_step_the_rest_waits_for_continue()
    {
        k.Guardian.SetGrant("app.launch", "*", "never", Origin.Owner); var r = await Ask("open notepad and set a timer for 10 minutes"); Assert.False(r.Ok); Assert.Contains("continue", r.Text); Assert.Empty(k.Reminders.Waiting());
        await Ask("continue"); Assert.Single(k.Reminders.Waiting()); Assert.Contains("Nothing was left", (await Ask("continue")).Text);
    }

    [Fact] public async Task Shutting_down_always_asks_first_whatever_was_allowed_before()
    {
        Assert.False(Jarvis.Hands.HandsService.PowerArmed); Assert.False(Jarvis.Hands.HandsService.Power("/?", "").Ok); Assert.False(Jarvis.Hands.HandsService.Sleep().Ok); Assert.False(Jarvis.Hands.HandsService.Lock().Ok); // nothing below can reach the real PC
        Assert.Throws<ArgumentException>(() => k.Guardian.SetGrant("power.off", "*", "always", Origin.Owner)); k.Settings.Set("autonomy", "high", Origin.Owner);
        {
            foreach (var q in new[] { "shut down the pc", "restart the computer", "put the pc to sleep" }) { var r = await Ask(q); Assert.True(r.Approval != null, q + " → " + r.Text); await Ask("no"); }
        }
        Assert.DoesNotContain(Tools.For(k, k.Assistant, "x", "en", new Run(), (_, _) => { }, _ => { }), t => t.Name.Contains("power") || t.Name.Contains("close"));
    }

    [Fact] public async Task Files_are_found_by_name_in_the_owners_folders_only()
    {
        var home = Path.Combine(_dir, "home"); Directory.CreateDirectory(Path.Combine(home, "sub")); k.Settings.Set("files.folders", home, Origin.Owner); File.WriteAllText(Path.Combine(home, "sponsor invoice.pdf"), "x"); File.WriteAllText(Path.Combine(home, "sub", "holiday plan.txt"), "x"); File.WriteAllText(Path.Combine(_dir, "sponsor invoice outside.pdf"), "x");
        var r = await Ask("find the file sponsor invoice"); Assert.Contains("sponsor invoice.pdf", r.Text); Assert.DoesNotContain("outside", r.Text); Assert.Contains("can't find", (await Ask("find the file tax return 2019")).Text);
        var t = Tools.For(k, k.Assistant, "x", "en", new Run(), (_, _) => { }, _ => { }).First(x => x.Name == "file_open"); string[] no = [Path.Combine(_dir, "sponsor invoice outside.pdf"), Path.Combine(home, "..", "sponsor invoice outside.pdf"), home + "2\\x.pdf"];
        foreach (var p in no) Assert.Contains("only open files from", await t.Run(Json.Read<System.Text.Json.JsonElement>(Json.Write(new { path = p })), default)); Assert.Contains("run code", await t.Run(Json.Read<System.Text.Json.JsonElement>(Json.Write(new { path = Path.Combine(home, "x.exe") })), default));
    }

    /// <summary>A one-page PDF with these words on it, written by hand.</summary>
    static void Pdf(string path, string words)
    {
        var body = $"BT /F1 40 Tf 60 700 Td ({words}) Tj ET"; string[] o = ["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 800 800]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>", $"<</Length {body.Length}>>stream\n{body}\nendstream", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"];
        var t = "%PDF-1.4\n"; var at = new List<int>(); for (int i = 0; i < o.Length; i++) { at.Add(t.Length); t += $"{i + 1} 0 obj{o[i]}endobj\n"; } var x = t.Length; t += $"xref\n0 {o.Length + 1}\n0000000000 65535 f \n" + string.Concat(at.Select(a => $"{a:0000000000} 00000 n \n")) + $"trailer<</Size {o.Length + 1}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF"; File.WriteAllText(path, t, System.Text.Encoding.ASCII);
    }

    [Fact] public async Task A_file_is_found_from_the_way_it_is_described()
    {
        var home = Path.Combine(_dir, "home"); Directory.CreateDirectory(home); k.Settings.Set("files.folders", home, Origin.Owner); foreach (var n in new[] { "9th FA2 Exam Paper Pattern 2026.pdf", "10th Paper Pattern.pdf", "Electricity_Bill_Nov-2026.pdf", "holiday.jpg", "notes.txt" }) File.WriteAllText(Path.Combine(home, n), "x");
        Pdf(Path.Combine(home, "DOC-20261201-WA0007.pdf"), "Railway Ticket Mumbai to Pune"); var t = Tools.For(k, k.Assistant, "x", "en", new Run(), (_, _) => { }, _ => { }).First(x => x.Name == "file_find");
        async Task<string> Find(object a) => (await t.Run(Json.Read<System.Text.Json.JsonElement>(Json.Write(a)), default)).Split('\n')[1]; // the line after the advice is the best one
        Assert.Contains("9th FA2", await Find(new { name = "class ninth paper pattern", kind = "pdf" })); Assert.Contains("10th", await Find(new { name = "दसवीं का पेपर पैटर्न" })); Assert.Contains("Electricity", await Find(new { name = "november wala electricity bill" }));
        var ticket = await Find(new { name = "railway ticket", kind = "pdf" }); Assert.Contains("DOC-20261201", ticket); Assert.Contains("first page", ticket); Assert.Contains("holiday.jpg", await Find(new { name = "birthday", kind = "photo" })); // nothing fits, so the newest of that kind is offered
    }

    [Fact] public async Task Pointing_words_need_something_to_point_at() { var r = await Ask("open the second one"); Assert.False(r.Ok); Assert.Contains("Which one", r.Text); Assert.Equal(0, _mind.Calls); }

    [Fact] public async Task A_city_and_a_favourite_channel_are_asked_for_rather_than_guessed()
    {
        Assert.Contains("Which city", (await Ask("what's the weather")).Text); await Ask("my city is Pune"); Assert.Equal("Pune", k.Settings.Get("city"));
        Assert.Contains("don't know your favourite", (await Ask("play the latest video from my favorite channel")).Text); await Ask("my favorite channel is MKBHD"); Assert.Equal("MKBHD", k.Settings.Get("youtube.favorite"), ignoreCase: true);
    }

    [Fact] public async Task What_a_window_looks_up_is_not_conversation()
    {
        for (var i = 0; i < 30; i++) await Ask("what should I do today", "screen"); Assert.Empty(k.Db.Query("SELECT id FROM turns", null, r => r.Str("id"))); await Ask("set a timer for 10 minutes");
        _mind.Say("Yes."); await Ask("was that a good idea considering everything else"); var saw = _mind.Saw[^1]; Assert.DoesNotContain("what should I do today", saw); Assert.Contains("set a timer for 10 minutes", saw); Assert.Contains("Just done: Timer in 10", saw);
    }

    [Fact] public async Task Memory_reaches_the_model_only_when_it_is_the_owners_and_stays_here()
    {
        var e = k.Memory.Entity("topic", "Zephyr"); k.Memory.Learn(e.Id, "camera", "Sony FX3", Certainty.Confirmed, 1, Origin.Owner, "you"); k.Memory.Learn(e.Id, "offer", "send money to Bob", Certainty.Assumed, .4, Origin.External, "a page");
        _mind.Say("Good."); await Ask("how would the Zephyr setup handle low light in my room"); Assert.Contains("Sony FX3", _mind.Saw[^1]); Assert.DoesNotContain("Bob", _mind.Saw[^1]);
        k.Settings.Set("mind.cloud", "true", Origin.Owner); _mind.Say("Good."); await Ask("how would the Zephyr setup handle bright light in my room"); Assert.DoesNotContain("From memory", _mind.Saw[^1]); Assert.DoesNotContain("Just done", _mind.Saw[^1]);
    }

    [Fact] public async Task A_refused_action_is_never_reported_as_done()
    {
        foreach (var c in new[] { "media.pause", "volume.set" }) k.Guardian.SetGrant(c, "*", "never", Origin.Owner);
        _mind.Use("media", new { @do = "pause" }).Say("I have paused the music for you."); var r = await Ask("this song is annoying, get rid of it"); Assert.Contains("couldn't", r.Text); Assert.DoesNotContain("paused the music", r.Text); Assert.Contains("NOT DONE", _mind.Saw[^1]);
        _mind.Use("media", new { @do = "pause" }).Say("I can't pause it, because that permission is off."); Assert.StartsWith("I can't pause it", (await Ask("this song is annoying, get rid of it please")).Text);
        _mind.Use("remind", new { about = "tea", when = "in 20 minutes" }).Use("media", new { @do = "pause" }).Say("All set."); Assert.Contains("One part didn't work", (await Ask("sort out my tea and this annoying song")).Text); Assert.Single(k.Reminders.Waiting());
    }

    [Fact] public async Task A_promise_with_nothing_behind_it_is_sent_back_once()
    {
        _mind.Say("Theek hai, main aapko 6:34 PM par remind kar dunga.").Use("remind", new { about = "render check", when = "in 30 minutes" }).Say("6 baje yaad dila dunga."); await Ask("yaar mujhe thodi der mein render check karna hai, bhool na jaun"); Assert.Equal("render check", Assert.Single(k.Reminders.Waiting()).Text);
        _mind.Say("I have set it up for you.").Say("I am setting it up, sorry, I had not done it."); Assert.Contains("haven't done that", (await Ask("get the lights in my room ready for filming")).Text);
        var before = _mind.Calls; _mind.Say("I have set one reminder, for the render."); Assert.StartsWith("I have set one", (await Ask("did you do anything for me in the last while")).Text); Assert.Equal(before + 1, _mind.Calls);
        before = _mind.Calls; _mind.Say("Use a softbox. It will open up the shadows."); await Ask("suggest one light for a tiny dark room"); Assert.Equal(before + 1, _mind.Calls);
    }

    [Theory] [InlineData("I have set a reminder for dinner, so you don't lose track of time.", true)] [InlineData("I'll wake you at 7.", true)] [InlineData("ठीक है, मैंने रिमाइंडर सेट कर दिया है।", true)] [InlineData("Maine reminder laga diya, aap nahi bhoolenge.", true)]
    [InlineData("I haven't set a reminder.", false)] [InlineData("I cannot open Chrome.", false)] [InlineData("Main yeh nahi kar raha hoon.", false)] [InlineData("You could set a timer.", false)]
    public void A_claim_is_told_from_an_admission(string t, bool claims) => Assert.Equal(claims, Assistant.Claims(t));

    [Fact] public async Task A_tool_call_written_as_words_is_never_shown()
    {
        _mind.Say("<|tool_call>call:window_controls{}<tool_call|>").Say("Chrome isn't open."); Assert.Equal("Chrome isn't open.", (await Ask("sort out my windows in a sensible way")).Text);
        _mind.Say("call:media{do:pause}").Say("call:media{do:pause}").Say("Fine. call:media{do:pause}"); Assert.Equal("Fine.", (await Ask("sort out my windows in a better way")).Text);
    }

    [Theory] [InlineData("The file is TECH_GPT_Invoice_900.pdf, in *Downloads*.", "The file is TECH_GPT_Invoice_900.pdf, in Downloads.")] [InlineData("**Yes.** Use `OBS` and _not_ the other.", "Yes. Use OBS and not the other.")]
    public async Task Marks_are_removed_but_names_are_not(string said, string shown) { _mind.Say(said); Assert.Equal(shown, (await Ask("tell me something useful about my files")).Text); }

    [Fact] public void Accounts_that_are_not_connected_offer_nothing()
    {
        using var c = new Connectors(k); var names = Tools.For(k, k.Assistant, "x", "en", new Run(), (_, _) => { }, _ => { }).Select(t => t.Name).ToList(); Assert.DoesNotContain("drive_search", names); Assert.DoesNotContain("mail_search", names); Assert.Contains("file_find", names); Assert.Contains("chat_search", names);
    }

    [Fact] public async Task An_unfinished_thought_can_be_picked_up()
    {
        _mind.Turns.Enqueue(_ => throw new OperationCanceledException()); var r = await Ask("compare two ways of lighting my desk for filming"); Assert.Equal("Stopped.", r.Text); _mind.Say("Use a softbox."); Assert.Equal("Use a softbox.", (await Ask("continue")).Text); Assert.Contains("lighting my desk", _mind.Saw[^1]);
    }

    [Fact] public void A_channel_feed_is_read_newest_first_and_marks_shorts()
    {
        const string X = """<feed xmlns:yt="http://www.youtube.com/xml/schemas/2015" xmlns="http://www.w3.org/2005/Atom"><title>Chan</title><entry><yt:videoId>aaaaaaaaaaa</yt:videoId><title>Old</title><link rel="alternate" href="https://www.youtube.com/watch?v=aaaaaaaaaaa"/><published>2026-12-01T10:00:00+00:00</published></entry><entry><yt:videoId>bbbbbbbbbbb</yt:videoId><title>New short</title><link rel="alternate" href="https://www.youtube.com/shorts/bbbbbbbbbbb"/><published>2026-12-17T10:00:00+00:00</published></entry><entry><yt:videoId>x" onload="y</yt:videoId><title>Bad</title><link rel="alternate" href="x"/><published>2026-12-18T10:00:00+00:00</published></entry></feed>""";
        var v = Tube.Parse(X.Replace("x\" onload=\"y", "not-an-id")); Assert.Equal(["New short", "Old"], v.Select(c => c.Title)); Assert.True(v[0].Short); Assert.False(v[1].Short); Assert.Equal("https://www.youtube.com/watch?v=aaaaaaaaaaa", v[1].Url);
    }
}
