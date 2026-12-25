using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Store;

namespace Jarvis.Service;

/// <summary>Something an account service refused, in words the owner can act on.</summary>
public sealed class Refused(string message, bool signIn = false, TimeSpan? wait = null) : Exception(message) { public bool SignIn => signIn; public TimeSpan? Wait => wait; }

/// <summary>An outside account. Its state is whatever the last real request proved, never what was configured.</summary>
public abstract class Connector(Kernel k)
{
    protected Kernel K => k;
    public abstract string Id { get; }
    public abstract string Name { get; }
    /// <summary>What it can do and which permission that needs.</summary>
    public abstract (string What, string Permission)[] Abilities { get; }
    public virtual TimeSpan Every => TimeSpan.FromMinutes(15);
    /// <summary>Null when a request could be made; otherwise what the owner has to do first.</summary>
    public abstract string? Missing();
    /// <summary>Makes real requests and returns one plain sentence about what it found.</summary>
    public abstract Task<string> Sync(CancellationToken c);
}

public interface IGivesTools { IEnumerable<Tool> Tools(); }

public sealed class Connectors : IDisposable
{
    readonly Kernel k; readonly SemaphoreSlim _one = new(1); readonly Dictionary<string, (DateTimeOffset Next, int Fails)> _due = [];
    public List<Connector> All { get; }
    public GoogleAccount Google { get; }

    /// <param name="google">A test server standing in for Google. Null means the real one.</param>
    public Connectors(Kernel kernel, string? google = null, string? github = null)
    {
        k = kernel; Google = new(k, google);
        All = [new Gmail(k, Google), new GoogleCalendar(k, Google), new Drive(k, Google), new Sheets(k, Google), new YouTube(k, Google), new GitHub(k, github), new Phone(k)];
        foreach (var x in All) if (x.Missing() is { } m) Set(x.Id, "setup", m); else if (State(x.Id) is null or "setup") Set(x.Id, "waiting", "Ready; nothing has been requested yet.");
        foreach (var x in All) if (x is IGivesTools g) k.MoreTools.AddRange(g.Tools().Select(t => t with { Ready = () => x.Missing() == null }));
        k.Events.Subscribe("sync.requested", _ => SyncAll(true)); k.Events.Subscribe("secret.changed", _ => SyncAll(true));
    }

    public string? State(string id) => k.Db.Scalar("SELECT state FROM connectors WHERE id=$id", new { id }) as string;
    void Set(string id, string state, string detail, bool synced = false)
    {
        var was = State(id); var at = synced ? k.Clock.Now : (DateTimeOffset?)null;
        k.Db.Exec("INSERT INTO connectors VALUES($id,$state,$detail,$at,$now) ON CONFLICT(id) DO UPDATE SET state=$state, detail=$detail, synced=COALESCE($at,synced), updated=$now", new { id, state, detail, at, now = k.Clock.Now });
        if (was != state) k.Events.Publish("connector." + state, new { id, detail }, Origin.System, id);
    }

    /// <summary>Syncs what is due. One service failing never stops another, and a failing one is asked less and less often.</summary>
    public async Task SyncAll(bool now = false, CancellationToken c = default)
    {
        await _one.WaitAsync(c);
        try
        {
            foreach (var x in All)
            {
                if (x.Missing() is { } m) { Set(x.Id, "setup", m); continue; }
                var (next, fails) = _due.GetValueOrDefault(x.Id); if (!now && k.Clock.Now < next) continue;
                try
                {
                    using var t = CancellationTokenSource.CreateLinkedTokenSource(c, k.Guardian.Stop); t.CancelAfter(TimeSpan.FromMinutes(5));
                    var s = await x.Sync(t.Token); Set(x.Id, "connected", s, true); _due[x.Id] = (k.Clock.Now + x.Every, 0);
                }
                catch (Exception e) when (!c.IsCancellationRequested)
                {
                    var r = e as Refused; var wait = r?.SignIn == true ? TimeSpan.FromHours(6) : r?.Wait ?? TimeSpan.FromMinutes(Math.Min(240, Math.Pow(2, fails)));
                    _due[x.Id] = (k.Clock.Now + wait, fails + 1); Log.Info($"{x.Id}: {e.GetType().Name} {e.Message}");
                    // One dropped request is not news. A refusal is, and so is the third failure in a row.
                    if (r?.SignIn == true || fails >= 2 || State(x.Id) != "connected") Set(x.Id, "broken", r == null && e is HttpRequestException or TaskCanceledException ? $"{x.Name} can't be reached." : e.Message);
                }
            }
        }
        finally { _one.Release(); }
    }

