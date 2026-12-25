using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;

namespace Jarvis.Service;

/// <summary>Keys for the link between this PC and the phone. One master secret, split three ways; the server only ever gets fingerprints.</summary>
public sealed class Box(byte[] master)
{
    readonly byte[] _key = Derive(master, "box"); public string Pc { get; } = B64(Derive(master, "pc")); public string Phone { get; } = B64(Derive(master, "phone"));
    static byte[] Derive(byte[] m, string what) => HKDF.DeriveKey(HashAlgorithmName.SHA256, m, 32, new byte[32], Encoding.UTF8.GetBytes("itachi/v1/" + what));
    public static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] Raw(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));
    public static string Print(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    public string Seal(string about, object o) { var iv = RandomNumberGenerator.GetBytes(12); var p = Encoding.UTF8.GetBytes(Json.Write(o)); var c = new byte[p.Length]; var tag = new byte[16]; using var g = new AesGcm(_key, 16); g.Encrypt(iv, p, c, tag, Encoding.UTF8.GetBytes(about)); return B64([.. iv, .. c, .. tag]); }
    public JsonElement Open(string about, string box) { var b = Raw(box); if (b.Length < 28) throw new CryptographicException("Too short."); var p = new byte[b.Length - 28]; using var g = new AesGcm(_key, 16); g.Decrypt(b.AsSpan(0, 12), b.AsSpan(12, p.Length), b.AsSpan(b.Length - 16), p, Encoding.UTF8.GetBytes(about)); return Json.Read<JsonElement>(Encoding.UTF8.GetString(p)); }
}

/// <summary>Sends the day to the phone and brings back what was added there, through a mailbox that can't read either.</summary>
public sealed class Phone(Kernel k) : Connector(k)
{
    string _last = "";
    public override string Id => "phone"; public override string Name => "Phone"; public override TimeSpan Every => TimeSpan.FromMinutes(1);
    public override (string, string)[] Abilities => [("see today and add tasks from your phone, even while this PC is off", "your own Cloudflare account; contents are encrypted before they leave")];
    string Url => K.Settings.Get("phone.url", "").TrimEnd('/'); Box? Keys => K.Secrets.Get("phone") is { } s ? new(Box.Raw(s)) : null;
    public override string? Missing() => Url.Length == 0 ? "Needs your own cloud node. The steps are in docs/INTEGRATIONS.md." : K.Secrets.Has("phone") ? null : "Needs pairing.";

