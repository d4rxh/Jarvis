using System.Collections.Concurrent;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Core.Store;
using Jarvis.Hands;
using Jarvis.Service;

namespace Jarvis.Tests;

/// <summary>What may be pressed on whose word, what a description fits, and the owner's Sharingan switch. Nothing here touches a real window.</summary>
public class SightTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-sight-" + Guid.NewGuid().ToString("n")); readonly Scripted _mind = new("local"); readonly Kernel k;
    public SightTests() => k = new(_dir, null, _ => [_mind]);
    public void Dispose() { k.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Theory]
    [InlineData("Shining on mode on.", true)] // the next two are exactly how the owner was heard on 18 December 2026
    [InlineData("इताची का शारिंगन, मांगेक्यो शारिंगन मोड ऑन।", true)]
    [InlineData("Jarvis, turn on your Mangekyou Sharingan", true)]
    [InlineData("Mangekyou Sharingan mode on", true)]
    [InlineData("mangekyo sharingan", true)]
    [InlineData("Sharingan", true)] [InlineData("deep focus on", true)] [InlineData("turn off deep focus", false)] [InlineData("deep focus mode off", false)] [InlineData("I need deep focus music", null)]
    [InlineData("activate sharingan", true)]
    [InlineData("sharingan mode on karo", true)]
    [InlineData("apna mangekyu sharingan chalu kar", true)]
    [InlineData("मांगेक्यू शारिंगान मोड ऑन कर", true)]
    [InlineData("मांगे क्यों शारिंगन मोड ऑन", true)]
    [InlineData("शारिंगन ऑन करो", true)]
    [InlineData("sharingan off", false)]
    [InlineData("turn off the Mangekyou Sharingan", false)]
    [InlineData("sharingan mode band karo", false)]
    [InlineData("शारिंगन बंद करो", false)]
    [InlineData("मांगेक्यो शारिंगन मोड ऑफ", false)]
    [InlineData("what is the sharingan", null)]
    [InlineData("play a video about the sharingan", null)]
    [InlineData("the sun is shining on the desk", null)]
    [InlineData("turn on sharing mode", null)]
    [InlineData("share the screen", null)]
    [InlineData("turn on quiet mode", null)]
    [InlineData("remind me to draw the mangekyou sharingan tomorrow", null)]
    public void The_Sharingan_switch_is_heard_however_it_is_spelt(string said, bool? on) { Assert.Equal(on, Sharingan.Asked(Router.Strip(said))); if (on != null) Assert.Equal("sharingan", Router.Read(said)?.Name); }

    [Fact] public async Task The_Sharingan_stays_on_until_it_is_switched_off_and_no_model_is_asked()
    {
        var r = await k.Assistant.Ask("mangekyou sharingan mode on", "cli", false); Assert.True(r.Ok); Assert.Equal("sharingan", r.Intent); Assert.True(k.Assistant.Mangekyo);
        await k.Assistant.Ask("sharingan off", "cli", false); Assert.False(k.Assistant.Mangekyo); Assert.Equal(0, _mind.Calls);
    }

    [Theory]
    [InlineData("the skydiving video", "OPEN Skydive | We jumped from 15,000 ft", .68)]
    [InlineData("skydive wala video", "OPEN Skydive | We jumped from 15,000 ft", .68)]
    [InlineData("स्काईडाइव वाला वीडियो", "OPEN Skydive | We jumped from 15,000 ft", .68)]
    [InlineData("स्काईडाइविंग", "Skydiving in Dubai, first time ever", .68)]
    [InlineData("iphone battery test", "iPhone 18 Pro: the battery test nobody asked for", .9)]
    [InlineData("subscribe", "Subscribe to TechNews", .68)]
    public void A_loose_description_fits_the_right_title(string said, string title, double least) => Assert.True(Onscreen.Fits(said, title) >= least, Onscreen.Fits(said, title).ToString());

    [Theory]
    [InlineData("the skydiving video", "Cooking a biryani for 50 people")]
    [InlineData("the skydiving video", "Sky sports highlights")]
    [InlineData("स्काईडाइव वाला वीडियो", "Skincare routine for winter")]
    public void And_does_not_fit_the_wrong_one(string said, string title) => Assert.True(Onscreen.Fits(said, title) < .68, Onscreen.Fits(said, title).ToString());

    [Theory]
    [InlineData("open the last PDF in WhatsApp", Quiet.None, false, true)] [InlineData("what does WhatsApp say", Quiet.None, false, true)] [InlineData("व्हाट्सएप में ये पीडीएफ खोलो", Quiet.None, false, true)]
    [InlineData("summarise this page", Quiet.None, false, false)] [InlineData("what does WhatsApp say", Quiet.None, true, false)] [InlineData("don't open WhatsApp", Quiet.None, false, false)]
    [InlineData("open the last PDF in WhatsApp", Quiet.Recording, false, false)] [InlineData("open the last PDF in WhatsApp", Quiet.Privacy, false, false)] [InlineData("open the last PDF in WhatsApp", Quiet.Meeting, false, false)]
    public void A_minimised_app_comes_up_only_on_the_owners_word(string said, Quiet mode, bool foreign, bool may) => Assert.Equal(may, Onscreen.MayRaise(said, "WhatsApp", mode, foreign));

    [Fact] public async Task An_app_that_does_not_answer_is_given_up_after_a_moment()
    {
        using var never = new ManualResetEventSlim(); var w = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await HandsService.Within<string>(() => { never.Wait(8000); return []; }, 200, default)); Assert.True(w.ElapsedMilliseconds < 4000, $"{w.ElapsedMilliseconds} ms"); never.Set(); await Task.Delay(100);
        Assert.Equal(new List<string> { "a" }, await HandsService.Within(() => new List<string> { "a" }, 4000, default));
    }

    [Fact] public void Two_equal_answers_are_a_question_and_the_best_one_wins()
    {
        Target T(string n, int y) => new(n, "link", 100, y, 300, 40, 1, "uia"); var (t, o) = HandsService.Choose("skydive", [T("OPEN Skydive today", 10), T("Cooking", 200), T("OPEN Skydive today", 400)]); Assert.Null(t); Assert.Equal(2, o.Count);
        (t, o) = HandsService.Choose("open skydive dubai", [T("OPEN Skydive today", 10), T("Skydive Dubai open day", 200)]); Assert.Equal(200, t!.Y);
    }

    [Theory]
    [InlineData("Buy now", "button", true)] [InlineData("Subscribe now", "button", true)] [InlineData("Post", "button", true)] [InlineData("Place order", "button", true)] [InlineData("Delete", "menu item", true)] [InlineData("हटाएं", "button", true)] [InlineData("Accept all", "button", true)] [InlineData("Log out", "link", true)]
    [InlineData("OPEN Skydive | We jumped from 15,000 ft", "link", false)] [InlineData("Don't buy this phone before you watch this", "link", false)] [InlineData("Home", "link", false)] [InlineData("Play", "button", false)] [InlineData("Display settings", "button", false)]
    public void Weighty_buttons_are_recognised(string label, string kind, bool risky) => Assert.Equal(risky, Onscreen.Risky(label, kind));

    [Theory]
    [InlineData("open the skydiving video", "pick", "q", "skydiving")]
    [InlineData("play the skydiving video", "pick", "q", "skydiving")]
    [InlineData("ओपन स्काईडाइव वाला वीडियो प्ले कर", "pick", "q", "स्काईडाइव")] // the owner's own words
    [InlineData("skydive wala video chala do", "pick", "q", "skydive")]
    [InlineData("click on the second video", "click", "label", "second video")]
    [InlineData("skydive wale video pe click karo", "click", "label", "skydive wale video")]
    [InlineData("स्काईडाइव वाले वीडियो पर क्लिक करो", "click", "label", "स्काईडाइव वाले वीडियो")]
    [InlineData("scroll", "scroll", null, null)]
    [InlineData("scroll karo", "scroll", null, null)]
    [InlineData("स्क्रॉल कर", "scroll", null, null)]
    [InlineData("neeche scroll karo", "scroll", "dir", "neeche")]
    [InlineData("थोड़ा नीचे स्क्रॉल करो", "scroll", "dir", "नीचे")]
    [InlineData("scroll down until you see the comments", "scroll", "until", "comments")]
    [InlineData("keep scrolling", "scroll", "keep", "scrolling")]
    [InlineData("खुद से स्क्रॉल करते रहो", "scroll", "keep", "स्क्रॉल")]
    [InlineData("what do you see", "look", null, null)]
    [InlineData("meri screen dekho", "look", null, null)]
    [InlineData("बंद हो जा", "rest", null, null)]
    [InlineData("stop scrolling", "stop", null, null)]
    [InlineData("play the latest video from MKBHD", "youtube", "channel", "MKBHD")]
    [InlineData("pause the video", "media.pause", null, null)]
    public void What_is_said_about_the_screen_is_understood(string said, string name, string? slot, string? value) { var i = Router.Read(said); Assert.Equal(name, i?.Name); if (slot != null) Assert.Equal(value!.Normalize(), i![slot]); }

    [Fact] public void The_owners_own_words_are_enough_and_never_more_than_the_owner_set()
    {
        Decision D(bool named, bool tainted = true, string cap = "input.act") => k.Guardian.Evaluate(new(cap, new { app = "Google Chrome", press = "OPEN Skydive" }, Origin.Model, "spoken", "Press", tainted, named));
        Assert.Equal(Verdict.Allow, D(true).Verdict); Assert.Equal(Verdict.Ask, D(false).Verdict); Assert.Equal(Verdict.Allow, D(true, cap: "window.close").Verdict); Assert.Equal(Verdict.Ask, D(false, cap: "window.close").Verdict); Assert.Equal(Verdict.Ask, D(true, cap: "mail.send").Verdict); Assert.Equal(Verdict.Allow, D(false, cap: "view.scroll").Verdict);
        k.Guardian.SetGrant("input.act", "google chrome", "never", Origin.Owner); Assert.Equal(Verdict.Deny, D(true).Verdict); k.Guardian.EmergencyStop("test"); Assert.Equal(Verdict.Deny, D(true, cap: "view.scroll").Verdict);
    }

    [Fact] public void Asking_for_a_press_is_told_apart_from_talking()
    {
        Assert.True(Onscreen.Wanted("open the skydive one")); Assert.True(Onscreen.Wanted("स्काईडाइव वाला वीडियो चला दो")); Assert.False(Onscreen.Wanted("summarise the newest mail for me")); Assert.False(Onscreen.Wanted("thanks, that was nice")); Assert.False(Onscreen.Wanted("don't open anything"));
    }

    [Theory] // the owner's own words from 18 December, where JARVIS asked instead of doing it
    [InlineData("PDF पर व्यू पे दबा", "View", "button", true)] [InlineData("click on View", "View", "button", true)] [InlineData("उस चैट को खोल दे", "+91 98765 43210", "item", true)] [InlineData("accept all पे क्लिक कर", "Accept all", "button", true)]
    [InlineData("इसको खोल", "Accept all", "button", false)] [InlineData("send कर दे", "Send", "button", false)] [InlineData("click on buy now", "Buy now", "button", false)] [InlineData("delete पे क्लिक कर", "Delete", "menu item", false)] [InlineData("that was nice", "View", "button", false)]
    public void An_order_is_done_without_asking_unless_it_cannot_be_taken_back(string said, string label, string kind, bool done) => Assert.Equal(done, Onscreen.Ordered(said, label, kind));

    [Theory] [InlineData("अनुमति है", "approve")] [InlineData("मेरी सहमति है", "approve")] [InlineData("मैंने कहा अनुमति है", "approve")] [InlineData("chrome off kar de", "window")] [InlineData("क्रोम ऑफ कर दे", "window")] [InlineData("क्रोम बंद कर दे", "window")]
    public void Yes_and_close_are_understood_the_way_the_owner_says_them(string said, string want) => Assert.Equal(want, Router.Read(said)?.Name);

    [Fact] public void Words_still_count_just_after_the_turn_ends()
    {
        var r = new Run { Words = "open the PDF" }; r.Turn(); Assert.Equal("", r.Words); Assert.Contains("open the PDF", r.Recent); r.Words = "thanks"; Assert.Contains("open the PDF", r.Recent);
    }

    [Theory]
    [InlineData("class ninth paper pattern", "9th FA2 Exam Paper Pattern 2026", true)] [InlineData("नाइंथ क्लास की पेपर पैटर्न वाली पीडीएफ", "9th FA2 Exam Paper Pattern 2026", true)] [InlineData("class 10 paper pattern", "9th FA2 Exam Paper Pattern 2026", false)] [InlineData("electricity bill november", "Electricity_Bill_Nov-2026", true)]
    [InlineData("sponsor wali invoice", "INV-204 sponsor", true)] [InlineData("holiday photo", "9th FA2 Exam Paper Pattern 2026", false)] [InlineData("budget", "Budget 2026 final (3)", true)] [InlineData("मेरी रिज्यूमे वाली फाइल", "Resume_final", true)]
    public void A_file_is_known_from_a_rough_description(string said, string name, bool fits) { var s = Described.Fits(said, name); Assert.True(s >= .6 == fits, $"{s:0.00}"); }
    [Fact] public void The_kind_and_place_of_a_file_are_heard() { Assert.Contains(".pdf", Described.Kind("wo पीडीएफ खोल")!); Assert.Null(Described.Kind("budget file")); Assert.Equal("downloads", Described.Folder("डाउनलोड फोल्डर में")); Assert.Equal("downloads", Described.Folder("in my Downloads folder")); Assert.Null(Described.Folder("open budget")); }
}
