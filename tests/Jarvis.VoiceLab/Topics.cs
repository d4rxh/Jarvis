using Jarvis.Core; using Jarvis.Core.Mind; using Jarvis.Service;
namespace Jarvis.VoiceLab;
/// <summary>Prints what the explainer window would hold for a topic, from the real encyclopedia and picture sources.</summary>
public static class Topics
{
    public static async Task Run(string dir, string[] topics)
    {
        Paths.Data = dir; Console.OutputEncoding = System.Text.Encoding.UTF8;
        foreach (var t in topics)
        {
            await Task.Delay(1500);
            var w = System.Diagnostics.Stopwatch.StartNew(); var f = await Topic.Look(t); Console.WriteLine($"\n##### {t}: {(f == null ? "nothing" : f.Guide.Title + " | " + f.Guide.Line + " | " + f.Source)}  {w.ElapsedMilliseconds} ms"); if (f == null) continue;
            foreach (var b in f.Guide.Tabs) { Console.WriteLine($"[{b.Name}]"); foreach (var c in b.Cards) Console.WriteLine($"   {(c.Label.Length > 0 ? c.Label + " = " : "")}{c.Text}"); }
            w.Restart(); foreach (var p in await Topic.Pictures(f)) Console.WriteLine($"   picture: {p.Line} | {p.Credit} | {new FileInfo(p.Image).Length / 1024} KB"); Console.WriteLine($"   pictures in {w.ElapsedMilliseconds} ms");
            if (f.Guide.Tabs.Length > 0) { var g = f.Guide with { Pictures = await Topic.Pictures(f) }; _ = new Scene("knowledge", [g], f.Source, 60).Checked(Path.Combine(Paths.Data, "media")); }
        }
    }
}
