using System.Diagnostics;
using Jarvis.Core;
using Jarvis.Core.Store;
using Jarvis.Voice;
namespace Jarvis.VoiceLab;
public static class Hearing
{
    public static async Task Run(string dir, bool quick = false)
    {
        Paths.Data = dir; Directory.CreateDirectory(dir); using var db = new Db(Path.Combine(dir, "lab.db")); var s = new Settings(db, new SystemClock()); using var v = new LocalVoice(s);
        async Task<float[]> Say(string t, string lang, int voice) { s.Set(lang == "en" ? "voice.local.en" : "voice.local.hi", voice.ToString(), Origin.Owner); var all = new List<float>(); await foreach (var x in v.Speak(t, lang, default)) all.AddRange(x); return Wav.Resample([.. all], 24000, 16000); }
        var rnd = new Random(1); float[] Noisy(float[] a, double db_) { var n = new float[a.Length]; var g = Math.Pow(10, db_ / 20); for (int i = 0; i < a.Length; i++) n[i] = a[i] + (float)((rnd.NextDouble() * 2 - 1) * g); return n; }
        static float[] Pad(float[] a, double sec = .9) { var p = new float[a.Length + (int)(16000 * sec * 2)]; a.CopyTo(p, (int)(16000 * sec)); return p; }
        int Woke(float[] a, bool clean) { using var e = new Ears(clean); e.EnableWake(true); int n = 0; e.Woken += () => n++; for (int i = 0; i + Mic.Frame <= a.Length; i += Mic.Frame) e.Hear(a[i..(i + Mic.Frame)]); return n; }
        var yes = 0; var tot = 0; foreach (var vo in new[] { 26, 27, 24, 21, 16, 17, 14, 3, 33, 34, 31, 32 }) foreach (var t in new[] { "Jarvis.", "Hey Jarvis, open Blender." }) { var hi = vo is >= 31 and <= 34; var a = Pad(await Say(t, hi ? "hinglish" : "en", vo)); tot++; var w = Woke(a, false); if (w > 0) yes++; else Console.WriteLine($"   missed: voice {vo}, “{t}”"); }
        Console.WriteLine($"wake word, clean: {yes}/{tot}"); yes = tot = 0; foreach (var vo in new[] { 26, 21, 16, 33, 31 }) { var a = Noisy(Pad(await Say("Hey Jarvis, what's next?", vo > 30 ? "hinglish" : "en", vo)), -38); tot++; if (Woke(a, true) > 0) yes++; } Console.WriteLine($"wake word, noisy and denoised: {yes}/{tot}");
        yes = tot = 0; foreach (var vo in new[] { 26, 27, 24, 21, 16, 17, 14, 3, 33, 34, 31, 32 }) foreach (var t in new[] { "Jarvis.", "Hey Jarvis, open Blender.", "Jarvis, what's next?" }) { var a = Pad(await Say(t, vo is >= 31 and <= 34 ? "hinglish" : "en", vo)); tot++; if (Woke(a, false) > 0) yes++; else Console.WriteLine($"   missed: voice {vo}, “{t}”"); }
        Console.WriteLine($"Jarvis, clean: {yes}/{tot}"); yes = tot = 0; foreach (var vo in new[] { 26, 21, 16, 33, 31 }) { var a = Noisy(Pad(await Say("Hey Jarvis, what's next?", vo > 30 ? "hinglish" : "en", vo)), -38); tot++; if (Woke(a, true) > 0) yes++; } Console.WriteLine($"Jarvis, noisy and denoised: {yes}/{tot}");
        var no = 0; double sec = 0; foreach (var (t, l) in new[] { ("I was attaching the camera to the tripod when the battery died, and it took me an hour to find the charger.", "en"), ("The Java service has a job database, and Travis gave us advice about the harvest of his garden. Just a service, Davis said.", "en"), ("It touches every file in the folder. The teacher said it at the beginning of the class.", "en"), ("Each of these benchmarks takes ten minutes, so let's itemise the results and take a chance.", "en"), ("Aaj main ek naya video record kar raha hoon, isme hum teen graphics card compare karenge.", "hinglish"), ("मैंने कल रात को पूरा प्रोजेक्ट खत्म किया और सुबह उठकर कॉलेज चला गया।", "hi") }) foreach (var vo in l == "en" ? new[] { 26, 16, 3 } : [33, 31]) { var a = Pad(await Say(t, l, vo)); sec += a.Length / 16000.0; var w = Woke(a, false); if (w > 0) Console.WriteLine($"   false wake x{w}: voice {vo}, {t[..30]}…"); no += w; }
        Console.WriteLine($"false wakes: {no} in {sec:0} s of other speech"); if (quick)
        {   // the second check: what the recogniser writes when the name was, and was not, said
            using var w2 = new Whisper(s); await w2.Ready(); int ok = 0, of = 0; foreach (var vo in new[] { 26, 24, 21, 16, 3, 33, 34, 31 }) foreach (var (t, called) in new[] { ("Jarvis, what should I do today?", true), ("Hey Jarvis, what's next?", true), ("The Java service has a job database.", false), ("I was attaching the camera to the tripod.", false) })
            { var h = await w2.Read(Pad(await Say(t, vo > 30 ? "hinglish" : "en", vo), .3)); of++; if (Conversation.Called(h.Text) == called) ok++; else Console.WriteLine($"   second check wrong: voice {vo}, “{t}” was read as “{h.Text}”"); } Console.WriteLine($"second check: {ok}/{of}"); return;
        }
        using var wh = new Whisper(s); var sw = Stopwatch.StartNew(); await wh.Ready(); Console.WriteLine($"recogniser start {sw.ElapsedMilliseconds} ms");
        foreach (var (t, l, vo) in new[] { ("Jarvis, what should I do today?", "en", 16), ("Open Blender and show me the export button.", "en", 26), ("Aaj mujhe kya karna hai?", "hinglish", 33), ("मेरा अगला वीडियो कौन सा है?", "hi", 33), ("Sponsor ka reply draft karo, main kal dekhunga.", "hinglish", 34), ("Remind me to email Rohan tomorrow at five PM.", "en", 3) })
        {
            var a = Pad(await Say(t, l, vo)); using var e = new Ears(false); float[]? got = null; int at = 0, started = -1; e.Started += () => { if (started < 0) started = at; }; e.Finished += x => got = x; for (int i = 0; i + Mic.Frame <= a.Length; i += Mic.Frame) { at = i; e.Hear(a[i..(i + Mic.Frame)]); }
            if (got == null) { Console.WriteLine($"   not detected: {t}"); continue; } var h = await wh.Read(got); Console.WriteLine($"{h.Ms,5:0} ms  [{h.Lang}] {h.Text}   <- {t}  (speech noticed {started / 16.0 - 900:0} ms after it began)");
        }
    }
}
