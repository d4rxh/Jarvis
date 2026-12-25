using System.Text.Json;
using System.Threading.Channels;

namespace Jarvis.Core.Store;

public sealed record Event(long Id, DateTimeOffset At, string Type, Origin Origin, string Source, JsonElement Payload);

/// <summary>Persist first, then notify. A subscriber that throws or stalls can never lose or block an event.</summary>
public sealed class EventLog(Db db, IClock clock)
{
    readonly List<(string Prefix, Channel<Event> Queue)> _subs = [];
    readonly Lock _gate = new();
    public event Action<string, Exception>? Failed;

    public Event? Publish(string type, object? payload = null, Origin origin = Origin.System, string source = "core", string? dedupe = null)
    {
        var at = clock.Now;
        var body = Json.Write(payload ?? new { });
        var id = db.Scalar("INSERT INTO events(at,type,origin,source,payload,dedupe) VALUES($at,$type,$origin,$source,$body,$dedupe) ON CONFLICT(dedupe) DO NOTHING RETURNING id",
            new { at, type, origin, source, body, dedupe });
        if (id == null) return null; // already seen: the same mail, the same webhook, the same retry
        var e = new Event((long)id, at, type, origin, source, Json.Read<JsonElement>(body));
        lock (_gate) foreach (var (p, q) in _subs) if (type.StartsWith(p, StringComparison.Ordinal)) q.Writer.TryWrite(e);
        return e;
    }

    public IDisposable Subscribe(string prefix, Func<Event, Task> handler, int capacity = 256)
    {
        var q = Channel.CreateBounded<Event>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        lock (_gate) _subs.Add((prefix, q));
        _ = Task.Run(async () =>
        {
            await foreach (var e in q.Reader.ReadAllAsync())
                try { await handler(e); } catch (Exception x) { Failed?.Invoke(e.Type, x); }
        });
        return new Unsub(() => { lock (_gate) _subs.RemoveAll(s => s.Queue == q); q.Writer.TryComplete(); });
    }

    public List<Event> Recent(string prefix = "", int limit = 50) => db.Query("SELECT * FROM events WHERE type LIKE $like ORDER BY id DESC LIMIT $limit", new { like = prefix + "%", limit },
        r => new Event(r.Int("id"), r.Time("at"), r.Str("type"), r.Enum<Origin>("origin"), r.Str("source"), Json.Read<JsonElement>(r.Str("payload"))));

    /// <summary>Raw activity is only useful briefly; keep consequential history, drop the noise.</summary>
    public int Prune(TimeSpan activity, TimeSpan rest) => db.Exec("DELETE FROM events WHERE (type LIKE 'activity.%' AND at < $a) OR at < $b", new { a = clock.Now - activity, b = clock.Now - rest });

    sealed class Unsub(Action a) : IDisposable { public void Dispose() => a(); }
}

public sealed class Settings(Db db, IClock clock)
{
    public string? Get(string key) => db.Scalar("SELECT value FROM settings WHERE key=$key", new { key }) as string;
    public string Get(string key, string fallback) => Get(key) ?? fallback;
    public bool Flag(string key, bool fallback = false) => Get(key) is { } v ? v is "true" or "1" or "on" : fallback;
    public double Number(string key, double fallback) => double.TryParse(Get(key), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;
    public TimeOnly Time(string key, string fallback) => TimeOnly.TryParse(Get(key), System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : TimeOnly.Parse(fallback, System.Globalization.CultureInfo.InvariantCulture);
    public Dictionary<string, string> All() => db.Query("SELECT key,value FROM settings ORDER BY key", null, r => (r.Str("key"), r.Str("value"))).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Settings decide what JARVIS may do, so only the owner can change them.</summary>
    public void Set(string key, string value, Origin by)
    {
        if (by is not Origin.Owner) throw new UnauthorizedAccessException($"Only the owner can change settings (attempted by {by}: {key}).");
        db.Exec("INSERT INTO settings VALUES($key,$value,$now) ON CONFLICT(key) DO UPDATE SET value=$value, updated=$now", new { key, value, now = clock.Now });
    }
}
