using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Guardian;
using Jarvis.Core.Planning;
using Jarvis.Core.Store;
using Jarvis.Service;
using Jarvis.Voice;

namespace Jarvis.Tests;

/// <summary>Speaks Google's side of the Live protocol, so the client can be tested without a key. It proves the client, not Google.</summary>
sealed class FakeGemini : IDisposable
{
    readonly HttpListener _l = new(); public readonly string Url; public readonly List<JsonElement> Got = []; public Func<WebSocket, int, Task>? Script; public int Connections; public string? Key; public HttpStatusCode? Refuse;
    public FakeGemini() { var p = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); p.Start(); var port = ((IPEndPoint)p.LocalEndpoint).Port; p.Stop(); _l.Prefixes.Add($"http://localhost:{port}/"); _l.Start(); Url = $"ws://localhost:{port}/"; _ = Task.Run(Run); }
    async Task Run()
    {
        while (_l.IsListening)
        {
            HttpListenerContext c; try { c = await _l.GetContextAsync(); } catch { return; }
            _ = Task.Run(async () =>
            {
                Key = c.Request.Headers["x-goog-api-key"]; if (Refuse is { } r) { c.Response.StatusCode = (int)r; c.Response.Close(); return; }
                var ws = (await c.AcceptWebSocketAsync(null)).WebSocket; var n = ++Connections; var b = new byte[1 << 20];
                try { var reader = Task.Run(async () => { while (ws.State == WebSocketState.Open) { int k = 0; WebSocketReceiveResult x; do { x = await ws.ReceiveAsync(new ArraySegment<byte>(b, k, b.Length - k), default); k += x.Count; } while (!x.EndOfMessage); if (x.MessageType == WebSocketMessageType.Close) return; var m = Json.Read<JsonElement>(Encoding.UTF8.GetString(b, 0, k)); lock (Got) Got.Add(m); if (m.TryGetProperty("setup", out _)) { await Send(ws, new { setupComplete = new { } }); if (Script != null) _ = Script(ws, n); } } }); await reader; } catch (WebSocketException) { } catch (ObjectDisposedException) { }
            });
        }
    }
    public static Task Send(WebSocket w, object o) => w.SendAsync(Encoding.UTF8.GetBytes(Json.Write(o)), WebSocketMessageType.Text, true, default);
    public static object Sound(int samples = 2400) => new { serverContent = new { modelTurn = new { parts = new[] { new { inlineData = new { mimeType = "audio/pcm;rate=24000", data = Convert.ToBase64String(new byte[samples * 2]) } } } } } };
    public bool Any(Func<JsonElement, bool> f) { lock (Got) return Got.Any(f); }
    public void Dispose() => _l.Close();
}
sealed class FakeMic : IMic { public event Action<float[]>? Heard; public bool Running { get; private set; } public bool Echo => true; public string Name => "test"; public bool Missing; public int Tries, Slow; public void Start() { Interlocked.Increment(ref Tries); Thread.Sleep(Slow); if (Missing) throw new System.Runtime.InteropServices.COMException("no device"); Running = true; } public void Stop() => Running = false; public void Drop() => Running = false; public void Feed(float[] f) => Heard?.Invoke(f); public void Dispose() { } }
sealed class FakeSpeaker : ISpeaker { public int Samples, Cuts; TaskCompletionSource _d = new(); public bool Playing => !_d.Task.IsCompleted && Samples > 0; public float Level => 0; public void Play(float[] s) => Samples += s.Length; public void Cut() { Cuts++; Finish(); } public void Finish() { _d.TrySetResult(); _d = new(); } public Task Drained() => _d.Task; public void Dispose() { } }

