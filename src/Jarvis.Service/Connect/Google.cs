using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;

namespace Jarvis.Service;

/// <summary>
/// Sign-in with the owner's own Google client, in their own browser (OAuth for installed apps, PKCE, loopback address).
/// JARVIS never sees a password. Read-only access is asked for unless the owner turns on drafting.
/// </summary>
public sealed class GoogleAccount(Kernel k, string? test = null)
{
    const string Auth = "https://www.googleapis.com/auth/";
    public const string Mail = Auth + "gmail.readonly", Compose = Auth + "gmail.compose", Cal = Auth + "calendar.readonly", DriveMeta = Auth + "drive.metadata.readonly", OwnFiles = Auth + "drive.file", Tube = Auth + "youtube.readonly";
    readonly SemaphoreSlim _one = new(1); string? _token; DateTimeOffset _until;

    string Root(string host) => test ?? "https://" + host;
    string[] Wanted => k.Settings.Flag("google.drafts") ? [Mail, Compose, Cal, DriveMeta, OwnFiles, Tube] : [Mail, Cal, DriveMeta, OwnFiles, Tube];
    public bool Has(string scope) => (k.Secrets.Get("google.scopes") ?? "").Split(' ').Contains(scope);
    public string? Missing(string scope) => !k.Secrets.Has("google.client") ? "Needs your Google client ID. See docs/INTEGRATIONS.md." : !k.Secrets.Has("google.refresh") ? "Needs you to sign in to Google." : !Has(scope) ? "This permission wasn't granted at sign-in." : null;

    /// <summary>Opens the browser for consent and waits for Google to come back. Returns what was granted.</summary>
    public async Task<string[]> SignIn(Action<string> open, CancellationToken c)
    {
        var id = k.Secrets.Get("google.client") ?? throw new Refused("Add your Google client ID first.", true);
        var verifier = B64(RandomNumberGenerator.GetBytes(48)); var state = B64(RandomNumberGenerator.GetBytes(24));
        using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var back = $"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}/";
        open($"{Root("accounts.google.com")}/o/oauth2/v2/auth?" + Query(new()
        {
            ["client_id"] = id, ["redirect_uri"] = back, ["response_type"] = "code", ["scope"] = string.Join(' ', Wanted), ["state"] = state, ["access_type"] = "offline", ["prompt"] = "consent",
            ["code_challenge"] = B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["code_challenge_method"] = "S256",
        }));
        using var t = CancellationTokenSource.CreateLinkedTokenSource(c); t.CancelAfter(TimeSpan.FromMinutes(5)); string? code = null;
        while (code == null)
        {
            using var s = await l.AcceptTcpClientAsync(t.Token); using var n = s.GetStream(); using var r = new StreamReader(n, Encoding.ASCII, false, 4096, true);
            var m = Regex.Match(await r.ReadLineAsync(t.Token) ?? "", @"^GET /\?(\S+) HTTP");
            var q = m.Success ? m.Groups[1].Value.Split('&').Select(x => x.Split('=', 2)).Where(x => x.Length == 2).GroupBy(x => x[0]).ToDictionary(x => x.Key, x => Uri.UnescapeDataString(x.First()[1])) : [];
            // Anything on this PC can call that address, so only an answer carrying our own random state counts.
            var ok = q.TryGetValue("state", out var got) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(got), Encoding.UTF8.GetBytes(state));
            var say = !ok ? "Nothing to see here." : q.ContainsKey("code") ? "JARVIS is connected. You can close this tab." : "Google sign-in was cancelled. You can close this tab.";
            var body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>JARVIS</title><body style=\"background:#0c0e10;color:#dfe5e8;font:18px/1.5 system-ui;margin:18vh auto;max-width:30rem\">{say}");
            await n.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(ok ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), t.Token); await n.WriteAsync(body, t.Token); await n.FlushAsync(t.Token);
            if (ok) code = q.GetValueOrDefault("code") ?? throw new Refused("Google sign-in was cancelled.", true);
        }
        var d = await Token(new() { ["code"] = code, ["code_verifier"] = verifier, ["redirect_uri"] = back, ["grant_type"] = "authorization_code" }, c);
        if (d.Str("refresh_token") is not { } keep) throw new Refused("Google didn't allow staying signed in.", true);
        k.Secrets.Set("google.refresh", keep); k.Secrets.Set("google.scopes", d.Str("scope") ?? ""); k.Events.Publish("secret.changed", new { name = "google" }, Origin.Owner, "google"); return (d.Str("scope") ?? "").Split(' ');
    }

    async Task<JsonElement> Token(Dictionary<string, string> f, CancellationToken c)
    {
        f["client_id"] = k.Secrets.Get("google.client")!; if (k.Secrets.Get("google.secret") is { } s) f["client_secret"] = s;
        var d = await Api.Call("Google", HttpMethod.Post, Root("oauth2.googleapis.com") + "/token", null, new FormUrlEncodedContent(f), c);
        _token = d.Str("access_token"); _until = k.Clock.Now.AddSeconds((d.Num("expires_in") ?? 3600) - 90); return d;
    }

    public async Task<JsonElement> Call(string id, string service, HttpMethod m, string host, string path, object? body, CancellationToken c)
    {
        await _one.WaitAsync(c); string token;
        try { if (_token == null || k.Clock.Now >= _until) await Token(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = k.Secrets.Get("google.refresh") ?? throw new Refused("Please sign in to Google.", true) }, c); token = _token!; } finally { _one.Release(); }
        k.Usage.Add(id); try { return await Api.Call(service, m, Root(host) + path, token, body, c); } catch (Refused e) when (e.SignIn) { _token = null; throw; }
    }

    /// <summary>Forgets the account here and asks Google to cancel the permission too.</summary>
    public async Task SignOut(CancellationToken c)
    {
        var t = k.Secrets.Get("google.refresh"); k.Secrets.Remove("google.refresh"); k.Secrets.Remove("google.scopes"); _token = null;
        if (t != null) try { await Api.Call("Google", HttpMethod.Post, Root("oauth2.googleapis.com") + "/revoke", null, new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = t }), c); } catch (Exception e) when (e is HttpRequestException or Refused) { Log.Info("revoke: " + e.Message); }
        k.Events.Publish("secret.changed", new { name = "google" }, Origin.Owner, "google");
    }
    static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string Query(Dictionary<string, string> q) => string.Join('&', q.Select(x => Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value)));
}

