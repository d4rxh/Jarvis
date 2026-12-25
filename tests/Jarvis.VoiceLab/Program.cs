using Jarvis.Core;
using System.Diagnostics;
using Jarvis.Voice;
using SherpaOnnx;
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args[0] == "devices") { Jarvis.VoiceLab.Devices.Run(); return; }
if (args[0] == "sounds") { Directory.CreateDirectory(args[1]); foreach (var n in Jarvis.Core.Sound.Synth.Names) Jarvis.Core.Sound.Synth.WriteWav(Path.Combine(args[1], n + ".wav"), Jarvis.Core.Sound.Synth.Render(n)); return; }
if (args[0] == "subs") { await Jarvis.VoiceLab.Subs.Run(args[1]); return; }
if (args[0] == "talk") { await Jarvis.VoiceLab.Talking.Run(args[1]); return; }
if (args[0] == "spell") { await Jarvis.VoiceLab.Spell.Run(args[1], args.Length > 2 ? args[2] : "itachi"); return; }
if (args[0] == "topic") { await Jarvis.VoiceLab.Topics.Run(args[1], args[2..]); return; }
if (args[0] == "wake") { await Jarvis.VoiceLab.Calling.Run(args[1]); return; }
if (args[0] == "hearing") { await Jarvis.VoiceLab.Hearing.Run(args[1], args.Length > 2); return; }
var K = Path.Combine(Paths.Models, "audio", "kokoro-multi-lang-v1_0") + "\\"; var ph = new Phonemes(K + "lexicon-gb-en.txt", K + "tokens.txt");
var Names = new Dictionary<int, string> { [26] = "george", [27] = "lewis", [24] = "daniel", [16] = "michael", [17] = "onyx", [21] = "emma", [3] = "heart", [33] = "omega", [34] = "psi", [31] = "alpha", [32] = "beta" }; var lines = File.ReadAllLines(args[0]).Where(l => l.Length > 3 && l[0] != '#').Select(l => l.Split('|')).ToList(); var dir = args[1]; Directory.CreateDirectory(dir);
var c = new OfflineTtsConfig(); c.Model.Kokoro.Model = K + "model.onnx"; c.Model.Kokoro.Voices = K + "voices.bin"; c.Model.Kokoro.Tokens = K + "tokens.txt"; c.Model.Kokoro.Lexicon = K + "lexicon-gb-en.txt"; c.Model.NumThreads = 4; c.Model.Provider = "cpu"; c.MaxNumSentences = 1; var t = new OfflineTts(c);
foreach (var l in lines)
{
    var read = ph.Read(l[2], l[0]); Console.WriteLine($"{l[0]} {string.Join(" | ", read)}");
    foreach (var v in l[1].Split(',').Select(int.Parse))
    {
        var w = Stopwatch.StartNew(); var all = new List<float>(); double first = 0;
        foreach (var s in read) { var g = new OfflineTtsGenerationConfig { Sid = v, Speed = 1f, PhonemeCodepoints = [[.. s.Select(x => (int)x)]] }; var a = t.GenerateWithConfig("", g, null); if (first == 0) first = w.Elapsed.TotalMilliseconds; all.AddRange(a.Samples ?? []); }
        var f = Path.Combine(dir, $"{l[3]}-{Names.GetValueOrDefault(v, v.ToString())}.wav"); File.WriteAllBytes(f, Wav.Bytes([.. all], 24000)); Console.WriteLine($"   voice {v}: first {first:0} ms, {all.Count / 24000.0:0.00} s audio in {w.ElapsedMilliseconds} ms");
    }
}
