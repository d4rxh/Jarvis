using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core;
using Jarvis.Core.Store;
using Jarvis.Service;

namespace Jarvis.Voice;

/// <summary>Lets a new connection continue an earlier conversation. Handles belong to one model and last two hours.</summary>
public sealed class Continuity { public string? Handle, Model; public DateTime At; public string? For(string model) => Model == model && Handle != null && DateTime.UtcNow - At < TimeSpan.FromMinutes(110) ? Handle : null; }

public sealed class LiveClosed(string why, bool quota = false) : Exception(why) { public bool Quota => quota; }

/// <summary>
/// One native audio conversation with Gemini Live. It carries sound and words only: every action the model asks for
/// comes back here as a request, and is answered by JARVIS's own tools behind the guardian.
/// </summary>
public sealed class LiveSession(Secrets secrets, Settings settings, Usage usage, string model, Continuity memory, string? endpoint = null) : IDisposable
{
    const string Google = "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";
    ClientWebSocket? _ws; readonly SemaphoreSlim _send = new(1); CancellationTokenSource _stop = new(); readonly Dictionary<string, CancellationTokenSource> _calls = []; int _bytesIn, _bytesOut; volatile bool _leaving;
    public string Model => model; public bool Open => _ws?.State == WebSocketState.Open; public double? ConnectMs { get; private set; } public DateTime LastSent { get; private set; }
    public event Action<float[]>? Audio; public event Action<string>? Said; public event Action<string>? Heard; public event Action? Interrupted; public event Action? TurnDone; public event Action<LiveClosed>? Closed;
    public Func<string, JsonElement, CancellationToken, Task<string>>? Run { get; set; }