public sealed class GoogleCalendar(Kernel k, GoogleAccount g) : Connector(k), IGivesTools
{
    List<(string Title, DateTimeOffset At, DateTimeOffset End, bool AllDay)> _events = [];
    public override string Id => "calendar"; public override string Name => "Google Calendar"; public override TimeSpan Every => TimeSpan.FromMinutes(10);
    public override string? Missing() => g.Missing(GoogleAccount.Cal);
    public override (string, string)[] Abilities => [("plan around your events", "calendar.readonly")];
    public override async Task<string> Sync(CancellationToken c)
    {
        var from = K.Clock.Now.LocalDateTime.Date; var found = new List<(string, DateTimeOffset, DateTimeOffset, bool)>(); var busy = new List<Core.Planning.Span>(); string? page = null;
        do
        {
            var q = new Dictionary<string, string> { ["singleEvents"] = "true", ["orderBy"] = "startTime", ["maxResults"] = "250", ["timeMin"] = new DateTimeOffset(from).ToString("yyyy-MM-ddTHH:mm:sszzz"), ["timeMax"] = new DateTimeOffset(from.AddDays(28)).ToString("yyyy-MM-ddTHH:mm:sszzz") }; if (page != null) q["pageToken"] = page;
            var d = await g.Call(Id, Name, HttpMethod.Get, "www.googleapis.com", "/calendar/v3/calendars/primary/events?" + GoogleAccount.Query(q), null, c); page = d.Str("nextPageToken");
            foreach (var e in d.GetProperty("items").EnumerateArray())
            {
                if (e.Str("status") == "cancelled" || !e.TryGetProperty("start", out var s) || !e.TryGetProperty("end", out var n)) continue;
                if (e.TryGetProperty("attendees", out var at) && at.EnumerateArray().Any(x => x.Bool("self") == true && x.Str("responseStatus") == "declined")) continue;
                var all = s.Str("dateTime") == null; if (!DateTimeOffset.TryParse(s.Str("dateTime") ?? s.Str("date"), out var a) || !DateTimeOffset.TryParse(n.Str("dateTime") ?? n.Str("date"), out var b)) continue;
                found.Add((e.Str("summary") ?? "(untitled)", a, b, all)); if (!all && e.Str("transparency") != "transparent") busy.Add(new(a, b));
            }
        } while (page != null);
        _events = found; K.Busy = busy; return busy.Count == 0 ? "No timed events in the next four weeks." : $"{busy.Count} {(busy.Count == 1 ? "event" : "events")} in the next four weeks, kept free of work.";
    }
    public IEnumerable<Tool> Tools()
    {
        yield return new("calendar_read", "The owner's calendar for the next four weeks.", new { type = "object", properties = new { } }, (_, _) => Task.FromResult(Missing() is { } m ? "The calendar isn't connected. " + m : _events.Count == 0 ? "Nothing on the calendar." :
            string.Join("\n", _events.Take(60).Select(e => $"{e.At.LocalDateTime:ddd d MMM}{(e.AllDay ? " all day" : $" {e.At.LocalDateTime:HH:mm}–{e.End.LocalDateTime:HH:mm}")} {e.Title}"))));
    }
}

