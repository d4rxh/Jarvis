using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core;
using Jarvis.Core.Store;

namespace Jarvis.Service;

public sealed record Tool(string Name, string What, object Parameters, Func<JsonElement, CancellationToken, Task<string>> Run, Func<bool>? Ready = null);
public sealed record Thought(string Text, int Steps, double Ms, string Provider, bool Deep, bool Tainted);

/// <summary>A place that can think. Everything above this line is the same whichever one answers.</summary>
public interface IMind
{
    string Id { get; }
    bool Private { get; }
    bool Available { get; }
    Task<JsonElement> Chat(JsonArray messages, JsonArray? tools, bool deep, int maxTokens, JsonNode? schema, CancellationToken c);
    /// <summary>The same, but the answer has to be a tool call. A mind that can't be held to that just answers.</summary>
    Task<JsonElement> Must(JsonArray messages, JsonArray tools, bool deep, int maxTokens, CancellationToken c) => Chat(messages, tools, deep, maxTokens, null, c);
}

/// <summary>Kills child processes with this one, even if it crashes, so a model never outlives JARVIS.</summary>
static class Leash
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint CreateJobObjectW(nint a, string? n);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(nint j, int c, ref INFO i, int s);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(nint j, nint p);
    [StructLayout(LayoutKind.Sequential)] struct INFO { public long A, B; public uint Flags; public nuint Min, Max; public uint Active; public nuint Affinity; public uint Pri, Sch; public ulong I1, I2, I3, I4, I5, I6; public nuint M1, M2, M3, M4; }
    static readonly nint Job = Make();
    static nint Make() { var j = CreateJobObjectW(0, null); var i = new INFO { Flags = 0x2000 }; SetInformationJobObject(j, 9, ref i, Marshal.SizeOf<INFO>()); return j; }
    public static void Hold(Process p) => AssignProcessToJobObject(Job, p.Handle);
}