    public async Task Connect(string system, IEnumerable<Tool> tools, CancellationToken c)
    {
        var key = secrets.Get("gemini") ?? throw new LiveClosed("No Gemini key has been added."); var w = System.Diagnostics.Stopwatch.StartNew(); _stop = new(); _leaving = false;
        var ws = new ClientWebSocket(); ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20); ws.Options.CollectHttpResponseDetails = true; ws.Options.SetRequestHeader("x-goog-api-key", key);
        using var t = CancellationTokenSource.CreateLinkedTokenSource(c); t.CancelAfter(8000);
        try
        {
            await ws.ConnectAsync(new Uri(endpoint ?? Google), t.Token); _ws = ws; await Send(Setup(model, system, tools, settings.Get("voice.gemini", "Charon"), memory.For(model)), t.Token);
            var first = await Receive(ws, t.Token); if (first == null || !first.Value.TryGetProperty("setupComplete", out _)) throw new LiveClosed(Why(ws));
        }
        catch (OperationCanceledException) when (!c.IsCancellationRequested) { ws.Dispose(); throw new LiveClosed("Gemini didn't answer in time."); }
        catch (WebSocketException e) { var code = (int)ws.HttpStatusCode; ws.Dispose(); throw new LiveClosed(code switch { 401 or 403 => "Gemini refused the key.", 429 => "Today's free Gemini allowance is used up.", _ => "I can't reach Gemini: " + e.Message }, code == 429); }
        ConnectMs = w.Elapsed.TotalMilliseconds; LastSent = DateTime.UtcNow; usage.Add("gemini-live"); _ = Task.Run(() => Loop(ws, _stop.Token));
    }

    public static JsonObject Setup(string model, string system, IEnumerable<Tool> tools, string voice, string? handle)
    {
        var f = new JsonArray(); foreach (var t in tools) f.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.What, ["parametersJsonSchema"] = JsonSerializer.SerializeToNode(t.Parameters, Json.Options) });
        return new() { ["setup"] = new JsonObject
        {
            ["model"] = "models/" + model, ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
            ["generationConfig"] = new JsonObject { ["responseModalities"] = new JsonArray("AUDIO"), ["speechConfig"] = new JsonObject { ["voiceConfig"] = new JsonObject { ["prebuiltVoiceConfig"] = new JsonObject { ["voiceName"] = voice } } } },
            ["tools"] = f.Count == 0 ? new JsonArray() : new JsonArray(new JsonObject { ["functionDeclarations"] = f }),
            ["realtimeInputConfig"] = new JsonObject { ["automaticActivityDetection"] = new JsonObject { ["prefixPaddingMs"] = 160, ["silenceDurationMs"] = 500 } },
            ["sessionResumption"] = handle == null ? new JsonObject() : new JsonObject { ["handle"] = handle }, ["contextWindowCompression"] = new JsonObject { ["slidingWindow"] = new JsonObject() }, ["inputAudioTranscription"] = new JsonObject(), ["outputAudioTranscription"] = new JsonObject(),
        } };
    }

    async Task Send(JsonNode m, CancellationToken c) { var ws = _ws; if (ws?.State != WebSocketState.Open) return; await _send.WaitAsync(c); try { await ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, c); LastSent = DateTime.UtcNow; } finally { _send.Release(); } }
    public Task Hear(float[] frame) { var b = new byte[frame.Length * 2]; for (int i = 0; i < frame.Length; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), (short)(Math.Clamp(frame[i], -1, 1) * 32767)); _bytesIn += b.Length; return Send(new JsonObject { ["realtimeInput"] = new JsonObject { ["audio"] = new JsonObject { ["data"] = Convert.ToBase64String(b), ["mimeType"] = "audio/pcm;rate=16000" } } }, _stop.Token); }
    public Task EndAudio() => Send(new JsonObject { ["realtimeInput"] = new JsonObject { ["audioStreamEnd"] = true } }, _stop.Token);
    /// <summary>Gives the model something to say or answer, from JARVIS rather than from the microphone.</summary>
    public Task Tell(string text) => Send(new JsonObject { ["realtimeInput"] = new JsonObject { ["text"] = text } }, _stop.Token);

    static async Task<JsonElement?> Receive(ClientWebSocket ws, CancellationToken c)
    {
        var m = new MemoryStream(); var b = new byte[32768]; while (true) { var r = await ws.ReceiveAsync(b, c); if (r.MessageType == WebSocketMessageType.Close) return null; m.Write(b, 0, r.Count); if (m.Length > 24_000_000) throw new InvalidDataException("Too much at once."); if (r.EndOfMessage) return Json.Read<JsonElement>(Encoding.UTF8.GetString(m.GetBuffer(), 0, (int)m.Length)); }
    }
    static string Why(ClientWebSocket ws) => ws.CloseStatusDescription is { Length: > 0 } d ? "Gemini closed the session: " + d : "Gemini closed the session.";

    async Task Loop(ClientWebSocket ws, CancellationToken c)
    {
        LiveClosed? why = null;
        try
        {
            while (!c.IsCancellationRequested)
            {
                if (await Receive(ws, c) is not { } d) { why = new(Why(ws), (ws.CloseStatusDescription ?? "").Contains("quota", StringComparison.OrdinalIgnoreCase)); break; }
                if (d.TryGetProperty("serverContent", out var s))
                {
                    // An interruption outranks everything in the same message: what follows would be stale speech.
                    if (s.Bool("interrupted") == true) Interrupted?.Invoke();
                    if (s.TryGetProperty("inputTranscription", out var it) && it.Str("text") is { Length: > 0 } a) Heard?.Invoke(a);
                    if (s.TryGetProperty("outputTranscription", out var ot) && ot.Str("text") is { Length: > 0 } b) Said?.Invoke(b);
                    if (s.TryGetProperty("modelTurn", out var mt) && mt.TryGetProperty("parts", out var ps)) foreach (var p in ps.EnumerateArray()) if (p.TryGetProperty("inlineData", out var id) && id.Str("data") is { } raw) { var bytes = Convert.FromBase64String(raw); _bytesOut += bytes.Length; var f = new float[bytes.Length / 2]; for (int i = 0; i < f.Length; i++) f[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f; Audio?.Invoke(f); }
                    if (s.Bool("turnComplete") == true) TurnDone?.Invoke();
                }
                if (d.TryGetProperty("toolCall", out var tc) && tc.TryGetProperty("functionCalls", out var calls)) foreach (var f in calls.EnumerateArray()) _ = Answer(f.Clone());
                if (d.TryGetProperty("toolCallCancellation", out var x) && x.TryGetProperty("ids", out var ids)) foreach (var i in ids.EnumerateArray()) lock (_calls) if (_calls.TryGetValue(i.GetString()!, out var cts)) cts.Cancel();
                if (d.TryGetProperty("sessionResumptionUpdate", out var u) && u.Bool("resumable") != false && u.Str("newHandle") is { Length: > 0 } h) { memory.Handle = h; memory.Model = model; memory.At = DateTime.UtcNow; }
                if (d.TryGetProperty("goAway", out _)) _leaving = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { why = new(Open ? e.Message : "The connection to Gemini dropped."); }
        finally { usage.Add("gemini-live-audio", _bytesIn / 32000, _bytesOut / 48000); _bytesIn = _bytesOut = 0; ws.Dispose(); if (_ws == ws) _ws = null; if (!c.IsCancellationRequested) Closed?.Invoke(why ?? new("The session ended.")); }
    }
    /// <summary>The server has announced it will close; the next quiet moment is the time to reconnect.</summary>
    public bool Leaving => _leaving; public bool CanResume => memory.For(model) != null;

    async Task Answer(JsonElement f)
    {
        var id = f.Str("id") ?? ""; var name = f.Str("name") ?? ""; using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); lock (_calls) _calls[id] = cts; string r;
        try { r = Run == null ? "Unavailable." : await Run(name, f.TryGetProperty("args", out var a) ? a : Json.Element(new { }), cts.Token); } catch (OperationCanceledException) { return; } catch (Exception e) { r = "Failed: " + e.Message; } finally { lock (_calls) _calls.Remove(id); }
        try { await Send(new JsonObject { ["toolResponse"] = new JsonObject { ["functionResponses"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = name, ["response"] = new JsonObject { ["result"] = r.Length > 7000 ? r[..7000] : r }, ["scheduling"] = "WHEN_IDLE" }) } }, _stop.Token); } catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
    }
    public void Close() { _stop.Cancel(); var ws = _ws; _ws = null; try { ws?.Abort(); } catch (ObjectDisposedException) { } lock (_calls) foreach (var c in _calls.Values) c.Cancel(); }
    public void Dispose() => Close();
}
