using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;
using Jarvis.Service;

namespace Jarvis.Tests;

/// <summary>Answers like Google and GitHub do, so the client can be tested without an account. It proves JARVIS's side only.</summary>
sealed class FakeGoogle : IDisposable
{
    readonly HttpListener _l = new(); public readonly string Url; public readonly List<(string Method, string Path, string Body, string? Auth)> Got = []; public readonly Dictionary<string, object> Mail = []; public object Events = new { items = Array.Empty<object>() };
    public int? Fail; public string FailWith = "{}"; public string Scopes = string.Join(' ', GoogleAccount.Mail, GoogleAccount.Cal, GoogleAccount.DriveMeta, GoogleAccount.OwnFiles, GoogleAccount.Tube); public bool Expired;
    public FakeGoogle() { var p = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); p.Start(); var port = ((IPEndPoint)p.LocalEndpoint).Port; p.Stop(); Url = $"http://localhost:{port}"; _l.Prefixes.Add(Url + "/"); _l.Start(); _ = Task.Run(Run); }
    public int Count(string path) { lock (Got) return Got.Count(g => g.Path.Contains(path)); }
    public static object Letter(string from, string subject, string text, DateTimeOffset at, string thread = "t1") => new { threadId = thread, internalDate = at.ToUnixTimeMilliseconds().ToString(), payload = new { mimeType = "multipart/alternative", headers = new[] { new { name = "From", value = from }, new { name = "To", value = "me@example.com" }, new { name = "Subject", value = subject }, new { name = "Message-ID", value = "<m1@x>" } }, parts = new[] { new { mimeType = "text/plain", body = new { data = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).Replace('+', '-').Replace('/', '_').TrimEnd('=') } } } } };
    async Task Run()
    {
        while (_l.IsListening)
        {
            HttpListenerContext c; try { c = await _l.GetContextAsync(); } catch { return; }
            var body = await new StreamReader(c.Request.InputStream).ReadToEndAsync(); var path = c.Request.Url!.PathAndQuery; lock (Got) Got.Add((c.Request.HttpMethod, path, body, c.Request.Headers["Authorization"])); object? o = null; var code = 200; var abs = c.Request.Url.AbsolutePath;
            if (abs == "/token") { if (Expired) { code = 400; o = new { error = "invalid_grant", error_description = "Token has been expired or revoked." }; } else o = body.Contains("authorization_code") ? new { access_token = "at", expires_in = 3600, refresh_token = "rt", scope = Scopes } : new { access_token = "at", expires_in = 3600 }; }
            else if (Fail is { } f) { code = f; var raw = Encoding.UTF8.GetBytes(FailWith); c.Response.StatusCode = code; c.Response.OutputStream.Write(raw); c.Response.Close(); continue; }
            else if (abs.EndsWith("/profile")) o = new { emailAddress = "me@example.com" };
            else if (abs.EndsWith("/drafts")) o = new { id = "d1" };
            else if (abs.EndsWith("/messages")) o = new { messages = Mail.Keys.Reverse().Select(i => new { id = i }) };
            else if (Regex.Match(abs, "/messages/(.+)") is { Success: true } m) o = Mail[m.Groups[1].Value];
            else if (abs.Contains("/calendars/")) o = Events;
            else if (abs.EndsWith("/drive/v3/files")) o = new { files = new[] { new { id = "f", name = "Script draft", modifiedTime = "2026-12-17T10:00:00Z", webViewLink = "https://docs.google.com/x" } } };
            else if (abs.EndsWith("/channels")) o = new { items = new[] { new { snippet = new { title = "Test Channel" }, statistics = new { subscriberCount = "1200", viewCount = "90000", videoCount = "40" }, contentDetails = new { relatedPlaylists = new { uploads = "UU1" } } } } };
            else if (abs.EndsWith("/playlistItems")) o = new { items = Enumerable.Range(0, 5).Select(i => new { contentDetails = new { videoId = "v" + i } }) };
            else if (abs.EndsWith("/videos")) o = new { items = Enumerable.Range(0, 5).Select(i => new { snippet = new { title = i == 0 ? "Local agents" : "Video " + i, publishedAt = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc).AddDays(-3 * i) }, statistics = new { viewCount = "500" }, status = new { privacyStatus = "public" } }) };
            else if (abs == "/v4/spreadsheets") o = new { spreadsheetId = "s1" };
            else if (abs == "/user") o = new { login = "maker" }; else if (abs == "/issues") o = new[] { new { title = "Fix build", html_url = "https://github.com/x/y/issues/1" } };
            o ??= new { }; var b = Encoding.UTF8.GetBytes(Json.Write(o)); c.Response.StatusCode = code; c.Response.OutputStream.Write(b); c.Response.Close();
        }
    }
    public void Dispose() => _l.Close();
}