/// <summary>Gemma on this PC's own GPU, through llama.cpp. Loaded when first needed, unloads its memory when idle, and leaves entirely for games and recordings.</summary>
public sealed class LocalMind(Settings settings) : IMind, IDisposable
{
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(6) }; readonly SemaphoreSlim _gate = new(1); readonly string _key = Ids.New("k"); Process? _p; int _port; long _used;
    public string Id => "local";
    public bool Private => true;
    static string Exe => Path.Combine(Paths.Models, "bin", "llama", "llama-server.exe");
    /// <summary>On a hard disk the first load after a restart takes about a minute, so the owner may keep the file on a faster drive.</summary>
    string Model => settings.Get("mind.path") is { Length: > 0 } own && File.Exists(own) ? own : Installed(settings.Get("mind.size")) ?? Path.Combine(Paths.Models, Parts.Large);
    /// <summary>The size the owner chose, or the largest that is here.</summary>
    static string? Installed(string? size) => new[] { size switch { "small" => Parts.Small, "medium" => Parts.Medium, _ => Parts.Large }, Parts.Large, Parts.Medium, Parts.Small }.Select(p => Path.Combine(Paths.Models, p)).FirstOrDefault(File.Exists);
    /// <summary>Lets go of the loaded model, so that a changed choice takes effect with the next question.</summary>
    public void Reload() => Stop();
    public event Action? Loading;
    /// <summary>Loading right now, which the owner should hear about rather than wonder.</summary>
    public bool Starting { get; private set; }
    public bool Available => settings.Flag("mind.local", true) && File.Exists(Exe) && File.Exists(Model);
    public bool Running => _p is { HasExited: false };
    public string? Suspended { get; private set; }
    public double? LoadMs { get; private set; }

    public async Task Ready(CancellationToken c)
    {
        if (Suspended is { } why) throw new InvalidOperationException($"I've handed the graphics card back because {why}. Ask me again afterwards.");
        await _gate.WaitAsync(c);
        try
        {
            Volatile.Write(ref _used, Environment.TickCount64); if (Running) return; if (!Available) throw new InvalidOperationException("The local model isn't installed."); Starting = true; Loading?.Invoke();
            var l = new TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); _port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); var w = Stopwatch.StartNew();
            var i = new ProcessStartInfo(Exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(Exe)!, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-m", Model, "-ngl", "99", "-c", ((int)settings.Number("mind.context", 16384)).ToString(), "-fa", "on", "-ctk", "q8_0", "-ctv", "q8_0", "-np", "1", "--cache-ram", "0", "--sleep-idle-seconds", ((int)Profile.Sleep(settings)).ToString(), "--host", "127.0.0.1", "--port", _port.ToString(), "--jinja", "--no-webui" }) i.ArgumentList.Add(a);
            i.Environment["LLAMA_API_KEY"] = _key; // other programs on this PC can't use it
            _p = Process.Start(i)!; Leash.Hold(_p); _p.PriorityClass = ProcessPriorityClass.BelowNormal; _p.ErrorDataReceived += (_, _) => { }; _p.OutputDataReceived += (_, _) => { }; _p.BeginErrorReadLine(); _p.BeginOutputReadLine();
            while (w.Elapsed < TimeSpan.FromMinutes(4))
            {
                c.ThrowIfCancellationRequested(); if (_p.HasExited) throw new InvalidOperationException($"The local model stopped while loading (code {_p.ExitCode}).");
                try { if ((await _http.GetAsync($"http://127.0.0.1:{_port}/health", c)).IsSuccessStatusCode) { LoadMs = w.Elapsed.TotalMilliseconds; Log.Info($"local model ready in {LoadMs:0} ms"); return; } } catch (HttpRequestException) { }
                await Task.Delay(150, c);
            }
            Stop(); throw new TimeoutException("The local model took too long to load.");
        }
        finally { Starting = false; _gate.Release(); }
    }

    /// <summary>Loads ahead of need, quietly. Does nothing in eco, while the graphics card is lent out, or when it is already here.</summary>
    public void Warm() { if (Running || Suspended != null || !Available || settings.Get("profile", "balanced") == "eco") return; _ = Task.Run(async () => { try { await Ready(default); } catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException) { Log.Info("warming up: " + e.Message); } }); }

    public Task<JsonElement> Chat(JsonArray messages, JsonArray? tools, bool deep, int maxTokens, JsonNode? schema, CancellationToken c) => Chat(messages, tools, deep, maxTokens, schema, false, c);
    public Task<JsonElement> Must(JsonArray messages, JsonArray tools, bool deep, int maxTokens, CancellationToken c) => Chat(messages, tools, deep, maxTokens, null, true, c);
    async Task<JsonElement> Chat(JsonArray messages, JsonArray? tools, bool deep, int maxTokens, JsonNode? schema, bool must, CancellationToken c)
    {
        await Ready(c);
        var body = new JsonObject { ["messages"] = messages.DeepClone(), ["max_tokens"] = maxTokens, ["temperature"] = deep ? .6 : .35, ["top_p"] = .95, ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = deep } };
        if (tools is { Count: > 0 }) body["tools"] = tools.DeepClone(); if (must) body["tool_choice"] = "required";
        if (schema != null) body["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "answer", ["strict"] = true, ["schema"] = schema.DeepClone() } };
        using var q = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/v1/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") }; q.Headers.Authorization = new("Bearer", _key);
        using var r = await _http.SendAsync(q, c); var d = await r.Content.ReadFromJsonAsync<JsonElement>(c);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException("The local model refused the request: " + (d.TryGetProperty("error", out var e) ? e.Str("message") : r.StatusCode.ToString()));
        Volatile.Write(ref _used, Environment.TickCount64); return d;
    }

    /// <summary>Gives the GPU back completely. Called for games and recordings, and after long idleness.</summary>
    public void Suspend(string? why) { Suspended = why; if (why != null) Stop(); }
    public void Trim(TimeSpan idle) { if (Running && Environment.TickCount64 - Volatile.Read(ref _used) > idle.TotalMilliseconds) { Stop(); Log.Info("local model released after idling"); } }
    void Stop() { var p = _p; _p = null; if (p is { HasExited: false }) { p.Kill(); p.WaitForExit(4000); } p?.Dispose(); }
    public void Dispose() { Stop(); _http.Dispose(); }
}

/// <summary>Chooses who thinks, runs the tool loop, and falls back when someone can't.</summary>
public sealed partial class Cortex(IEnumerable<IMind> minds, Settings settings, Usage usage)
{
    readonly List<IMind> _minds = [.. minds];
    public bool Available(bool privateOnly = false) => _minds.Any(m => m.Available && (m.Private || !privateOnly));

    /// <summary>Private material stays on this PC. Only work without it may go to a cloud model, and only if the owner turned that on.</summary>
    IEnumerable<IMind> Order(bool privateOnly) => _minds.Where(m => m.Available && (m.Private || !privateOnly)).OrderBy(m => settings.Get("mind.prefer", "local") is var first && (m.Id == first || first == "cloud" && m.Id != "local") ? 0 : 1);

    [System.Text.RegularExpressions.GeneratedRegex(@"<\|?/?tool_(call|response)\|?>.*?(<\|?/?tool_(call|response)\|?>|$)|\bcall:\w+\{[^}]*\}", System.Text.RegularExpressions.RegexOptions.Singleline)] private static partial System.Text.RegularExpressions.Regex Leak();
    static string Cut(string s, int n) => s.Length <= n ? s : s[..n] + " …(shortened)";