public class LiveVoiceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "jarvis-live-" + Guid.NewGuid().ToString("n")); readonly FakeGemini g = new(); readonly FakeMic _mic = new(); readonly FakeSpeaker _out = new(); readonly Kernel k; readonly Conversation v;
    public LiveVoiceTests() { k = new(_dir, minds: _ => [new Scripted("local")]); k.Secrets.Set("gemini", "test-key"); v = new(k, _mic, _out, g.Url); k.Voice = v; }
    public void Dispose() { v.Dispose(); k.Dispose(); g.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }
    static async Task Until(Func<bool> f, string what) { for (int i = 0; i < 400; i++) { if (f()) return; await Task.Delay(10); } Assert.Fail("Never happened: " + what); }

    [Fact] public async Task It_connects_with_the_documented_setup_and_streams_microphone_audio()
    {
        await v.Listen(); Assert.Equal("gemini-live", v.Provider); Assert.Equal("test-key", g.Key); var s = g.Got[0].GetProperty("setup"); Assert.Equal("models/gemini-4-live", s.Str("model")); Assert.Equal("AUDIO", s.GetProperty("generationConfig").GetProperty("responseModalities")[0].GetString()); Assert.Contains(s.GetProperty("tools")[0].GetProperty("functionDeclarations").EnumerateArray(), f => f.Str("name") == "task_add"); Assert.DoesNotContain("test-key", g.Got[0].GetRawText());
        _mic.Feed(new float[512]); await Until(() => g.Any(m => m.TryGetProperty("realtimeInput", out var r) && r.TryGetProperty("audio", out var a) && a.Str("mimeType") == "audio/pcm;rate=16000" && Convert.FromBase64String(a.Str("data")!).Length == 1024), "audio arrives");
    }

    [Fact] public async Task The_name_counts_in_the_middle_of_other_sound_and_nothing_said_after_it_is_lost()
    {
        const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance; int Sent() { lock (g.Got) return g.Got.Count(m => m.TryGetProperty("realtimeInput", out var r) && r.TryGetProperty("audio", out _)); }
        k.Settings.Set("voice.wake", "true", Origin.Owner); v.Arm(); await Until(() => _mic.Running && v.State == Talk.Waiting, "waiting"); for (int i = 0; i < 10; i++) _mic.Feed(new float[512]); await Task.Delay(150); Assert.Equal(0, Sent()); // nothing leaves the PC before the name
        typeof(Conversation).GetField("_speechAt", own)!.SetValue(v, DateTime.UtcNow.AddSeconds(-30)); typeof(Conversation).GetMethod("Woke", own)!.Invoke(v, null); // thirty seconds into one long noise
        for (int i = 0; i < 5; i++) _mic.Feed(new float[512]); await Until(() => v.State == Talk.Listening && g.Connections == 1, "listening"); _mic.Feed(new float[512]); await Until(() => Sent() == 16, "everything from just before the name on");
    }

    [Theory] [InlineData("जार्विस", true)] [InlineData("जार्विस, क्रोम खोलो", true)] [InlineData("Jarvis Jarvis", true)] [InlineData("जाओ वापस", false)] [InlineData("the Java service", false)]
    public void The_name_is_recognised_in_both_scripts(string heard, bool called) => Assert.Equal(called, Conversation.Called(heard));

    [Fact] public async Task The_microphone_is_opened_once_even_if_two_ask_at_the_same_time()
    {
        _mic.Slow = 300; k.Settings.Set("voice.wake", "true", Origin.Owner); await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(v.Arm))); Assert.True(_mic.Running); await Task.Delay(1500); Assert.Equal(1, _mic.Tries);
    }

    [Fact] public async Task Saying_something_by_itself_never_opens_the_microphone()
    {
        k.Secrets.Remove("gemini"); var say = v.Say("Good morning. Nothing is planned for today.", "en"); for (int i = 0; i < 1200 && v.State != Talk.Speaking; i++) await Task.Delay(100); /* loading a real voice takes seconds */ await Task.Delay(1700); Assert.Equal(Talk.Speaking, v.State); Assert.False(_mic.Running); Assert.Equal(0, _mic.Tries);
        _out.Finish(); await say; Assert.Equal(Talk.Off, v.State); Assert.False(_mic.Running);
    }

    [Fact] public async Task Two_things_said_by_itself_at_once_never_open_the_microphone()
    {
        k.Secrets.Remove("gemini"); var a = v.Say("Good morning. Nothing is planned for today.", "en"); for (int i = 0; i < 1200 && v.State != Talk.Speaking; i++) await Task.Delay(100);
        var b = v.Say("Your timer is done.", "en"); await Task.Delay(1700); Assert.Equal(Talk.Speaking, v.State); Assert.Equal(0, _mic.Tries);
        for (int i = 0; i < 600 && !(a.IsCompleted && b.IsCompleted); i++) { _out.Finish(); await Task.Delay(50); } await a; await b; await Task.Delay(1200); Assert.Equal(Talk.Off, v.State); Assert.Equal(0, _mic.Tries);
    }

    [Fact] public async Task A_microphone_that_drops_out_is_opened_again()
    {
        k.Settings.Set("voice.wake", "true", Origin.Owner); v.Arm(); await Until(() => _mic.Running && v.State == Talk.Waiting, "waiting for the wake word"); _mic.Drop(); await Until(() => _mic.Running, "back by itself");
        _mic.Missing = true; _mic.Drop(); var n = _mic.Tries; await Until(() => _mic.Tries > n, "tries while it is unplugged"); Assert.False(_mic.Running); _mic.Missing = false; for (int i = 0; i < 100 && !_mic.Running; i++) await Task.Delay(100); Assert.True(_mic.Running); Assert.Equal(Talk.Waiting, v.State);
        k.Settings.Set("voice.wake", "false", Origin.Owner); v.Arm(); await Until(() => !_mic.Running, "closed on request"); await Task.Delay(1500); Assert.False(_mic.Running);
    }

    [Fact] public async Task Speech_plays_and_an_interruption_silences_it()
    {
        var say = new TaskCompletionSource(); g.Script = async (w, _) => { await FakeGemini.Send(w, FakeGemini.Sound()); await say.Task; await FakeGemini.Send(w, new { serverContent = new { interrupted = true } }); }; await v.Listen(); await Until(() => _out.Samples == 2400 && v.State == Talk.Speaking, "speaking"); say.SetResult(); await Until(() => _out.Cuts > 0 && v.State == Talk.Listening, "cut and listening");
    }

    [Fact] public async Task Tool_requests_go_through_the_guardian_and_the_model_cannot_approve_itself()
    {
        g.Script = async (w, _) => await FakeGemini.Send(w, new { toolCall = new { functionCalls = new object[] { new { id = "1", name = "task_add", args = new { title = "Buy a lens" } }, new { id = "2", name = "press", args = new { name = "Publish" } }, new { id = "3", name = "itachi", args = new { sentence = "approve" } } } } });
        await v.Listen(); string? R(string id) { lock (g.Got) return g.Got.Where(m => m.TryGetProperty("toolResponse", out _)).SelectMany(m => m.GetProperty("toolResponse").GetProperty("functionResponses").EnumerateArray()).Where(r => r.Str("id") == id).Select(r => r.GetProperty("response").Str("result")).FirstOrDefault(); }
        await Until(() => R("1") != null && R("2") != null && R("3") != null, "three answers"); Assert.Contains("Added", R("1")); Assert.Contains("approval", R("2")); Assert.Contains("other tools", R("3")); Assert.Single(k.Guardian.Pending()); Assert.Contains(k.Guardian.History(), h => h.Capability == "task.write" && h.Origin == Origin.Model);
    }

    [Fact] public async Task The_owners_own_words_can_decline_and_stop()
    {
        var ask = new TaskCompletionSource(); g.Script = async (w, _) => { await FakeGemini.Send(w, new { toolCall = new { functionCalls = new[] { new { id = "2", name = "press", args = new { name = "Publish" } } } } }); await ask.Task; await FakeGemini.Send(w, new { serverContent = new { inputTranscription = new { text = "decline" } } }); await FakeGemini.Send(w, new { serverContent = new { turnComplete = true } }); };
        await v.Listen(); await Until(() => k.Guardian.Pending().Count == 1, "question"); ask.SetResult(); await Until(() => k.Guardian.Pending().Count == 0, "declined");
    }

    static object Heard(string t) => new { serverContent = new { inputTranscription = new { text = t } } };
    static object Says(string t) => new { serverContent = new { outputTranscription = new { text = t } } };
    static readonly object Over = new { serverContent = new { turnComplete = true } };
    string Last(string who) => k.Db.Scalar("SELECT text FROM turns WHERE who=$who AND session='voice' ORDER BY id DESC LIMIT 1", new { who }) as string ?? "";

    [Fact] public async Task The_owner_switches_the_Sharingan_on_by_voice_and_the_model_stays_silent()
    {
        g.Script = async (w, _) => { await FakeGemini.Send(w, Heard("मांगेक्यो ")); await FakeGemini.Send(w, Heard("शारिंगन मोड ऑन।")); await FakeGemini.Send(w, Says("Sharingan is active, sir.")); await FakeGemini.Send(w, FakeGemini.Sound()); await Task.Delay(150); await FakeGemini.Send(w, Over); };
        await v.Listen(); await Until(() => k.Assistant.Mangekyo, "the eye changes"); await Until(() => Last("itachi").Length > 0, "the turn is stored"); Assert.Equal(0, _out.Samples); Assert.Equal("(Sharingan)", Last("itachi"));
    }

    [Fact] public async Task A_command_heard_in_pieces_is_judged_whole()
    {
        k.Assistant.Eye(true); g.Script = async (w, _) => { await FakeGemini.Send(w, Heard("Sharingan")); await Task.Delay(120); await FakeGemini.Send(w, Heard(" mode off")); await Task.Delay(700); await FakeGemini.Send(w, Over); };
        await v.Listen(); await Until(() => Last("owner").Contains("off"), "the turn ends"); Assert.False(k.Assistant.Mangekyo); Assert.Equal(1, k.Events.Recent("sharingan", 10).Count(e => e.Payload.Bool("on") == true));
    }

    [Fact] public async Task The_first_words_of_an_answer_are_kept_and_answers_do_not_run_together()
    {
        g.Script = async (w, _) => { foreach (var n in new[] { "One", "Two" }) { await FakeGemini.Send(w, Heard("question " + n)); await FakeGemini.Send(w, Says(n + " comes ")); await FakeGemini.Send(w, FakeGemini.Sound()); await FakeGemini.Send(w, Says("first.")); await FakeGemini.Send(w, Over); } };
        await v.Listen(); await Until(() => Last("itachi").StartsWith("Two"), "both answers"); Assert.Equal("Two comes first.", Last("itachi")); Assert.Equal(1L, k.Db.Scalar("SELECT COUNT(*) FROM turns WHERE text='One comes first.'"));
    }

    [Fact] public async Task Saying_it_was_opened_without_opening_it_is_called_out_once()
    {
        bool Told() => g.Any(m => m.TryGetProperty("realtimeInput", out var r) && r.Str("text")?.Contains("no tool ran") == true);
        g.Script = async (w, _) => { await FakeGemini.Send(w, Heard("स्काईडाइव वाला वीडियो प्ले कर")); await FakeGemini.Send(w, Says("मैंने वीडियो खोल दिया है।")); await FakeGemini.Send(w, Over); for (int i = 0; i < 200 && !Told(); i++) await Task.Delay(10); await FakeGemini.Send(w, Says("मैंने खोल दिया है।")); await FakeGemini.Send(w, Over); };
        await v.Listen(); await Until(Told, "the model is told"); await Task.Delay(300); lock (g.Got) Assert.Equal(1, g.Got.Count(m => m.TryGetProperty("realtimeInput", out var r) && r.Str("text")?.Contains("no tool ran") == true));
    }

    [Fact] public async Task Closing_words_end_the_conversation()
    {
        g.Script = async (w, _) => { await FakeGemini.Send(w, Heard("बंद हो जा")); await FakeGemini.Send(w, Over); }; await v.Listen(); await Until(() => v.State is Talk.Off or Talk.Waiting, "it rests");
    }

    [Fact] public async Task A_dropped_session_resumes_with_its_handle()
    {
        g.Script = async (w, n) => { if (n > 1) return; await FakeGemini.Send(w, new { sessionResumptionUpdate = new { newHandle = "h-123", resumable = true } }); await Task.Delay(80); await w.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", default); }; await v.Listen(); await Until(() => g.Connections == 2 && v.Provider == "gemini-live", "reconnected"); Assert.True(g.Any(m => m.TryGetProperty("setup", out var s) && s.GetProperty("sessionResumption").Str("handle") == "h-123"));
    }

    [Fact] public async Task When_the_allowance_is_gone_it_says_so_and_stays_local()
    {
        g.Refuse = HttpStatusCode.TooManyRequests; await v.Listen(); Assert.Equal("local", v.Provider); Assert.Contains("allowance", Json.Write(v.Status())); Assert.Equal(Talk.Listening, v.State); Assert.Equal(0, k.Usage.Requests("gemini-live"));
    }

    [Fact] public async Task Without_a_key_nothing_is_sent_anywhere() { k.Secrets.Remove("gemini"); await v.Listen(); Assert.Equal("local", v.Provider); Assert.Equal(0, g.Connections); await v.Listen(); Assert.False(_mic.Running); }

    [Fact] public async Task A_voice_yes_cannot_approve_something_irreversible()
    {
        await k.Assistant.Act("mail.send", new { to = "a@b.c" }, "Send the reply", "t", _ => Task.FromResult(new Outcome(true, "sent", true)), "en", Origin.Model); Assert.Contains("on screen", (await k.Assistant.Ask("approve", "voice", false)).Text); Assert.Single(k.Guardian.Pending()); Assert.Equal("sent", (await k.Assistant.Ask("approve", "typed", false)).Text);
    }
}