    public List<object> Report() =>
    [
        .. All.Select(x =>
        {
            var r = k.Db.Query("SELECT * FROM connectors WHERE id=$Id", new { x.Id }, r => (State: r.Str("state"), Detail: r.Str("detail"), Synced: r.TimeN("synced"))).FirstOrDefault();
            return (object)new { x.Id, x.Name, state = r.State, detail = r.Detail, synced = r.Synced, abilities = x.Abilities.Select(a => new { what = a.What, permission = a.Permission }), requestsToday = k.Usage.Requests(x.Id), nextSync = _due.TryGetValue(x.Id, out var d) ? d.Next : (DateTimeOffset?)null };
        }),
        new { id = "vidiq", name = "vidIQ", state = "unsupported", detail = "Not built. JARVIS has no vidIQ sign-in, so keyword scores and outliers from vidIQ are not available.", synced = (DateTimeOffset?)null, abilities = Array.Empty<object>() },
        new { id = "youtube-studio", name = "YouTube Studio", state = "limited", detail = "JARVIS reads public counts through the YouTube connection. Revenue and click-through are not read.", synced = (DateTimeOffset?)null, abilities = Array.Empty<object>() },
    ];
    public T Get<T>() where T : Connector => All.OfType<T>().First();
    public void Dispose() => _one.Dispose();
}

/// <summary>Requests to account services. Separate from the web reader: these carry credentials, so they only ever go to fixed hosts.</summary>
public static class Api
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25), DefaultRequestHeaders = { { "User-Agent", "JARVIS/0.1 (personal desktop assistant)" } } };

    public static async Task<JsonElement> Call(string service, HttpMethod m, string url, string? bearer, object? body, CancellationToken c)
    {
        using var q = new HttpRequestMessage(m, url); if (bearer != null) q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is HttpContent h) q.Content = h; else if (body != null) q.Content = new StringContent(Json.Write(body), System.Text.Encoding.UTF8, "application/json");
        using var r = await Http.SendAsync(q, c); var s = await r.Content.ReadAsStringAsync(c);
        if (r.IsSuccessStatusCode) return s.Trim().Length == 0 ? Json.Element(new { }) : Json.Read<JsonElement>(s);
        var why = ""; try { var e = Json.Read<JsonElement>(s); why = e.TryGetProperty("error", out var x) && x.ValueKind == JsonValueKind.Object ? x.Str("message") ?? "" : $"{e.Str("error")} {e.Str("error_description") ?? e.Str("message")}".Trim(); } catch (JsonException) { }
        var code = (int)r.StatusCode;
        if (code == 429 || code == 403 && Regex.IsMatch(why, "rate|quota|limit", RegexOptions.IgnoreCase)) throw new Refused($"{service} asked me to slow down.", false, r.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(30));
        if (code == 403 && Regex.IsMatch(why, "has not been used|is disabled", RegexOptions.IgnoreCase)) throw new Refused($"The {service} API isn't switched on in your Google Cloud project.", true);
        if (code is 401 or 403) throw new Refused($"{service} refused access. Please sign in again.", true);
        if (code == 400 && why.Contains("invalid_grant")) throw new Refused($"{service} sign-in has expired. Please sign in again.", true);
        throw new HttpRequestException($"{service} answered {code}{(why.Length > 0 ? ": " + (why.Length > 160 ? why[..160] : why) : "")}", null, r.StatusCode);
    }
}