    public async Task<Thought> Think(string system, IEnumerable<(string Role, string Text)> talk, IReadOnlyList<Tool> tools, bool deep, bool privateOnly, Action<string>? step, CancellationToken c, int maxSteps = 18, Func<string, bool>? taints = null, bool must = false)
    {
        var w = Stopwatch.StartNew(); Exception? last = null;
        foreach (var m in Order(privateOnly))
        {
            var msgs = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } }; foreach (var (r, t) in talk) msgs.Add(new JsonObject { ["role"] = r, ["content"] = t });
            var specs = new JsonArray(); foreach (var t in tools) specs.Add(new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.What, ["parameters"] = JsonSerializer.SerializeToNode(t.Parameters, Json.Options) } });
            var steps = 0; var leaks = 0; var tainted = false; var acted = false; var seen = new Dictionary<string, int>();
            try
            {
                while (true)
                {
                    c.ThrowIfCancellationRequested();
                    var d = must && steps == 0 ? await m.Must(msgs, specs, deep, deep ? 3000 : 900, c) : await m.Chat(msgs, steps < maxSteps ? specs : null, deep, deep ? 3000 : 900, null, c); var msg = d.GetProperty("choices")[0].GetProperty("message"); if (m.Id == "local") usage.Add("local", (long)(d.GetProperty("usage").Num("prompt_tokens") ?? 0), (long)(d.GetProperty("usage").Num("completion_tokens") ?? 0));
                    if (!msg.TryGetProperty("tool_calls", out var calls) || calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() == 0)
                    {
                        // Now and then a small model writes its tool call out as words. Nobody should ever see or hear that.
                        var said = msg.Str("content") ?? ""; if (Leak().IsMatch(said) && leaks++ < 2) { Log.Info("a tool call came out as text; asked again"); msgs.Add(new JsonObject { ["role"] = "user", ["content"] = "[Check, not from the owner] That tool call was written as text, so it did not run. Make it as a real tool call, or answer in plain words." }); continue; }
                        return new(Leak().Replace(said, "").Trim(), steps, w.Elapsed.TotalMilliseconds, m.Id, deep, tainted);
                    }
                    var assistantMsg = new JsonObject { ["role"] = "assistant", ["tool_calls"] = JsonNode.Parse(calls.GetRawText()) };
                    if (msg.Str("content") is { Length: > 0 } assistantText) assistantMsg["content"] = assistantText;
                    msgs.Add(assistantMsg);
                    foreach (var call in calls.EnumerateArray())
                    {
                        var f = call.GetProperty("function"); var name = f.Str("name") ?? ""; var raw = f.Str("arguments") ?? "{}"; steps++; string result;
                        var tool = tools.FirstOrDefault(t => t.Name == name); var sig = name + raw; seen[sig] = seen.GetValueOrDefault(sig) + 1;
                        if (tool == null) result = "There is no such tool.";
                        else if (seen[sig] > 2) result = "You already did exactly this twice. Use what you have or explain what is missing.";
                        else
                        {
                            step?.Invoke(name); acted = true;
                            try { using var a = JsonDocument.Parse(raw.Length == 0 ? "{}" : raw); result = await tool.Run(a.RootElement.Clone(), c); }
                            catch (OperationCanceledException) { throw; }
                            catch (JsonException) { result = "The arguments were not valid JSON."; }
                            catch (Exception e) { result = "Failed: " + e.Message; }
                            if (taints?.Invoke(name) == true) tainted = true;
                        }
                        msgs.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = call.Str("id") ?? "", ["content"] = Cut(result, 7000) });
                    }
                }
            }
            catch (OperationCanceledException) when (c.IsCancellationRequested) { throw; }
            // Once something has been done, starting over with another model could do it twice.
            catch (Exception e) when (!acted) { Log.Info($"{m.Id} could not answer: {e.Message}"); last = e; }
        }
        throw last ?? new InvalidOperationException("No thinking model is available right now.");
    }

    /// <summary>Asks for data in an exact shape. Used for extraction, where the answer is checked by code afterwards.</summary>
    public async Task<JsonElement> Extract(string system, string text, object schema, bool privateOnly, CancellationToken c, bool deep = false)
    {
        Exception? last = null;
        // Deep thought can use up its whole allowance before the answer starts, so a second, plainer attempt follows on the same model.
        foreach (var (m, hard) in Order(privateOnly).SelectMany(m => deep ? new[] { (m, true), (m, false) } : [(m, false)]))
            try
            {
                var msgs = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = text } };
                var d = await m.Chat(msgs, null, hard, hard ? 6500 : 2600, JsonSerializer.SerializeToNode(schema, Json.Options), c); if (m.Id == "local") usage.Add("local", (long)(d.GetProperty("usage").Num("prompt_tokens") ?? 0), (long)(d.GetProperty("usage").Num("completion_tokens") ?? 0));
                var s = d.GetProperty("choices")[0].GetProperty("message").Str("content") ?? ""; int a = s.IndexOfAny(['{', '[']), b = s.LastIndexOfAny(['}', ']']); if (a < 0 || b <= a) throw new InvalidDataException("My thinking ran out of room before the answer. Try a narrower question."); return Json.Read<JsonElement>(s[a..(b + 1)]);
            }
            catch (OperationCanceledException) when (c.IsCancellationRequested) { throw; }
            catch (Exception e) { Log.Info($"{m.Id} could not extract: {e.Message}"); last = e; }
        throw last ?? new InvalidOperationException("No thinking model is available right now.");
    }
}
