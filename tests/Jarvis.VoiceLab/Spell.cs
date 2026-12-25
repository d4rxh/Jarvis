using Jarvis.Core; using Jarvis.Core.Store; using Jarvis.Voice; using SherpaOnnx;
namespace Jarvis.VoiceLab;
public static class Spell
{
    public static async Task Run(string dir, string name = "itachi")
    {
        Paths.Data = dir; using var db = new Db(Path.Combine(dir, "lab.db")); var s = new Settings(db, new SystemClock()); using var v = new LocalVoice(s); var k = Path.Combine(Paths.Models, "audio", "sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01") + "\\";
        var c = new OnlineRecognizerConfig(); c.FeatConfig.SampleRate = 16000; c.FeatConfig.FeatureDim = 80; c.ModelConfig.Transducer.Encoder = k + "encoder-epoch-12-avg-2-chunk-16-left-64.onnx"; c.ModelConfig.Transducer.Decoder = k + "decoder-epoch-12-avg-2-chunk-16-left-64.onnx"; c.ModelConfig.Transducer.Joiner = k + "joiner-epoch-12-avg-2-chunk-16-left-64.onnx"; c.ModelConfig.Tokens = k + "tokens.txt"; c.DecodingMethod = "modified_beam_search"; c.MaxActivePaths = 4; using var r = new OnlineRecognizer(c); var seen = new Dictionary<string, int>();
        foreach (var t in name == "jarvis" ? new[] { "Jarvis.", "Hey Jarvis, open Blender.", "Jarvis, what time is it?" } : new[] { "Jarvis.", "Hey Jarvis, open Blender.", "Jarvis, what time is it?" }) foreach (var vo in new[] { 26, 27, 24, 21, 22, 16, 17, 14, 18, 3, 2, 33, 34, 31, 32 })
        {
            var hi = vo is >= 31 and <= 34; s.Set(hi ? "voice.local.hi" : "voice.local.en", vo.ToString(), Origin.Owner); var all = new List<float>(new float[12000]); await foreach (var x in v.Speak(t, hi ? "hinglish" : "en", default)) all.AddRange(x); all.AddRange(new float[19200]);
            using var st = r.CreateStream(); st.AcceptWaveform(16000, Wav.Resample([.. all], 24000, 16000)); st.InputFinished(); while (r.IsReady(st)) r.Decode(st); var tok = string.Join(" ", r.GetResult(st).Tokens.TakeWhile(q => !q.Contains("OPEN") && !q.Contains("WHAT") && q != "▁O" && q != "▁WH")); seen[tok] = seen.GetValueOrDefault(tok) + 1;
        }
        foreach (var (a, n) in seen.OrderByDescending(x => x.Value)) Console.WriteLine($"{n}  {a}");
    }
}