public sealed class Drive(Kernel k, GoogleAccount g) : Connector(k), IGivesTools
{
    public override string Id => "drive"; public override string Name => "Google Drive"; public override TimeSpan Every => TimeSpan.FromHours(2);
    public override string? Missing() => g.Missing(GoogleAccount.DriveMeta);
    public override (string, string)[] Abilities => [("find files by name; contents are not read", "drive.metadata.readonly")];
    Task<JsonElement> Find(string q, int n, CancellationToken c) => g.Call(Id, Name, HttpMethod.Get, "www.googleapis.com", "/drive/v3/files?" + GoogleAccount.Query(new() { ["q"] = q, ["pageSize"] = n.ToString(), ["orderBy"] = "modifiedTime desc", ["fields"] = "files(id,name,mimeType,modifiedTime,webViewLink)" }), null, c);
    public override async Task<string> Sync(CancellationToken c) => (await Find("trashed=false", 1, c)).GetProperty("files").GetArrayLength() == 0 ? "Connected; no files." : "File names can be searched.";
    public IEnumerable<Tool> Tools()
    {
        yield return new("drive_search", "Find files in the owner's Google Drive by name.", new { type = "object", properties = new { name = new { type = "string" } }, required = new[] { "name" } }, async (a, c) =>
        {
            if (Missing() is { } m) return "Drive isn't connected. " + m; var d = await Find($"trashed=false and name contains '{(a.Str("name") ?? "").Replace("\\", "\\\\").Replace("'", "\\'")}'", 10, c);
            return string.Join("\n", d.GetProperty("files").EnumerateArray().Select(f => $"{f.Str("name")} | {f.Str("modifiedTime")} | {f.Str("webViewLink")}")) is { Length: > 0 } s ? s : "No file has that name.";
        });
    }
}

/// <summary>Keeps one spreadsheet of its own with the sponsorship record. The permission covers only files JARVIS created.</summary>
public sealed class Sheets(Kernel k, GoogleAccount g) : Connector(k)
{
    public override string Id => "sheets"; public override string Name => "Google Sheets"; public override TimeSpan Every => TimeSpan.FromHours(1);
    public override (string, string)[] Abilities => [("keep a sponsorship sheet that JARVIS created; no other sheet is visible to it", "drive.file")];
    public override string? Missing() => g.Missing(GoogleAccount.OwnFiles) ?? (K.Settings.Flag("sheets.sponsorships") ? null : "Off. Turn on “sheets.sponsorships” to keep a sponsorship sheet.");
    public override async Task<string> Sync(CancellationToken c)
    {
        var id = K.Settings.Get("sheets.id", "");
        if (id.Length == 0)
        {
            var made = await g.Call(Id, Name, HttpMethod.Post, "sheets.googleapis.com", "/v4/spreadsheets", new { properties = new { title = "JARVIS sponsorships" }, sheets = new[] { new { properties = new { title = "Sponsorships" } } } }, c);
            id = made.Str("spreadsheetId") ?? throw new InvalidDataException("No sheet was created."); K.Settings.Set("sheets.id", id, Origin.Owner);
        }
        var deals = K.Work.Deals(false); var rows = new List<object?[]> { new object?[] { "Brand", "Status", "Confirmed", "Deliverables", "Deadline", "Amount", "Currency", "Updated" } };
        foreach (var d in deals) rows.Add([K.Memory.ById(d.Brand)?.Name ?? "", d.Status, d.Certainty == Certainty.Confirmed ? "yes" : "no", string.Join("; ", d.Deliverables), d.Deadline?.LocalDateTime.ToString("yyyy-MM-dd") ?? "", d.Amount, d.Currency ?? "", d.Updated.LocalDateTime.ToString("yyyy-MM-dd HH:mm")]);
        // RAW keeps text from a stranger's mail as text; it can never become a formula.
        await g.Call(Id, Name, HttpMethod.Put, "sheets.googleapis.com", $"/v4/spreadsheets/{Uri.EscapeDataString(id)}/values/Sponsorships!A1?valueInputOption=RAW", new { range = "Sponsorships!A1", majorDimension = "ROWS", values = rows }, c);
        return $"{deals.Count} sponsorships written.";
    }
}