public class ConnectorTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-con-" + Guid.NewGuid().ToString("n")); readonly FakeClock _clock; readonly FakeGoogle g = new(); readonly Scripted _mind = new("local"); readonly Kernel k; readonly Connectors n;
    public ConnectorTests() { var d = new DateTime(2026, 12, 18, 15, 10, 0); _clock = new(new(d, TimeZoneInfo.Local.GetUtcOffset(d))); k = new(_dir, _clock, _ => [_mind]); n = k.Connectors = new(k, g.Url, g.Url); }
    public void Dispose() { k.Dispose(); g.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }
    void SignedIn(string? scopes = null) { k.Secrets.Set("google.client", "cid"); k.Secrets.Set("google.refresh", "rt"); k.Secrets.Set("google.scopes", scopes ?? g.Scopes); }
    void Form(object o) => _mind.Say(Json.Write(o));
    static object Offer(string deadline = "2026-12-28", string quote = "by 28 December", double amount = 600, string money = "$600", string brand = "Nimbus") => new { sponsorship = true, brand, stage = "offer", deliverables = new[] { "60 second integration" }, deadline_quote = quote, deadline, amount_quote = money, amount, currency = "USD", asks_reply = true };
    const string Text = "Hi,\nNimbus would love a 60 second integration by 28 December. We can pay $600.\nThanks, Ria";

    [Fact] public async Task Nothing_claims_to_be_connected_before_a_real_request()
    {
        Assert.DoesNotContain(n.All, x => n.State(x.Id) == "connected"); await n.SyncAll(true); Assert.All(n.All, x => Assert.Equal("setup", n.State(x.Id))); Assert.Empty(g.Got);
        SignedIn(); _ = new Connectors(k, g.Url, g.Url); Assert.Equal("waiting", n.State("gmail")); Assert.DoesNotContain("\"state\":\"connected\"", Json.Write(n.Report()));
    }

    [Fact] public async Task Sign_in_uses_pkce_ignores_strangers_and_keeps_tokens_out_of_sight()
    {
        k.Secrets.Set("google.client", "cid"); string? url = null; using var h = new HttpClient(); var t = n.Google.SignIn(u => url = u, default); var q = new Uri(url!).Query; string Q(string x) => Uri.UnescapeDataString(Regex.Match(q, $@"[?&]{x}=([^&]+)").Groups[1].Value);
        Assert.Equal("S256", Q("code_challenge_method")); Assert.DoesNotContain("gmail.send", q); Assert.DoesNotContain("gmail.compose", q); Assert.StartsWith("http://127.0.0.1:", Q("redirect_uri"));
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(Q("redirect_uri") + "?code=evil&state=wrong")).StatusCode); Assert.False(t.IsCompleted); await h.GetAsync(Q("redirect_uri") + "?code=good&state=" + Uri.EscapeDataString(Q("state"))); Assert.Contains(GoogleAccount.Mail, await t);
        var sent = g.Got.First(x => x.Path == "/token").Body; Assert.Contains("code=good", sent); var verifier = Regex.Match(sent, "code_verifier=([^&]+)").Groups[1].Value; Assert.Equal(Q("code_challenge"), Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        Assert.Equal("rt", k.Secrets.Get("google.refresh")); Assert.DoesNotContain("rt", Directory.GetFiles(Path.Combine(_dir, "secrets")).Select(f => Encoding.ASCII.GetString(File.ReadAllBytes(f)))); Assert.DoesNotContain(k.Events.Recent("", 100), e => e.Payload.GetRawText().Contains("\"rt\""));
    }

    [Fact] public async Task A_sponsor_email_becomes_an_unconfirmed_record_once()
    {
        SignedIn(); g.Mail["a"] = FakeGoogle.Letter("Ria <ria@nimbus.example>", "Sponsorship", Text, _clock.Now.AddHours(-3)); Form(Offer()); await n.SyncAll(true); var d = Assert.Single(k.Work.Deals()); Assert.Equal(Certainty.Proposed, d.Certainty); Assert.Equal(28, d.Deadline!.Value.LocalDateTime.Day); Assert.Equal(600, d.Amount); Assert.Equal("USD", d.Currency); Assert.Equal("gmail:a", d.Source);
        var calls = _mind.Calls; await n.SyncAll(true); Assert.Equal(calls, _mind.Calls); Assert.Equal("connected", n.State("gmail")); Assert.Contains("Nimbus", (await k.Assistant.Ask("which sponsor needs a reply?", "cli", false)).Text);
    }

    [Theory, InlineData("2026-12-31", "by 28 December", 600, "$600"), InlineData("2026-12-28", "by 28 December", 6000, "$600"), InlineData("2026-12-25", "by Christmas", 600, "$600"), InlineData("2026-12-28", "by 28 December", 900, "$900")]
    public async Task Dates_and_sums_the_email_does_not_say_are_dropped(string day, string quote, double amount, string money)
    {
        SignedIn(); g.Mail["a"] = FakeGoogle.Letter("ria@nimbus.example", "Sponsorship", Text, _clock.Now.AddHours(-3)); Form(Offer(day, quote, amount, money)); await n.SyncAll(true); var d = Assert.Single(k.Work.Deals()); Assert.True(d.Deadline == null && day + quote != "2026-12-28by 28 December" || d.Amount == null && amount != 600);
    }

    [Fact] public async Task A_brand_that_is_not_in_the_mail_is_not_recorded() { SignedIn(); g.Mail["a"] = FakeGoogle.Letter("x@y.example", "Hi", Text, _clock.Now); Form(Offer(brand: "Acme")); await n.SyncAll(true); Assert.Empty(k.Work.Deals()); }

    [Fact] public async Task A_moved_deadline_is_noticed_and_an_answer_is_recorded()
    {
        SignedIn(); g.Mail["a"] = FakeGoogle.Letter("ria@nimbus.example", "Sponsorship", Text, _clock.Now.AddHours(-9)); g.Mail["b"] = FakeGoogle.Letter("me@example.com", "Re: Sponsorship", "Sounds good.", _clock.Now.AddHours(-8)); g.Mail["c"] = FakeGoogle.Letter("ria@nimbus.example", "Re: Sponsorship", "Nimbus needs it by 22 December now.\n\nOn Thu someone at nimbus wrote:\n> by 28 December", _clock.Now.AddHours(-1));
        Form(Offer()); Form(Offer("2026-12-22", "by 22 December", 0, "")); await n.SyncAll(true); var d = Assert.Single(k.Work.Deals()); Assert.Equal(22, d.Deadline!.Value.LocalDateTime.Day); Assert.Equal(600, d.Amount); Assert.True(d.LastOutbound < d.LastInbound); Assert.Single(k.Events.Recent("deal.deadline-changed", 10)); Assert.DoesNotContain("28 December", _mind.Saw[^1]);
    }

    [Fact] public async Task Mail_is_only_ever_read_by_the_private_model()
    {
        var cloud = new Scripted("gemini", false); using var k2 = new Kernel(_dir + "b", _clock, _ => [cloud]); k2.Secrets.Set("google.client", "c"); k2.Secrets.Set("google.refresh", "r"); k2.Secrets.Set("google.scopes", g.Scopes); var n2 = new Connectors(k2, g.Url, g.Url); g.Mail["a"] = FakeGoogle.Letter("ria@nimbus.example", "Sponsorship", Text, _clock.Now); await n2.SyncAll(true); Assert.Equal(0, cloud.Calls); Assert.Contains("waiting", Json.Write(n2.Report()));
    }

    [Fact] public async Task Meetings_are_kept_free_but_declined_and_all_day_ones_are_not()
    {
        SignedIn(); object At(int h) => new { dateTime = new DateTimeOffset(2026, 12, 18, h, 0, 0, _clock.Now.Offset).ToString("o") }; g.Events = new { items = new object[] { new { summary = "Call", start = At(16), end = At(18) }, new { summary = "No", start = At(19), end = At(20), attendees = new[] { new { self = true, responseStatus = "declined" } } }, new { summary = "Holiday", start = new { date = "2026-12-25" }, end = new { date = "2026-12-26" } } } };
        k.Work.Add("Edit", minutes: 60); await n.SyncAll(true); Assert.Single(k.Busy); Assert.True(k.Plan().On(_clock.Now.LocalDateTime.Date).All(_ => true)); Assert.Contains("Holiday", await k.MoreTools.First(t => t.Name == "calendar_read").Run(Json.Element(new { }), default));
    }

    [Fact] public async Task Expired_sign_in_is_reported_and_recovers()
    {
        SignedIn(); g.Expired = true; await n.SyncAll(true); Assert.Equal("broken", n.State("calendar")); Assert.Contains("expired", Json.Write(n.Report())); Assert.Contains(k.Issues(k.Plan()), i => i.Key == "connector:calendar"); g.Expired = false; await n.SyncAll(true); Assert.Equal("connected", n.State("calendar")); Assert.DoesNotContain(k.Issues(k.Plan()), i => i.Key.StartsWith("connector:"));
    }

    [Fact] public async Task A_rate_limit_is_respected_and_one_hiccup_is_not_an_alarm()
    {
        SignedIn(); await n.SyncAll(true); Assert.Equal("connected", n.State("drive")); g.Fail = 429; _clock.Now = _clock.Now.AddHours(3); await n.SyncAll(); Assert.Equal("connected", n.State("drive")); var c = g.Count("/drive/"); _clock.Now = _clock.Now.AddMinutes(10); await n.SyncAll(); Assert.Equal(c, g.Count("/drive/")); _clock.Now = _clock.Now.AddMinutes(25); g.Fail = null; await n.SyncAll(); Assert.True(g.Count("/drive/") > c);
    }

    [Fact] public async Task A_live_video_finishes_its_task_and_teaches_the_rhythm()
    {
        SignedIn(); k.Work.StartVideo("Local agents", _clock.Now); await n.SyncAll(true); Assert.DoesNotContain(k.Work.All(), t => t.Stage == "scheduled"); Assert.Contains(k.Memory.Search("upload rhythm"), f => f.Fact.Value.Contains("every 3 days"));
    }

    [Fact] public async Task The_sheet_is_off_until_asked_for_and_text_stays_text()
    {
        SignedIn(); await n.SyncAll(true); Assert.Equal(0, g.Count("spreadsheets")); k.Settings.Set("sheets.sponsorships", "true", Origin.Owner); k.Work.SaveDeal("=HYPERLINK(1)", "offer", [], null, null, null, Certainty.Proposed, "t"); await n.SyncAll(true); var put = g.Got.Last(x => x.Method == "PUT"); Assert.Contains("valueInputOption=RAW", put.Path); Assert.Equal("connected", n.State("sheets"));
    }

    [Fact] public async Task A_draft_cannot_smuggle_headers_and_nothing_can_send()
    {
        SignedIn(g.Scopes + " " + GoogleAccount.Compose); g.Mail["a"] = FakeGoogle.Letter("Ria <ria@nimbus.example>", "Hello\r\nBcc: thief@evil.example", "Hi", _clock.Now); var r = await k.MoreTools.First(t => t.Name == "mail_draft").Run(Json.Element(new { reply_to = "a", body = "Thanks!\nBcc: no" }), default); Assert.Contains("Nothing has been sent", r);
        var raw = Json.Read<JsonElement>(g.Got.Last(x => x.Path.EndsWith("/drafts")).Body).GetProperty("message").Str("raw")!.Replace('-', '+').Replace('_', '/'); var text = Encoding.UTF8.GetString(Convert.FromBase64String(raw.PadRight((raw.Length + 3) / 4 * 4, '='))); Assert.DoesNotContain(text.Split("\r\n\r\n")[0].Split("\r\n"), l => l.StartsWith("Bcc", StringComparison.OrdinalIgnoreCase)); Assert.DoesNotContain(g.Got, x => x.Path.Contains("send")); Assert.DoesNotContain(k.MoreTools, t => t.Name.Contains("send"));
    }

    [Fact] public async Task GitHub_needs_only_its_own_token() { k.Secrets.Set("github", "gh"); await n.SyncAll(true); Assert.Equal("connected", n.State("github")); Assert.Equal("setup", n.State("gmail")); Assert.All(g.Got, x => Assert.Equal("Bearer gh", x.Auth)); }

    [Theory, InlineData("$1,200", 1200), InlineData("Rs 50k", 50000), InlineData("1.5 lakh", 150000), InlineData("₹25,000 + GST", 25000)] public void Money_is_read_the_way_people_write_it(string s, double v) => Assert.Contains(v, Gmail.Numbers(s));
    [Theory, InlineData("by Friday", "2026-12-25", true), InlineData("by Friday", "2026-12-24", false), InlineData("28 Dec", "2026-12-28", true), InlineData("28 Dec", "2027-01-28", false), InlineData("in two weeks", "2027-01-01", true), InlineData("in two weeks", "2026-12-25", false), InlineData("tomorrow", "2026-12-19", true)] public void A_date_must_match_the_words(string q, string d, bool ok) => Assert.Equal(ok, Gmail.Agrees(q, DateTime.Parse(d), new DateTime(2026, 12, 18)));
}
