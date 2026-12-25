using System.IO.Compression;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Service;

namespace Jarvis.Tests;

public class ChatTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-chat-" + Guid.NewGuid().ToString("n")); readonly Kernel k;
    public ChatTests() { Directory.CreateDirectory(_dir); k = new(Path.Combine(_dir, "data"), minds: _ => [new Scripted("local")]); }
    public void Dispose() { k.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }
    string Put(string name, object o) { var f = Path.Combine(_dir, name); File.WriteAllText(f, o as string ?? Json.Write(o)); return f; }
    static object Node(string id, string? parent, string role, string text) => new { id, parent, message = new { author = new { role }, content = new { content_type = "text", parts = new[] { text } } } };

    [Fact] public void ChatGPT_exports_keep_only_the_branch_that_was_used()
    {
        var map = new Dictionary<string, object> { ["r"] = new { id = "r", parent = (string?)null, message = (object?)null }, ["a"] = Node("a", "r", "user", "How do I quantize a model?"), ["b1"] = Node("b1", "a", "assistant", "Abandoned answer about pruning"), ["b2"] = Node("b2", "a", "assistant", "Use a Q4 format for sixteen gigabytes") };
        var f = Put("conversations.json", new[] { new { title = "Quantization help", conversation_id = "c1", update_time = 1780000000.5, current_node = "b2", mapping = map } }); Assert.Equal((1, 0, 0), k.Chats.Import(f)); Assert.Equal((0, 0, 1), k.Chats.Import(f)); var h = Assert.Single(k.Chats.Search("quantize")); Assert.Equal("ChatGPT", h.Source); var t = k.Chats.Open(h.Id)!; Assert.Contains("Q4", t); Assert.DoesNotContain("pruning", t); Assert.StartsWith("You:", t);
    }

    [Fact] public void Claude_zip_gemini_takeout_and_saved_pages_are_read()
    {
        var z = Path.Combine(_dir, "claude.zip"); using (var a = ZipFile.Open(z, ZipArchiveMode.Create)) { using var w = new StreamWriter(a.CreateEntry("../../conversations.json").Open()); w.Write(Json.Write(new[] { new { uuid = "u1", name = "Thumbnail ideas", updated_at = "2026-11-02T10:00:00Z", chat_messages = new[] { new { sender = "human", text = "", content = new[] { new { type = "text", text = "Ideas for a thumbnail about agents?" } } }, new { sender = "assistant", text = "", content = new[] { new { type = "text", text = "Show the agent's cursor." } } } } } })); }
        Assert.Equal(1, k.Chats.Import(z).Added); Assert.Contains("cursor", k.Chats.Open("claude:u1")); Assert.False(File.Exists(Path.GetFullPath(Path.Combine(_dir, "../../conversations.json"))));
        Put("MyActivity.json", new[] { new { header = "Gemini Apps", title = "Prompted best microphone for voiceover", time = "2026-12-01T09:00:00Z" }, new { header = "Gemini Apps", title = "Prompted same but under 5000 rupees", time = "2026-12-01T09:05:00Z" } }); Assert.Equal(1, k.Chats.Import(Path.Combine(_dir, "MyActivity.json")).Added); Assert.Contains("microphone", k.Chats.Search("microphone")[0].Piece);
        Put("page.json", new { itachi = 1, url = "https://x.example/c/1", title = "Saved", source = "x.example", at = "2026-12-02T09:00:00Z", messages = new[] { new { role = "user", text = "a saved question about kerning" } } }); Assert.Equal(1, k.Chats.Import(Path.Combine(_dir, "page.json")).Added);
    }

    [Fact] public void An_unknown_file_is_refused_and_forgetting_is_complete() { Assert.Throws<InvalidDataException>(() => k.Chats.Import(Put("x.json", new[] { new { hello = 1 } }))); k.Chats.Import(Put("p.json", new { itachi = 1, title = "T", messages = new[] { new { role = "user", text = "something private about zebras" } } })); var h = k.Chats.Search("zebras")[0]; Assert.True(k.Chats.Forget(h.Id)); Assert.Empty(k.Chats.Search("zebras")); }

    [Fact] public async Task Other_assistants_get_nothing_until_allowed_and_never_the_powerful_tools()
    {
        Assert.Throws<InvalidOperationException>(() => Tools.Agents(k)); k.Settings.Set("mcp", "true", Origin.Owner); var t = Tools.Agents(k); Assert.Contains(t, x => x.Name == "plan_read"); Assert.DoesNotContain(t, x => x.Name is "press" or "type_text" or "page_open" or "mail_read" or "mail_draft" or "app_open" or "window_controls");
        await t.First(x => x.Name == "task_add").Run(Json.Element(new { title = "From another assistant" }), default); Assert.Contains(k.Guardian.History(), h => h.Capability == "task.write" && h.Origin == Origin.Model);
    }
}
