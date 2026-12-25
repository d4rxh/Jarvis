using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Store;

public sealed record Entity(string Id, string Kind, string Name);
public sealed record Fact(string Id, string Entity, string Key, string Value, Certainty Certainty, double Confidence, Origin Origin, string Source,
    DateTimeOffset Created, DateTimeOffset Updated, DateTimeOffset? Expires, string? ReplacedBy, string? ReplacedWhy)
{
    public bool Stale(DateTimeOffset now) => Expires is { } e && e < now;
}
public sealed record Contradiction(Fact Current, Fact Incoming);

/// <summary>
/// What JARVIS knows, as facts about connected entities. Nothing is overwritten: a correction replaces a fact and keeps
/// the old one with the reason, so "why do you think that?" always has an answer.
/// </summary>
public sealed partial class Memory(Db db, EventLog events, IClock clock)
{
    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")] private static partial Regex Sep();
    public static string Norm(string s) => Sep().Replace(s.Trim().ToLowerInvariant(), " ").Trim();
    static Entity MapE(Row r) => new(r.Str("id"), r.Str("kind"), r.Str("name"));
    static Fact MapF(Row r) => new(r.Str("id"), r.Str("entity"), r.Str("key"), r.Str("value"), r.Enum<Certainty>("certainty"), r.Num("confidence"), r.Enum<Origin>("origin"), r.Str("source"),
        r.Time("created"), r.Time("updated"), r.TimeN("expires"), r.StrN("replaced_by"), r.StrN("replaced_why"));

    public Entity Entity(string kind, string name)
    {
        var norm = Norm(name);
        if (norm.Length == 0) throw new ArgumentException("An entity needs a name.");
        db.Exec("INSERT INTO entities VALUES($id,$kind,$name,$norm,$now) ON CONFLICT(kind,norm) DO NOTHING", new { id = Ids.New(kind[..Math.Min(3, kind.Length)]), kind, name = name.Trim(), norm, now = clock.Now });
        return db.Query("SELECT * FROM entities WHERE kind=$kind AND norm=$norm", new { kind, norm }, MapE)[0];
    }

    public Entity? ById(string? id) => id == null ? null : db.Query("SELECT * FROM entities WHERE id=$id", new { id }, MapE).FirstOrDefault();

    /// <summary>Finds an entity the way a person refers to it: exact, then as a unique partial name.</summary>
    public Entity? Find(string name, string? kind = null)
    {
        var n = Norm(name);
        if (n.Length == 0) return null;
        var all = db.Query("SELECT * FROM entities WHERE ($kind IS NULL OR kind=$kind) AND (norm=$n OR norm LIKE '%'||$n||'%' OR ($n LIKE '%'||norm||'%' AND length(norm)>3)) ORDER BY norm=$n DESC, length(norm)", new { kind, n }, MapE);
        return all.Count == 0 ? null : Norm(all[0].Name) == n || all.Count == 1 ? all[0] : null;
    }

    public List<Entity> Entities(string? kind = null) => db.Query("SELECT * FROM entities WHERE $kind IS NULL OR kind=$kind ORDER BY created DESC", new { kind }, MapE);
    public void Link(string src, string rel, string dst) => db.Exec("INSERT INTO links VALUES($src,$rel,$dst,$now) ON CONFLICT DO NOTHING", new { src, rel, dst, now = clock.Now });

    /// <summary>Everything reachable from an entity, either direction. This is how a moved deadline finds what it touches.</summary>
    public List<(Entity Entity, string Rel, int Depth)> Around(string id, int depth = 3) => db.Query("""
        WITH RECURSIVE walk(id, rel, depth) AS (
          SELECT $id, '', 0
          UNION
          SELECT CASE WHEN l.src=w.id THEN l.dst ELSE l.src END, l.rel, w.depth+1 FROM walk w JOIN links l ON l.src=w.id OR l.dst=w.id WHERE w.depth < $depth)
        SELECT e.*, w.rel AS wrel, MIN(w.depth) AS d FROM walk w JOIN entities e ON e.id=w.id WHERE w.id<>$id GROUP BY e.id ORDER BY d
        """, new { id, depth }, r => (MapE(r), r.Str("wrel"), (int)r.Int("d")));

    public Fact? Current(string entity, string key) => db.Query("SELECT * FROM facts WHERE entity=$entity AND key=$key AND replaced_by IS NULL ORDER BY updated DESC LIMIT 1", new { entity, key = Norm(key) }, MapF).FirstOrDefault();
    public List<Fact> About(string entity) => db.Query("SELECT * FROM facts WHERE entity=$entity AND replaced_by IS NULL ORDER BY updated DESC", new { entity }, MapF);
    public List<Fact> History(string entity, string key) => db.Query("SELECT * FROM facts WHERE entity=$entity AND key=$key ORDER BY created", new { entity, key = Norm(key) }, MapF);

    static int Rank(Fact f) => (f.Origin == Origin.Owner ? 100 : 0) + (f.Certainty switch { Certainty.Confirmed => 30, Certainty.Observed => 20, Certainty.Proposed => 10, _ => 0 });