    static bool Safe(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http" && u.IsLoopback);
    /// <summary>Makes new keys. Anything paired before stops working once the new fingerprints are set on the node.</summary>
    public object Pair(string url)
    {
        if (!Safe(url)) throw new ArgumentException("The node's address has to start with https://."); var m = RandomNumberGenerator.GetBytes(32); K.Secrets.Set("phone", Box.B64(m)); K.Settings.Set("phone.url", url.TrimEnd('/'), Origin.Owner); _last = ""; var b = new Box(m); K.Events.Publish("phone.paired", new { url }, Origin.Owner, "settings");
        return new { link = $"{url.TrimEnd('/')}/#k={Box.B64(m)}", pcHash = Box.Print(b.Pc), phoneHash = Box.Print(b.Phone) };
    }

    public override async Task<string> Sync(CancellationToken c)
    {
        if (!Safe(Url)) throw new Refused("The node's address isn't safe to use.", true); var b = Keys!; var got = 0;
        var d = await Call(HttpMethod.Get, "/v1/inbox", null, b, c);
        foreach (var i in d.GetProperty("items").EnumerateArray())
        {
            var id = i.Str("id")!; string r;
            if (K.Db.Scalar("SELECT 1 FROM inbox WHERE id=$id", new { id = "phone:" + id }) == null)
            {
                try { r = await Take(b.Open("inbox:" + id, i.Str("box")!)); got++; } catch (CryptographicException) { r = "refused: not from the paired phone"; Log.Info("phone item could not be opened"); } catch (ArgumentException e) { r = "refused: " + e.Message; }
                K.Db.Exec("INSERT INTO inbox VALUES($id,'phone',$now,$r) ON CONFLICT DO NOTHING", new { id = "phone:" + id, now = K.Clock.Now, r });
            }
            await Call(HttpMethod.Delete, "/v1/inbox/" + Uri.EscapeDataString(id), null, b, c); // removed only after it is recorded here
        }
        var now = K.Clock.Now; var snap = Snapshot(); var print = Json.Write(snap);
        if (print != _last || got > 0 || now.Minute % 15 == 0) { var seq = Math.Max(now.ToUnixTimeMilliseconds(), (long)K.Settings.Number("phone.seq", 0) + 1); await Call(HttpMethod.Put, "/v1/snapshot", new { seq, box = b.Seal("snapshot:" + seq, new { at = now.ToUnixTimeMilliseconds(), snap.Lead, snap.Why, snap.LeadId, snap.Next, snap.Issues }) }, b, c); K.Settings.Set("phone.seq", seq.ToString(), Origin.Owner); _last = print; }
        return got == 0 ? "Up to date." : $"{got} {(got == 1 ? "item" : "items")} came from your phone.";
    }

    /// <summary>The phone can add and finish tasks and leave notes. It can't make this PC do anything else.</summary>
    async Task<string> Take(JsonElement e)
    {
        string T(string n) => e.Str(n) is { } s && s.Trim().Length is > 0 and <= 300 ? s.Trim() : throw new ArgumentException($"“{n}” is missing.");
        async Task<string> Do(string cap, string what, Action f) => (await K.Guardian.Run(new(cap, new { what }, Origin.Owner, "phone", what), what, _ => { f(); return Task.FromResult(new Outcome(true, what, true)); })).Message;
        switch (e.Str("kind"))
        {
            case "task": { var d = When.Parse(T("text"), K.Clock.Now, Routine.From(K.Settings).End); var t = d.Text.Length > 1 ? char.ToUpperInvariant(d.Text[0]) + d.Text[1..] : T("text"); return await Do("task.write", $"Add “{t}”", () => K.Work.Add(t, due: d.At, source: "phone")); }
            case "done": { var t = K.Work.Get(T("task")) ?? throw new ArgumentException("that task is gone"); return t.Open ? await Do("task.write", $"Finish “{t.Title}”", () => K.Work.Set(t.Id, Status.Done)) : "already done"; }
            case "note": { var t = T("text"); return await Do("memory.write", "Keep a note from the phone", () => K.Memory.Learn(K.Memory.Entity("topic", "Notes").Id, "note " + K.Clock.Now.LocalDateTime.ToString("d MMM HH:mm:ss.fff"), t, Certainty.Confirmed, 1, Origin.Owner, "phone")); }
            default: throw new ArgumentException("unknown kind");
        }
    }

    sealed record Snap(string Lead, string Why, string? LeadId, object[] Next, object[] Issues);
    Snap Snapshot()
    {
        var p = K.Plan(); var now = K.Clock.Now; var open = p.Outlooks.Where(o => o.Task.Actor == Actor.Owner && o.BlockedBy.Length == 0).OrderBy(o => o.MustStart ?? o.Finish).ToList(); var first = open.FirstOrDefault()?.Task; string When(DateTimeOffset? due, DateTimeOffset finish) => due is { } d ? "due " + Phrase.Day(d, now) : "planned for " + Phrase.Day(finish, now);
        return new(first?.Title ?? "Nothing needs you", first == null ? "" : char.ToUpperInvariant(When(first.Due, open[0].Finish)[0]) + When(first.Due, open[0].Finish)[1..] + ".", first?.Id, [.. open.Skip(1).Take(8).Select(o => (object)new { id = o.Task.Id, title = o.Task.Title, when = When(o.Task.Due, o.Finish), late = o.Late })], [.. K.Issues(p).Where(i => i.Severity != Severity.Info).Take(3).Select(i => (object)new { what = i.What, @do = i.Recommend })]);
    }

    async Task<JsonElement> Call(HttpMethod m, string path, object? body, Box b, CancellationToken c) { try { return await Api.Call(Name, m, Url + path, b.Pc, body, c); } catch (Refused e) when (e.SignIn) { throw new Refused("The cloud node doesn't recognise this PC. Set the two fingerprints on it again.", true); } }
    /// <summary>Removes everything from the node and forgets the keys here.</summary>
    public async Task Unpair(CancellationToken c) { if (Keys is { } b && Url.Length > 0) await Call(HttpMethod.Delete, "/v1/everything", null, b, c); K.Secrets.Remove("phone"); K.Settings.Set("phone.url", "", Origin.Owner); }
}
