using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Mind;
using Jarvis.Core.Store;
using Jarvis.Service;
using Jarvis.Voice;
using Xunit;

namespace Jarvis.Tests;

/// <summary>The explainer window: what is taken from a page, what is refused, and that the pointer rests on what is being said.</summary>
public class ExplainerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-explain-" + Guid.NewGuid().ToString("n")); readonly FakeGemini g = new(); readonly FakeMic _mic = new(); readonly FakeSpeaker _out = new(); readonly Kernel k; readonly Conversation v;
    public ExplainerTests() { k = new(_dir, minds: _ => [new Scripted("local")]); k.Secrets.Set("gemini", "test-key"); v = new(k, _mic, _out, g.Url); k.Voice = v; }
    public void Dispose() { v.Dispose(); k.Dispose(); g.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }
    static async Task Until(Func<bool> f, string what) { for (int i = 0; i < 500; i++) { if (f()) return; await Task.Delay(10); } Assert.Fail("Never happened: " + what); }

    // A made-up product family, shaped like a real article.
    const string Family = """
        <p>The Zed 50 series is a family of made-up cards that replaced the Zed 40 series in the imaginary year of testing.</p>
        <h2 id="List">List of cards</h2>
        <table class="wikitable"><tr><th colspan="2">Zed</th><th>5060</th><th>5060 Ti</th><th>5070</th></tr><tr><th colspan="2">Release date</th><td>19 May 2025</td><td>16 Apr 2025</td><td>5 Mar 2025</td></tr><tr><th colspan="2">Die size</th><td colspan="2">181&#160;mm<sup>2</sup></td><td>263&#160;mm<sup>2</sup></td></tr>
        <tr><th rowspan="2">Memory</th><th>Size</th><td>8&#160;GB</td><td>16 GB</td><td>12 GB</td></tr><tr><th>Pro-<br />cessing</th><td>28</td><td>28</td><td>28</td></tr><tr><th colspan="2">Power</th><td>145 W<sup class="reference">[3]</sup></td><td>180 W</td><td>250 W</td></tr><tr><th colspan="2">Price</th><td>N/A</td><td>379</td><td>549</td></tr></table>
        <h2>Reception</h2><h3>Zed 5060 Ti</h3><p>The Zed 5060 Ti was praised for a great deal of memory, which has nothing to do with the smaller card.</p><h3>Zed 5060</h3><p>Reviewers called the Zed 5060 a fair choice for small screens, though several wished it had more memory.</p>
        <h2>References</h2><p>Nothing here should ever be shown as if it were a fact about the cards themselves.</p>
        """;

    [Fact] public void Only_what_the_page_says_about_that_one_member_is_taken()
    {
        var f = Topic.Build("zed 5060", "Zed 50 series", Family)!; var all = string.Join("\n", f.Guide.Tabs.SelectMany(t => t.Cards).Select(c => c.Label + "|" + c.Text));
        Assert.Contains("Release date|19 May 2025", all); Assert.Contains("Die size|181 mm²", all); Assert.Contains("Memory: Size|8 GB", all); Assert.Contains("Memory: Processing|28", all); Assert.Contains("Power|145 W", all); Assert.Contains("fair choice", all); Assert.Equal("Part of Zed 50 series", f.Guide.Line);
        Assert.DoesNotContain("16 Apr", all); Assert.DoesNotContain("great deal of memory", all); Assert.DoesNotContain("N/A", all); Assert.DoesNotContain("Nothing here", all); Assert.DoesNotContain("[3]", all);
    }

    [Fact] public void A_whole_article_becomes_an_overview_and_its_own_chapters()
    {
        var f = Topic.Build("tower", "Tower", """<table class="infobox"><tr><th>Height</th><td>73 m</td></tr><tr><th>Website</th><td>example.org</td></tr></table><p>The Tower (pronounced (oddly) so) is a tall building that stands beside a river in a city.</p><h2>History</h2><p>It was finished after many years of work by a very large number of people.</p><h2>See also</h2><p>Some other towers that are similar to this one in several ways.</p>""")!;
        Assert.Equal(["Overview", "History"], f.Guide.Tabs.Select(t => t.Name)); Assert.Equal("The Tower is a tall building that stands beside a river in a city.", f.Guide.Tabs[0].Cards[0].Text); Assert.Equal(new GuideCard("Height", "73 m"), f.Guide.Tabs[0].Cards[1]); Assert.Equal(2, f.Guide.Tabs[0].Cards.Length);
    }

    static readonly Guide Small = new("Tower", null, [], [new("Overview", [new("Height", "73 m"), new("Built", "1653")]), new("History", [new("", "It took many years.")])]);
    void Open() { typeof(Explainer).GetField("_g", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(k.Explainer, Small); }

    [Fact] public void Places_in_the_window_are_understood_only_while_it_is_open()
    {
        Assert.Null(k.Explainer.Wanted("next tab")); Open(); k.Explainer.Point(0, 1); Assert.Equal((1, 0), k.Explainer.Wanted("next tab")); Assert.Equal((1, 0), k.Explainer.Wanted("अगला टैब")); Assert.Equal((1, 0), k.Explainer.Wanted("open the history tab")); Assert.Equal((1, 0), k.Explainer.Wanted("continue")); Assert.Null(k.Explainer.Wanted("open chrome")); Assert.Null(k.Explainer.Wanted("close this tab"));
        k.Explainer.Closed(); Assert.Null(k.Explainer.Wanted("next tab"));
    }

    [Fact] public async Task The_live_voice_gets_one_point_at_a_time_and_the_pointer_follows_it()
    {
        var told = new List<string>(); var at = new List<(int, int)>(); System.Net.WebSockets.WebSocket? ws = null; g.Script = (w, _) => { ws = w; return Task.CompletedTask; }; await v.Listen(); await Until(() => ws != null, "connected"); Open();
        int Tells() { lock (g.Got) return g.Got.Count(m => m.TryGetProperty("realtimeInput", out var r) && r.TryGetProperty("text", out _)); } string Last() { lock (g.Got) return g.Got.Last(m => m.TryGetProperty("realtimeInput", out var r) && r.TryGetProperty("text", out _)).GetProperty("realtimeInput").Str("text")!; }
        await v.Tour((0, 0), "en"); foreach (var (n, want, place) in new[] { (1, "73 m", (0, 0)), (2, "1653", (0, 1)), (3, "many years", (1, 0)) })
        {
            await Until(() => Tells() == n, $"point {n} is given"); Assert.Contains(want, Last()); await Task.Delay(60); Assert.Equal(n, Tells()); // the next waits for this one
            await FakeGemini.Send(ws!, FakeGemini.Sound()); await Until(() => k.Explainer.At == place, $"the pointer is on {place}"); await FakeGemini.Send(ws!, new { serverContent = new { turnComplete = true } });
        }
        _out.Finish(); await Task.Delay(100); Assert.Equal(3, Tells());
    }

    [Fact] public async Task Speaking_over_the_tour_pauses_it_where_it_stands()
    {
        System.Net.WebSockets.WebSocket? ws = null; g.Script = (w, _) => { ws = w; return Task.CompletedTask; }; await v.Listen(); await Until(() => ws != null, "connected"); Open(); await v.Tour((0, 0), "en");
        int Tells() { lock (g.Got) return g.Got.Count(m => m.TryGetProperty("realtimeInput", out var r) && r.TryGetProperty("text", out _)); } await Until(() => Tells() == 1, "first point"); await FakeGemini.Send(ws!, FakeGemini.Sound()); await Until(() => k.Explainer.At == (0, 0), "pointer");
        await FakeGemini.Send(ws!, new { serverContent = new { inputTranscription = new { text = "wait, how tall?" } } }); await Task.Delay(150); await FakeGemini.Send(ws!, new { serverContent = new { turnComplete = true } }); await Task.Delay(250); Assert.Equal(1, Tells()); Assert.Equal((0, 1), k.Explainer.Wanted("continue"));
    }

    [Fact] public void The_first_look_shows_the_open_tab_in_plain_parts()
    {
        var p = (Small with { Tab = 0 }).Plain(); Assert.Equal("Tower", Assert.IsType<Headline>(p[0]).Text); Assert.Equal(["73 m", "1653"], p.OfType<Facts>().Single().Items.Select(i => i.Value)); Assert.Equal("It took many years.", (Small with { Tab = 1 }).Plain().OfType<Notice>().Single().Text);
        Assert.IsType<Guide>(Json.Read<Scene>(Json.Write(new Scene("knowledge", [Small]))).Parts.Single()); // the old screen can read it at all
    }

    [Fact] public void A_guide_may_only_show_pictures_from_the_media_folder() => Assert.Throws<ArgumentException>(() => new Scene("knowledge", [Small with { Pictures = [new(@"C:\Windows\win.ini", "x", "y")] }]).Checked(Path.Combine(_dir, "media")));
}