    /// <summary>
    /// Records something learned. If it disagrees with a better-supported fact, the existing fact stands and the
    /// disagreement is raised instead of silently resolved. The owner's own word always takes effect.
    /// </summary>
    public (Fact Fact, Contradiction? Conflict) Learn(string entity, string key, string value, Certainty certainty, double confidence, Origin origin, string source, DateTimeOffset? expires = null, string? why = null)
    {
        key = Norm(key);
        // Outside content can be observed, never "confirmed": only the owner or verified system state can confirm.
        if (origin is Origin.External or Origin.Model && certainty == Certainty.Confirmed) certainty = Certainty.Proposed;
        var now = clock.Now;
        Fact? fresh = null; Contradiction? conflict = null;
        db.Tx(() =>
        {
            var cur = Current(entity, key);
            if (cur != null && Norm(cur.Value) == Norm(value))
            {
                var better = new { id = cur.Id, certainty = Rank(cur) >= Rank(cur with { Certainty = certainty, Origin = origin }) ? cur.Certainty : certainty, confidence = Math.Max(cur.Confidence, confidence), now, expires = expires ?? cur.Expires };
                db.Exec("UPDATE facts SET certainty=$certainty, confidence=$confidence, updated=$now, expires=$expires WHERE id=$id", better);
                fresh = Current(entity, key);
                return;
            }
            var f = new Fact(Ids.New("fct"), entity, key, value, certainty, Math.Clamp(confidence, 0, 1), origin, source, now, now, expires, null, null);
            if (cur != null && origin != Origin.Owner && !cur.Stale(now) && Rank(cur) > Rank(f))
            {
                f = f with { ReplacedBy = cur.Id, ReplacedWhy = "held back: contradicts a better-supported fact" };
                conflict = new(cur, f);
            }
            db.Exec("INSERT INTO facts VALUES($Id,$Entity,$Key,$Value,$Certainty,$Confidence,$Origin,$Source,$Created,$Updated,$Expires,$ReplacedBy,$ReplacedWhy)", f);
            if (conflict == null)
            {
                if (cur != null) { db.Exec("UPDATE facts SET replaced_by=$by, replaced_why=$why WHERE id=$id", new { by = f.Id, why = why ?? "newer information", id = cur.Id }); db.Exec("DELETE FROM facts_fts WHERE id=$id", new { id = cur.Id }); }
                db.Exec("INSERT INTO facts_fts(id,text) VALUES($id,$text)", new { id = f.Id, text = $"{ById(entity)?.Name} {key} {value}" });
            }
            fresh = f;
        });
        if (conflict != null) events.Publish("memory.contradiction", new { entity, key, current = conflict.Current.Value, incoming = value, source }, origin, source);
        return (fresh!, conflict);
    }

    public Fact Correct(string entity, string key, string value, string why = "corrected by the owner") =>
        Learn(entity, key, value, Certainty.Confirmed, 1, Origin.Owner, "owner", null, why).Fact;

    public bool Forget(string factId, Origin by)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Only the owner can make JARVIS forget.");
        var ok = false;
        db.Tx(() =>
        {
            var f = db.Query("SELECT * FROM facts WHERE id=$factId", new { factId }, MapF).FirstOrDefault();
            if (f == null) return;
            // Forgetting means gone, including the superseded versions of the same fact.
            foreach (var h in History(f.Entity, f.Key)) db.Exec("DELETE FROM facts_fts WHERE id=$id", new { id = h.Id });
            ok = db.Exec("DELETE FROM facts WHERE entity=$e AND key=$k", new { e = f.Entity, k = f.Key }) > 0;
        });
        return ok;
    }

    public List<(Entity Entity, Fact Fact)> Search(string query, int limit = 8)
    {
        var terms = Norm(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length > 1).Take(12).Select(t => $"\"{t}\"*").ToArray();
        if (terms.Length == 0) return [];
        return [.. db.Query("SELECT f.* FROM facts_fts x JOIN facts f ON f.id=x.id WHERE facts_fts MATCH $q AND f.replaced_by IS NULL ORDER BY bm25(facts_fts) LIMIT $limit",
            new { q = string.Join(" OR ", terms), limit }, MapF).Select(f => (ById(f.Entity)!, f))];
    }

    public string Export()
    {
        var b = new StringBuilder("# What JARVIS remembers\n");
        foreach (var e in Entities())
        {
            var facts = db.Query("SELECT * FROM facts WHERE entity=$id ORDER BY key, created", new { id = e.Id }, MapF);
            if (facts.Count == 0) continue;
            b.Append($"\n## {e.Name} ({e.Kind})\n");
            foreach (var f in facts)
                b.Append($"- {(f.ReplacedBy != null ? "~~" : "")}{f.Key}: {f.Value}{(f.ReplacedBy != null ? "~~ " + f.ReplacedWhy : "")}  \n  {f.Certainty.ToString().ToLowerInvariant()}, {f.Confidence:P0}, from {f.Source}, {f.Updated:yyyy-MM-dd HH:mm}\n");
        }
        return b.ToString();
    }
}
