using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Store;

namespace Jarvis.Service;

public sealed record Chat(string Id, string Source, string Title, DateTimeOffset At, string Text);

/// <summary>
/// Conversations held with other assistants, from the export files those services give their users. Nothing is fetched
/// from a website or read out of a browser; the owner chooses the file, and it stays on this PC.
/// </summary>
public sealed class Chats(Kernel k)
{
    /// <summary>What can honestly be done with each service today.</summary>
    public static readonly object[] Matrix =
    [
        new { service = "ChatGPT", import = "export file (Settings, Data controls, Export)", live = "no", note = "conversations.json or the zip" },
        new { service = "Claude", import = "export file (Settings, Privacy, Export)", live = "through MCP, when you add JARVIS to Claude Desktop or Claude Code", note = "conversations.json or the zip" },
        new { service = "Gemini", import = "Google Takeout, My Activity, Gemini Apps, as JSON", live = "no", note = "Takeout keeps prompts; answers only where Google includes them" },
        new { service = "Any site", import = "the “Save to JARVIS” browser button", live = "no", note = "saves the page you are on, only when you press it" },
    ];

    public (int Added, int Updated, int Skipped) Import(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("That file doesn't exist."); int a = 0, u = 0, s = 0;
        foreach (var json in Files(path)) foreach (var c in Read(json))
        {
            if (c.Text.Trim().Length < 20) { s++; continue; }
            var was = k.Db.Scalar("SELECT text FROM chats WHERE id=$Id", new { c.Id }) as string; if (was == c.Text) { s++; continue; }
            k.Db.Tx(() =>
            {
                k.Db.Exec("DELETE FROM chats_fts WHERE id=$Id", new { c.Id }); k.Db.Exec("INSERT INTO chats VALUES($Id,$Source,$Title,$At,$Text,$now) ON CONFLICT(id) DO UPDATE SET title=$Title, at=$At, text=$Text, imported=$now", new { c.Id, c.Source, c.Title, c.At, c.Text, now = k.Clock.Now });
                k.Db.Exec("INSERT INTO chats_fts(id,title,text) VALUES($Id,$Title,$Text)", c);
            });
            if (was == null) a++; else u++;
        }
        k.Events.Publish("chats.imported", new { file = Path.GetFileName(path), added = a, updated = u }, Origin.Owner, "import"); return (a, u, s);
    }