public sealed class YouTube(Kernel k, GoogleAccount g) : Connector(k), IGivesTools
{
    string _now = "";
    public override string Id => "youtube"; public override string Name => "YouTube"; public override TimeSpan Every => TimeSpan.FromHours(3);
    public override string? Missing() => g.Missing(GoogleAccount.Tube);
    public override (string, string)[] Abilities => [("read your channel's public counts and recent uploads", "youtube.readonly")];
    Task<JsonElement> Get(string p, CancellationToken c) => g.Call(Id, Name, HttpMethod.Get, "www.googleapis.com", "/youtube/v3/" + p, null, c);
    public override async Task<string> Sync(CancellationToken c)
    {
        var d = await Get("channels?part=snippet,statistics,contentDetails&mine=true", c); if (!d.TryGetProperty("items", out var it) || it.GetArrayLength() == 0) return "This Google account has no channel.";
        var ch = it[0]; var name = ch.GetProperty("snippet").Str("title") ?? "channel"; var st = ch.GetProperty("statistics"); var up = ch.GetProperty("contentDetails").GetProperty("relatedPlaylists").Str("uploads") ?? "";
        var list = await Get($"playlistItems?part=contentDetails&maxResults=12&playlistId={Uri.EscapeDataString(up)}", c); var ids = list.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("contentDetails").Str("videoId")!).ToList();
        var v = ids.Count == 0 ? [] : (await Get("videos?part=snippet,statistics,status&id=" + string.Join(',', ids), c)).GetProperty("items").EnumerateArray().Select(x => (Title: x.GetProperty("snippet").Str("title")!, At: DateTimeOffset.Parse(x.GetProperty("snippet").Str("publishedAt")!), Views: long.Parse(x.GetProperty("statistics").Str("viewCount") ?? "0"), Public: x.TryGetProperty("status", out var s) && s.Str("privacyStatus") == "public")).OrderByDescending(x => x.At).ToList();
        var gaps = v.Zip(v.Skip(1), (a, b) => (a.At - b.At).TotalDays).Order().ToList(); var pace = gaps.Count >= 3 ? gaps[gaps.Count / 2] : (double?)null; var e = K.Memory.Entity("channel", name);
        K.Memory.Learn(e.Id, "subscribers", st.Str("subscriberCount") ?? "hidden", Certainty.Confirmed, 1, Origin.External, "youtube", K.Clock.Now.AddDays(7));
        if (pace is { } p) K.Memory.Learn(e.Id, "upload rhythm", $"one video every {p:0.#} days", Certainty.Confirmed, .9, Origin.External, "youtube", K.Clock.Now.AddDays(30));
        // Seeing the video live is the proof that it was published.
        foreach (var t in K.Work.All().Where(t => t.Stage == "scheduled" && t.Project != null)) if (v.Any(x => x.Public && Memory.Norm(x.Title) == Memory.Norm(K.Memory.ById(t.Project)!.Name))) K.Work.Set(t.Id, Status.Done);
        _now = $"{name}: {st.Str("subscriberCount")} subscribers, {st.Str("viewCount")} views in total, {st.Str("videoCount")} videos.\n" + string.Join("\n", v.Select(x => $"{x.At.LocalDateTime:d MMM} | {x.Views:N0} views | {x.Title}"));
        return $"{name}: {v.Count} recent videos{(pace is { } q ? $", about one every {q:0.#} days" : "")}.";
    }
    public IEnumerable<Tool> Tools() { yield return new("channel_read", "The owner's YouTube channel counts and recent videos.", new { type = "object", properties = new { } }, (_, _) => Task.FromResult(Missing() is { } m ? "YouTube isn't connected. " + m : _now.Length > 0 ? _now : "Not synced yet.")); }
}

public sealed class GitHub(Kernel k, string? test = null) : Connector(k), IGivesTools
{
    string _now = "";
    public override string Id => "github"; public override string Name => "GitHub";
    public override (string, string)[] Abilities => [("see issues and pull requests assigned to you", "fine-grained token, read-only")];
    public override string? Missing() => K.Secrets.Has("github") ? null : "Needs a read-only GitHub token.";
    Task<JsonElement> Get(string p, CancellationToken c) { K.Usage.Add(Id); return Api.Call(Name, HttpMethod.Get, (test ?? "https://api.github.com") + p, K.Secrets.Get("github"), null, c); }
    public override async Task<string> Sync(CancellationToken c)
    {
        var me = (await Get("/user", c)).Str("login"); var issues = await Get("/issues?filter=assigned&state=open&per_page=30", c);
        _now = $"Signed in as {me}.\n" + string.Join("\n", issues.EnumerateArray().Select(i => $"{(i.TryGetProperty("pull_request", out _) ? "pull request" : "issue")} | {i.Str("title")} | {i.Str("html_url")}")); return $"{issues.GetArrayLength()} open items assigned to {me}.";
    }
    public IEnumerable<Tool> Tools() { yield return new("github_mine", "Open GitHub issues and pull requests assigned to the owner.", new { type = "object", properties = new { } }, (_, _) => Task.FromResult(Missing() is { } m ? "GitHub isn't connected. " + m : _now.Length > 0 ? _now : "Not synced yet.")); }
}
