using Jarvis.Core; using Jarvis.Core.Store; using Jarvis.Service; using Jarvis.Voice;
namespace Jarvis.VoiceLab;
/// <summary>The real recogniser on a real file. subs <file></summary>
public static class Subs
{
    public static async Task Run(string file) { var w0 = System.Diagnostics.Stopwatch.StartNew(); var dir = Directory.CreateTempSubdirectory().FullName; using (var k = new Kernel(dir)) using (var w = new Whisper(k.Settings)) { var o = await Subtitles.Make(file, w.Timed); Console.WriteLine($"{o.Message} verified {o.Verified}, {w0.ElapsedMilliseconds} ms"); } Directory.Delete(dir, true); }
}
