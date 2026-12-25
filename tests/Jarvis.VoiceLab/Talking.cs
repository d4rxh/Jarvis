using System.Diagnostics;
using Jarvis.Core; using Jarvis.Service; using Jarvis.Voice;
namespace Jarvis.VoiceLab;
/// <summary>A microphone and speakers made of memory, running at real speed. Everything between them is the real thing.</summary>
sealed class LabMic : IMic { public event Action<float[]>? Heard; public bool Running { get; private set; } public bool Echo => true; public string Name => "lab"; readonly Queue<float[]> _q = new(); readonly Lock _g = new(); Thread? _t; public void Say(float[] s) { lock (_g) for (int i = 0; i + 512 <= s.Length; i += 512) _q.Enqueue(s[i..(i + 512)]); } public bool Empty { get { lock (_g) return _q.Count == 0; } }
    public void Start() { Running = true; _t = new(() => { var w = Stopwatch.StartNew(); long n = 0; while (Running) { float[] f; lock (_g) f = _q.Count > 0 ? _q.Dequeue() : new float[512]; Heard?.Invoke(f); n++; var d = n * 32 - w.ElapsedMilliseconds; if (d > 0) Thread.Sleep((int)d); } }) { IsBackground = true }; _t.Start(); } public void Stop() => Running = false; public void Dispose() => Stop(); }
sealed class LabSpeaker : ISpeaker { readonly Lock _g = new(); double _left; DateTime _at = DateTime.UtcNow; public DateTime First; public int Cuts; public DateTime CutAt; void Run() { var n = DateTime.UtcNow; _left = Math.Max(0, _left - (n - _at).TotalSeconds); _at = n; } public bool Playing { get { lock (_g) { Run(); return _left > 0; } } } public float Level => Playing ? .1f : 0; public void Play(float[] s) { lock (_g) { Run(); if (_left == 0) First = DateTime.UtcNow; _left += s.Length / 24000.0; } } public void Cut() { lock (_g) { if (_left > 0) { Cuts++; CutAt = DateTime.UtcNow; } _left = 0; } } public async Task Drained() { while (Playing) await Task.Delay(10); } public void Dispose() { } }
public static class Talking
{
    public static async Task Run(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true); var k = new Kernel(dir); var mic = new LabMic(); var sp = new LabSpeaker(); using var v = new Conversation(k, mic, sp); k.Voice = v; using var voice = new LocalVoice(k.Settings);
        async Task<float[]> Make(string t, string l, int vo) { k.Settings.Set(l == "en" ? "voice.local.en" : "voice.local.hi", vo.ToString(), Origin.Owner); var a = new List<float>(); await foreach (var x in voice.Speak(t, l, default)) a.AddRange(x); return Wav.Resample([.. a], 24000, 16000); }
        var lines = new (string T, string L, int V)[] { ("What time is it?", "en", 16), ("New video: local agents on one graphics card, next Friday.", "en", 16), ("What should I do today?", "en", 3), ("Aaj mujhe kya karna hai?", "hinglish", 34), ("मेरा अगला वीडियो कौन सा है?", "hi", 31), ("Who was Ada Lovelace?", "en", 16), ("Give me one good reason to finish the script tonight.", "en", 16), ("Mujhe ek line mein batao ki GPU kya hota hai.", "hinglish", 34) };
        var made = new List<float[]>(); foreach (var l in lines) made.Add(await Make(l.T, l.L, l.V)); var stop = await Make("Stop. Stop talking.", "en", 16); k.Settings.Set("voice.local.en", "26", Origin.Owner); k.Settings.Set("voice.local.hi", "33", Origin.Owner);
        await v.Listen(); await Task.Delay(6000); var ends = new List<double>();
        for (int i = 0; i < lines.Length; i++)
        {
            var b = DateTime.UtcNow; long Turns() => (long)(k.Db.Scalar("SELECT COUNT(*) FROM turns") ?? 0L); var before = Turns(); sp.First = default; mic.Say(made[i]); while (!mic.Empty) await Task.Delay(5); var end = DateTime.UtcNow; while (sp.First == default && DateTime.UtcNow - end < TimeSpan.FromSeconds(40)) await Task.Delay(5);
            var early = Turns() < before + 2; while (Turns() < before + 2 && DateTime.UtcNow - end < TimeSpan.FromSeconds(100)) await Task.Delay(5); var answered = (DateTime.UtcNow - end).TotalMilliseconds; var turns = k.Db.Query("SELECT who,text FROM turns ORDER BY id DESC LIMIT 2", null, r => (r.Str("who"), r.Str("text"))); ends.Add((sp.First - end).TotalMilliseconds); Console.WriteLine($"{ends[^1],6:0} ms from last word to first sound{(early ? $" (a filler; the answer was ready after {answered:0} ms)" : "")} | heard “{turns.LastOrDefault().Item2}” | said “{turns.FirstOrDefault().Item2}”"); var still = 0; while (still < 12) { still = sp.Playing || v.State is Talk.Speaking or Talk.Thinking ? 0 : still + 1; await Task.Delay(50); }
        }
        // Interruption: speak over a long answer.
        _ = v.Say("This is a deliberately long sentence about nothing in particular, which keeps going so that somebody can talk over it, and then it goes on a little longer still.", "en"); while (!sp.Playing) await Task.Delay(5); await Task.Delay(1500); var c0 = sp.Cuts; var t0 = DateTime.UtcNow; mic.Say(stop); while (sp.Cuts == c0 && DateTime.UtcNow - t0 < TimeSpan.FromSeconds(5)) await Task.Delay(2); Console.WriteLine($"interrupted after {(sp.CutAt - t0).TotalMilliseconds:0} ms of the owner's speech (including the recording's own leading silence of {stop.TakeWhile(x => Math.Abs(x) < .02).Count() / 16.0:0} ms)");
        await Task.Delay(3000); Console.WriteLine(Json.Write(v.Status())); k.Dispose();
    }
}