    static IEnumerable<string> Files(string path)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { yield return File.ReadAllText(path); yield break; }
        using var z = ZipFile.OpenRead(path); long total = 0; // read in memory, so a crafted archive can't write anywhere
        foreach (var e in z.Entries.Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && (e.Name.StartsWith("conversations", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("Activity", StringComparison.OrdinalIgnoreCase) && e.FullName.Contains("Gemini", StringComparison.OrdinalIgnoreCase))))
        {
            if ((total += e.Length) > 1_500_000_000) throw new InvalidDataException("That export is too large."); using var r = new StreamReader(e.Open(), Encoding.UTF8); yield return r.ReadToEnd();
        }
    }

    static DateTimeOffset Unix(double? s) => DateTimeOffset.FromUnixTimeMilliseconds((long)((s ?? 0) * 1000)).ToLocalTime();
    static DateTimeOffset Date(string? s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, out var d) ? d.ToLocalTime() : default;

    public static IEnumerable<Chat> Read(string json)
    {
        using var d = JsonDocument.Parse(json); var root = d.RootElement; var made = new List<Chat>();
        if (root.ValueKind == JsonValueKind.Object && root.Num("itachi") != null) { made.Add(new("page:" + Ids.Hash(root.Str("url") ?? root.Str("title") ?? "")[..20], root.Str("source") ?? "page", root.Str("title") ?? "Saved page", Date(root.Str("at")), string.Join("\n\n", root.GetProperty("messages").EnumerateArray().Select(m => $"{m.Str("role")}: {m.Str("text")}")))); return made; }
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("conversations", out var inner)) root = inner; if (root.ValueKind != JsonValueKind.Array) throw new InvalidDataException("I don't recognise that export.");
        var activity = new List<(DateTimeOffset At, string Text)>();
        foreach (var c in root.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            if (c.TryGetProperty("mapping", out var map) && map.ValueKind == JsonValueKind.Object) made.Add(new("chatgpt:" + (c.Str("conversation_id") ?? c.Str("id")), "ChatGPT", c.Str("title") ?? "Untitled", Unix(c.Num("update_time") ?? c.Num("create_time")), Gpt(c, map)));
            else if (c.TryGetProperty("chat_messages", out var ms)) made.Add(new("claude:" + c.Str("uuid"), "Claude", c.Str("name") is { Length: > 0 } n ? n : "Untitled", Date(c.Str("updated_at")), string.Join("\n\n", ms.EnumerateArray().Select(m => $"{(m.Str("sender") == "human" ? "You" : "Claude")}: {Said(m)}").Where(t => t.Length > 9))));
            else if (c.Str("header") is { } h && h.Contains("Gemini")) activity.Add((Date(c.Str("time")), System.Text.RegularExpressions.Regex.Replace(c.Str("title") ?? "", "^(Prompted|Said) ", "You: ") + (c.TryGetProperty("safeHtmlItem", out var html) ? "\n\nGemini: " + string.Join("\n", html.EnumerateArray().Select(x => System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(x.Str("html") ?? "", "<[^>]+>", " ")))) : "")));
        }
        // Takeout lists single prompts without conversations, so a day is the honest unit.
        made.AddRange(activity.Where(x => x.At != default).GroupBy(x => x.At.Date).Select(g => new Chat($"gemini:{g.Key:yyyy-MM-dd}", "Gemini", $"Gemini on {g.Key:d MMMM yyyy}", g.Max(x => x.At), string.Join("\n\n", g.OrderBy(x => x.At).Select(x => x.Text)))));
        if (made.Count == 0 && root.GetArrayLength() > 0) throw new InvalidDataException("I don't recognise that export."); return made;
    }
    static string Said(JsonElement m) => m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array && string.Join("\n", c.EnumerateArray().Where(x => x.Str("type") == "text").Select(x => x.Str("text"))) is { Length: > 0 } t ? t : m.Str("text") ?? "";
    /// <summary>An export holds every edited branch; the one the owner ended on is found by walking back from the last message.</summary>
    static string Gpt(JsonElement c, JsonElement map)
    {
        var path = new List<string>(); var at = c.Str("current_node"); if (at == null) at = map.EnumerateObject().LastOrDefault().Value is { ValueKind: JsonValueKind.Object } l ? l.Str("id") : null;
        for (int i = 0; at != null && i < 5000 && map.TryGetProperty(at, out var n); i++, at = n.Str("parent"))
        {
            if (!n.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("author", out var a) || !m.TryGetProperty("content", out var b) || !b.TryGetProperty("parts", out var ps)) continue;
            var t = string.Join("\n", ps.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString())).Trim(); if (t.Length > 0 && a.Str("role") is "user" or "assistant" && t.Length > 0) path.Add($"{(a.Str("role") == "user" ? "You" : "ChatGPT")}: {t}");
        }
        path.Reverse(); return string.Join("\n\n", path);
    }

    public List<(string Id, string Source, string Title, DateTimeOffset At, string Piece)> Search(string q, int limit = 6)
    {
        var terms = Memory.Norm(q).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length > 2).Take(10).Select(t => $"\"{t}\"*").ToArray(); if (terms.Length == 0) return [];
        return k.Db.Query("SELECT c.id,c.source,c.title,c.at,snippet(chats_fts,2,'','',' … ',48) piece FROM chats_fts JOIN chats c ON c.id=chats_fts.id WHERE chats_fts MATCH $q ORDER BY bm25(chats_fts,0,4,1) LIMIT $limit", new { q = string.Join(" OR ", terms), limit }, r => (r.Str("id"), r.Str("source"), r.Str("title"), r.Time("at"), r.Str("piece")));
    }
    public string? Open(string id) => k.Db.Scalar("SELECT text FROM chats WHERE id=$id", new { id }) as string;
    public bool Forget(string id) { k.Db.Exec("DELETE FROM chats_fts WHERE id=$id", new { id }); return k.Db.Exec("DELETE FROM chats WHERE id=$id", new { id }) > 0; }
    public List<object> Counts() => k.Db.Query<object>("SELECT source, COUNT(*) n, MAX(at) last FROM chats GROUP BY source", null, r => new { source = r.Str("source"), conversations = r.Int("n"), last = r.Time("last") });

    public IEnumerable<Tool> Tools() =>
    [
        new("chat_search", "Search the owner's earlier conversations with ChatGPT, Claude and Gemini that they imported.", new { type = "object", properties = new { query = new { type = "string" } }, required = new[] { "query" } }, (a, _) => { var f = Search(a.Str("query") ?? ""); return Task.FromResult(f.Count == 0 ? "No imported conversation mentions that." : string.Join("\n", f.Select(x => $"[{x.Id}] {x.Source}, {x.At.LocalDateTime:d MMM yyyy}, “{x.Title}”: {x.Piece}"))); }),
        new("chat_read", "Read one earlier conversation by the id chat_search gave.", new { type = "object", properties = new { id = new { type = "string" } }, required = new[] { "id" } }, (a, _) => Task.FromResult(Open(a.Str("id") ?? "") is { } t ? t.Length > 7000 ? t[..3000] + "\n…\n" + t[^4000..] : t : "No such conversation.")),
    ];
}
