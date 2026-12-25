using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core;
using Jarvis.Core.Store;
using Jarvis.Service;
using Xunit;

namespace Jarvis.Tests;

/// <summary>What a stranger's copy needs: their own AI key, and downloads that can be trusted. Every service here is a stand-in on this PC.</summary>
public sealed class PublicTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-public-" + Guid.NewGuid().ToString("n")); readonly string _models = Paths.Models; readonly HttpListener _web = new(); readonly int _port;
    readonly List<(string Path, string? Auth, JsonNode? Body)> _asked = []; Func<HttpListenerContext, JsonNode?, Task>? _answer; readonly Kernel k;

    public PublicTests()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); _port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); _web.Prefixes.Add($"http://127.0.0.1:{_port}/"); _web.Start(); _ = Task.Run(Serve);
        k = new Kernel(Path.Combine(_dir, "data"), minds: k => [k.Cloud]); Paths.Models = Path.Combine(_dir, "models"); Set("cloud.provider", "custom"); Set("cloud.url", $"http://127.0.0.1:{_port}/v1"); Set("cloud.model.custom", "test-model"); Set("mind.cloud", "true");
    }
    public void Dispose() { k.Dispose(); _web.Close(); Paths.Models = _models; try { Directory.Delete(_dir, true); } catch (IOException) { } }
    void Set(string key, string v) => k.Settings.Set(key, v, Origin.Owner);
    async Task Serve()
    {
        while (_web.IsListening)
            try
            {
                var c = await _web.GetContextAsync(); JsonNode? b = null; if (c.Request.HasEntityBody) b = JsonNode.Parse(await new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEndAsync()); lock (_asked) _asked.Add((c.Request.Url!.AbsolutePath, c.Request.Headers["Authorization"], b));
                _ = Task.Run(async () => { try { await _answer!(c, b); c.Response.Close(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { } });
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
    }
    static async Task Json_(HttpListenerContext c, object o, int code = 200) { c.Response.StatusCode = code; var b = Encoding.UTF8.GetBytes(Json.Write(o)); c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(b); }
    static object Says(string t) => new { choices = new[] { new { message = new { role = "assistant", content = t } } }, usage = new { prompt_tokens = 5, completion_tokens = 3 } };

    [Fact] public async Task A_key_is_sent_only_as_a_header_and_the_answer_is_counted()
    {
        k.Secrets.Set("ai.custom", "secret-1234567890"); _answer = (c, _) => Json_(c, Says("Four.")); var t = await k.Cortex.Think("Be brief.", [("user", "2+2?")], [], false, false, null, default); Assert.Equal("Four.", t.Text); Assert.Equal("custom", t.Provider);
        Assert.Equal("Bearer secret-1234567890", _asked[0].Auth); Assert.DoesNotContain("secret-1234567890", _asked[0].Body!.ToJsonString()); Assert.Equal("test-model", (string?)_asked[0].Body!["model"]); Assert.Equal(1, k.Usage.Requests("custom"));
    }

    [Fact] public async Task An_option_the_service_refuses_is_left_out_and_not_tried_again()
    {
        _answer = (c, b) => b!["reasoning_effort"] != null ? Json_(c, new { error = new { message = "Unsupported parameter: 'reasoning_effort'" } }, 400) : b["max_tokens"] != null ? Json_(c, new { error = new { message = "Use 'max_completion_tokens' instead of max_tokens" } }, 400) : Json_(c, Says("Yes."));
        Assert.Equal("Yes.", (await k.Cortex.Think("s", [("user", "q")], [], false, false, null, default)).Text); Assert.Equal(3, _asked.Count); await k.Cortex.Think("s", [("user", "q")], [], false, false, null, default); Assert.Equal(4, _asked.Count);
    }

    [Fact] public async Task A_service_without_schemas_is_told_the_shape_in_words()
    {
        _answer = (c, b) => b!["response_format"] != null ? Json_(c, new { error = new { message = "response_format is not supported" } }, 400) : Json_(c, Says("Sure: {\"n\": 4}")); var r = await k.Cortex.Extract("Count.", "four", new { type = "object", properties = new { n = new { type = "integer" } } }, false, default);
        Assert.Equal(4, r.Num("n")); Assert.Contains("integer", (string)_asked[1].Body!["messages"]![0]!["content"]!);
    }

    [Theory] [InlineData(401, "refused the key")] [InlineData(402, "no credit")] [InlineData(404, "doesn't know that model")] [InlineData(429, "limit is reached")] [InlineData(503, "problem of its own")]
    public async Task Refusals_are_explained_and_never_repeat_a_key(int code, string expected)
    {
        k.Secrets.Set("ai.custom", "sk-abcdef1234567890"); _answer = (c, _) => Json_(c, new { error = new { message = "Bad key sk-abcdef1234567890 given" } }, code); var e = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Cloud.Try("custom", default)); Assert.Contains(expected, e.Message); Assert.DoesNotContain("abcdef", e.Message);
    }

    [Fact] public async Task Private_work_goes_online_only_when_the_owner_said_so()
    {
        Set("cloud.provider", "openai"); k.Secrets.Set("ai.openai", "x"); Set("cloud.model.openai", "m"); Assert.True(k.Cortex.Available()); Assert.False(k.Cortex.Available(true)); Assert.True(CloudMind.Away(k.Settings));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Cortex.Think("s", [("user", "q")], [], false, true, null, default)); Set("cloud.private", "true"); Assert.True(k.Cortex.Available(true)); Assert.False(CloudMind.Away(k.Settings));
        Set("cloud.private", "false"); Set("cloud.provider", "custom"); Assert.True(k.Cortex.Available(true)); Assert.False(CloudMind.Away(k.Settings)); // a server on this PC
        Set("cloud.url", "https://example.com/v1"); Assert.False(k.Cortex.Available(true)); Assert.True(CloudMind.Away(k.Settings));
    }

    [Fact] public async Task A_key_is_never_sent_over_an_open_connection() { Set("cloud.url", "http://example.com/v1"); k.Secrets.Set("ai.custom", "x"); await Assert.ThrowsAsync<ArgumentException>(() => k.Cloud.Try("custom", default)); await Assert.ThrowsAsync<ArgumentException>(() => k.Cloud.Models("custom", default)); }

    [Fact] public async Task The_daily_limit_holds() { _answer = (c, _) => Json_(c, Says("ok")); Set("cloud.day", "2"); for (int i = 0; i < 2; i++) await k.Cortex.Think("s", [("user", "q")], [], false, false, null, default); Assert.False(k.Cortex.Available()); }

    [Fact] public async Task The_list_of_models_comes_from_the_service() { _answer = (c, _) => Json_(c, new { data = new[] { new { id = "chat-a" }, new { id = "chat-b" } } }); var r = Json.Element(await k.Cloud.Models("custom", default)); Assert.Equal(2, r.GetProperty("models").GetArrayLength()); Assert.Equal("/v1/models", _asked[0].Path); }

    [Theory]
    [InlineData("gemini", """{"data":[{"id":"models/gemini-embedding-001"},{"id":"models/gemini-pro-x"},{"id":"models/gemini-flash-latest"}]}""", "gemini-flash-latest")]
    [InlineData("openai", """{"data":[{"id":"gpt-4-mini","created":1},{"id":"gpt-9-mini","created":9},{"id":"gpt-9-realtime","created":10},{"id":"whisper-1","created":11}]}""", "gpt-9-mini")]
    [InlineData("anthropic", """{"data":[{"id":"claude-opus-9"},{"id":"claude-sonnet-9"},{"id":"claude-sonnet-8"}]}""", "claude-sonnet-9")]
    [InlineData("openrouter", """{"data":[{"id":"a/no-tools:free","supported_parameters":["temperature"]},{"id":"b/paid","supported_parameters":["tools"]},{"id":"c/good:free","supported_parameters":["tools"]}]}""", "c/good:free")]
    public void A_sensible_model_is_suggested(string who, string json, string best) { var (all, b) = CloudMind.Pick(who, json); Assert.Equal(best, b); Assert.DoesNotContain(all, m => m.Contains("embedding") || m.Contains("whisper") || m.Contains("no-tools") || m.Contains("realtime")); }

    [Fact] public void What_the_owner_does_is_theirs_to_say() { Assert.Equal("", k.Assistant.About); Set("about", "a baker in Pune."); Assert.Equal(": a baker in Pune", k.Assistant.About); }

    [Fact] public async Task The_original_eye_is_never_called_a_Sharingan()
    {
        Assert.Contains("Sharingan", (await k.Assistant.Ask("deep focus on", "text", false)).Text); await k.Assistant.Ask("deep focus off", "text", false); Set("eye", "original");
        Assert.Equal("Deep focus.", (await k.Assistant.Ask("deep focus on", "text", false)).Text); Assert.True(k.Assistant.Mangekyo); await k.Assistant.Ask("deep focus off", "text", false); Assert.False(k.Assistant.Mangekyo);
    }

    // ---- downloads

    static string Sum(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    (Parts Parts, byte[] File, byte[] Zip) Shop(string? wrong = null)
    {
        var file = RandomNumberGenerator.GetBytes(900_000); var m = new MemoryStream(); using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) { using var s = z.CreateEntry("inner/run.exe").Open(); s.Write(file, 0, 1000); } var zip = m.ToArray(); var at = $"http://127.0.0.1:{_port}/";
        var shared = new Piece(at + "tool.zip", zip.Length, Sum(zip), "bin/tool", "bin/tool/inner/run.exe"); return (new(list: [new("a", "A", "", "", [shared, new(at + "big.bin", file.Length, wrong ?? Sum(file), "llm/big.bin")]), new("b", "B", "", "", [shared])]), file, zip);
    }
    static Func<HttpListenerContext, JsonNode?, Task> Files(byte[] file, byte[] zip, Func<bool>? cut = null) => async (c, _) =>
    {
        var b = c.Request.Url!.AbsolutePath.EndsWith(".zip") ? zip : file; var from = c.Request.Headers["Range"] is { } r ? int.Parse(r.Split('=', '-')[1]) : 0; if (from > 0) c.Response.StatusCode = 206; c.Response.ContentLength64 = b.Length - from;
        if (b == file && cut?.Invoke() == true) { await c.Response.OutputStream.WriteAsync(b.AsMemory(from, (b.Length - from) / 2)); await c.Response.OutputStream.FlushAsync(); c.Response.Abort(); return; } await c.Response.OutputStream.WriteAsync(b.AsMemory(from));
    };
    static JsonElement One(Parts p, string id) => Json.Element(p.Report()).GetProperty("parts").EnumerateArray().First(x => x.Str("id") == id);

    // Made with the reference bzip2: runs of every awkward length, then a second file straight after the first.
    const string Squeezed = "QlpoOTFBWSZTWfepABYAAjvAgfiIAAEAgAAYIABQgBgFSTRNPTN1LrmckSyIM4RB2oRBmXMb71cjV1uo0qoILeF3JFOFCQ96kAFgQlpoMTFBWSZTWe3ga8wAAAF/////////////////////////////////////////////sAFgAS//9VVQJgJgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACTAATAAEwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAASYACYAAmAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAH9QFAkDQRBX/IMg6EIShSFoY/9DUOQ9EERRJE0URVFkXRhGUaRtHEdR5H0gSFIkjSRJUmSdKEpSpK0sS1LkvTBMUyTNNE1TZN04TlOk7TxPU+T9QFBUJQ1EUVRlHUhSVKUtTFNU5T1QVFUlTVRVVWVdWFZVpW1cV1XlfWBYViWNZFlWZZ1oWlalrWxbVuW9cFxXJc10XVdl3XheV6XtfF9X5f2AYFgmDYRhWGYdiGJYpi2MY1jmPZBkWSZNlGVZZl2YZlmmbZxnWeZ9oGhaJo2kaVpmnahqWqatrGta5r2wbFsmzbRtW2bduG5bpu28b1vm/cBwXCcNxHFcZx3IclynLcxzXOc90HRdJ03UdV1nXdh2Xadt3Hdd533geF4njeR5Xmed6Hpep63se17nvfB8XyfN9H1fZ934fl+n7fx/X+F3JFOFCQ7eBrzAA==";
    static byte[] Open(byte[] b) { using var z = new Bunzip(new MemoryStream(b)); var o = new MemoryStream(); z.CopyTo(o, 777); return o.ToArray(); }

    [Fact] public void Bzip2_files_open_without_any_help_from_Windows()
    {
        var b = Convert.FromBase64String(Squeezed); var o = Open(b); Assert.Equal(73592, o.Length); Assert.Equal("b9ad70a008e20e6318f81f7955b618bebeb884e5e24d3dbffc22a06213325cc4", Sum(o));
        Assert.Throws<InvalidDataException>(() => Open(b[..^9])); Assert.Throws<InvalidDataException>(() => Open("not one"u8.ToArray())); var bad = 0; for (int i = 4; i < b.Length; i += 3) { var x = (byte[])b.Clone(); x[i] ^= 16; try { Assert.Equal(o, Open(x)); } catch (InvalidDataException) { bad++; } } Assert.True(bad > 100); // a few bits are padding and change nothing; wrong bytes must never come out
    }

    [Fact] public async Task A_broken_download_continues_and_is_checked_before_use()
    {
        var (p, file, zip) = Shop(); var n = 0; _answer = Files(file, zip, () => n++ == 0); await p.Get("a"); Assert.Null(One(p, "a").Str("failed")); Assert.True(One(p, "a").Bool("installed")); Assert.Equal(file, File.ReadAllBytes(Path.Combine(Paths.Models, "llm", "big.bin"))); Assert.Equal(2, n); Assert.Empty(Directory.GetFiles(Path.Combine(Paths.Models, "tmp")));
        p.Remove("a"); Assert.False(One(p, "a").Bool("installed")); Assert.True(One(p, "b").Bool("installed")); p.Remove("b"); Assert.False(File.Exists(Path.Combine(Paths.Models, "bin", "tool", "inner", "run.exe")));
    }

    [Fact] public async Task A_file_that_is_not_the_expected_one_is_thrown_away() { var (p, file, zip) = Shop(new string('0', 64)); _answer = Files(file, zip); await p.Get("a"); Assert.Contains("isn't the file I expected", One(p, "a").Str("failed")); Assert.False(File.Exists(Path.Combine(Paths.Models, "llm", "big.bin"))); Assert.Empty(Directory.GetFiles(Path.Combine(Paths.Models, "tmp"))); }

    [Fact] public void Every_published_download_has_a_fingerprint_and_comes_from_its_publisher() { foreach (var x in Parts.Standard.SelectMany(p => p.Pieces)) { Assert.Matches("^[0-9a-f]{64}$", x.Sha256); Assert.Matches("^https://(github\\.com/(ggml-org|k2-fsa)|huggingface\\.co/(google|ggerganov))/", x.Url); Assert.True(x.Size > 1_000_000); } }
}
