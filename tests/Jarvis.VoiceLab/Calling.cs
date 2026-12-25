using Jarvis.Core;
using Jarvis.Core.Store;
using Jarvis.Voice;
namespace Jarvis.VoiceLab;
/// <summary>How reliably the name wakes JARVIS, and how often other speech does, at several settings. Made-up voices, not a microphone in a room.</summary>
public static class Calling
{
    static readonly Lock Ready = new();
    public static async Task Run(string dir)
    {
        Paths.Data = dir; Directory.CreateDirectory(dir); using var db = new Db(Path.Combine(dir, "lab.db")); var s = new Settings(db, new SystemClock()); using var v = new LocalVoice(s); var rnd = new Random(1); int[] voices = [26, 27, 24, 21, 16, 17, 3, 33, 34, 31, 32];
        async Task<float[]> Say(string t, string lang, int voice)
        {
            // Making the voices takes minutes, so each one is kept for the next run.
            var kept = Path.Combine(dir, "said", Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{voice}|{lang}|{t}"))) + ".raw"); if (File.Exists(kept)) return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(kept)).ToArray();
            s.Set(lang == "en" ? "voice.local.en" : "voice.local.hi", voice.ToString(), Origin.Owner); var all = new List<float>(); await foreach (var x in v.Speak(t, lang, default)) all.AddRange(x); var r = Wav.Resample([.. all], 24000, 16000); Directory.CreateDirectory(Path.GetDirectoryName(kept)!); File.WriteAllBytes(kept, System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(r).ToArray()); return r;
        }
        float[] Pad(float[] a, double gain = 1, double noise = 0) { var p = new float[a.Length + 28800]; for (int i = 0; i < a.Length; i++) p[i + 14400] = (float)(a[i] * gain); if (noise > 0) for (int i = 0; i < p.Length; i++) p[i] += (float)((rnd.NextDouble() * 2 - 1) * noise); return p; }
        static int Woke(float[] a) { using var e = new Ears(false); lock (Ready) e.EnableWake(true); int n = 0; e.Woken += () => n++; for (int i = 0; i + Mic.Frame <= a.Length; i += Mic.Frame) e.Hear(a[i..(i + Mic.Frame)]); return n; }
        var calls = new List<(string Set, float[] Sound)>(); var talk = new List<(string What, float[] Sound)>(); string Lang(int vo, string t) => t.Any(x => x > 0x900 && x < 0x980) ? "hi" : vo is >= 31 and <= 34 ? "hinglish" : "en";
        foreach (var vo in voices)
        {
            var hi = vo is >= 31 and <= 34; var one = await Say(hi ? "जार्विस" : "Jarvis.", hi ? "hi" : "en", vo); calls.Add(("name alone", Pad(one))); calls.Add(("name, quiet voice", Pad(one, .12))); calls.Add(("name, quiet and noisy", Pad(one, .25, .006)));
            calls.Add(("name twice", Pad(await Say(hi ? "जार्विस जार्विस" : "Jarvis, Jarvis!", hi ? "hi" : "en", vo)))); calls.Add(("order", Pad(await Say(hi ? "जार्विस, क्रोम खोलो" : "Jarvis, open Chrome.", hi ? "hi" : "en", vo)))); var long_ = await Say(hi ? "यह वीडियो बहुत अच्छा है और मुझे पसंद आया। जार्विस, इसे बंद करो" : "This video is really good and I liked the ending a lot, Jarvis, close it now.", hi ? "hi" : "en", vo); calls.Add(("after other speech", Pad(long_)));
        }
        foreach (var t in new[] { "I was attaching the camera to the tripod when the battery died, and it took me an hour to find the charger.", "The Java service has a job database, and Travis gave us advice about the harvest of his garden. Just a service, Davis said.", "Each of these benchmarks takes ten minutes, so let's itemise the results and take a chance.", "The graphics card has eight gigabytes of memory and the price is lower than last year, which surprised everyone in the office.", "He travels every Thursday, and his nervous jokes always make the drive worse." }) foreach (var vo in new[] { 26, 16, 3, 21 }) talk.Add((t, Pad(await Say(t, "en", vo))));
        foreach (var t in new[] { "मैंने कल रात को पूरा प्रोजेक्ट खत्म किया और सुबह उठकर कॉलेज चला गया।", "जा वापस आ जा, जल्दी जाओ और पांच बजे तक वापस आना।", "यह सर्विस बहुत अच्छी है और जवाब भी जल्दी मिलता है।", "आज हम तीन ग्राफिक्स कार्ड की तुलना करेंगे और देखेंगे कि कौन सा सबसे अच्छा है।", "जब वो सब लोग आएंगे तब हम जाकर बात करेंगे।" }) foreach (var vo in new[] { 33, 34, 31, 32 }) talk.Add((t, Pad(await Say(t, "hi", vo))));
        var sec = talk.Sum(x => x.Sound.Length) / 16000.0; Console.WriteLine($"{calls.Count} calls, {sec:0} s of other speech");
        foreach (var (boost, sure) in new[] { (1.6f, .22f), (1.6f, .15f), (2.0f, .15f), (2.0f, .10f), (2.5f, .10f) })
        {
            Ears.Boost = boost; Ears.Sure = sure; var got = calls.AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(x => (x.Set, Ok: Woke(x.Sound) > 0)).ToList(); var bad = talk.AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(x => (x.What, N: Woke(x.Sound))).ToList();
            Console.WriteLine($"boost {boost} sure {sure}: woke {got.Count(x => x.Ok)}/{got.Count} | " + string.Join(", ", got.GroupBy(x => x.Set).Select(g => $"{g.Key} {g.Count(x => x.Ok)}/{g.Count()}")) + $" | false {bad.Sum(x => x.N)}: " + string.Join("; ", bad.Where(x => x.N > 0).GroupBy(x => x.What[..22]).Select(g => $"{g.Key}… x{g.Sum(x => x.N)}")));
        }
    }
}
