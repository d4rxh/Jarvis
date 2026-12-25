using System.Diagnostics;
using System.Globalization;
using System.Text;
using Jarvis.Core.Guardian;
using Jarvis.Core.Mind;
using Jarvis.Voice;

namespace Jarvis.Service;

public sealed record Line(double From, double To, string Text);

/// <summary>Writes an .srt beside a recording, using the recogniser on this PC. The recording is only read.</summary>
public static class Subtitles
{
    const int Rate = 16000;

    /// <summary>Pieces of at most <paramref name="most"/> seconds, each ending in the quietest moment near its end, so words aren't cut in half.</summary>
    public static List<(int From, int To)> Pieces(float[] s, double most = 26)
    {
        var made = new List<(int, int)>(); int at = 0, max = (int)(most * Rate), look = 8 * Rate, hop = Rate / 20;
        while (at < s.Length)
        {
            if (s.Length - at <= max) { made.Add((at, s.Length)); break; }
            var best = at + max; var low = double.MaxValue; for (var i = at + max - look; i + hop * 4 <= at + max; i += hop) { double e = 0; for (var j = i; j < i + hop * 4; j++) e += s[j] * (double)s[j]; if (e <= low) { low = e; best = i + hop * 2; } }
            made.Add((at, best)); at = best;
        }
        return made;
    }

    /// <summary>At most two lines of 42 characters at a time. Long sentences are divided, and time is shared by length.</summary>
    public static IEnumerable<Line> Fit(Line l)
    {
        var words = l.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries); if (words.Length == 0) yield break; var parts = new List<string>(); var sb = new StringBuilder();
        foreach (var w in words) { if (sb.Length > 0 && sb.Length + 1 + w.Length > 80) { parts.Add(sb.ToString()); sb.Clear(); } if (sb.Length > 0) sb.Append(' '); sb.Append(w); if (sb.Length > 48 && ".!?।".Contains(w[^1])) { parts.Add(sb.ToString()); sb.Clear(); } }
        if (sb.Length > 0) parts.Add(sb.ToString()); double all = parts.Sum(p => p.Length), at = l.From;
        foreach (var p in parts) { var to = at + (l.To - l.From) * p.Length / all; yield return new(at, to, Wrap(p)); at = to; }
    }
    static string Wrap(string t) { if (t.Length <= 42) return t; var mid = t.Length / 2; var cut = Enumerable.Range(0, t.Length).Where(i => t[i] == ' ').OrderBy(i => Math.Abs(i - mid)).FirstOrDefault(-1); return cut < 0 ? t : t[..cut] + "\n" + t[(cut + 1)..]; }

    static string Stamp(double s) => TimeSpan.FromSeconds(Math.Max(0, s)).ToString(@"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture);
    public static string Srt(IEnumerable<Line> lines) { var b = new StringBuilder(); var n = 0; double last = 0; foreach (var l in lines) { var a = Math.Max(last, l.From); var z = Math.Max(a + .3, l.To); b.Append($"{++n}\n{Stamp(a)} --> {Stamp(z)}\n{l.Text}\n\n"); last = z; } return b.ToString(); }

    public static async Task<Outcome> Make(string file, Func<float[], CancellationToken, Task<List<Line>>> hear, Action<double>? at = null, CancellationToken c = default)
    {
        if (!File.Exists(file)) return new(false, "That file doesn't exist."); var length = await Media.Length(file, c); var was = new FileInfo(file); var stamp = (was.Length, was.LastWriteTimeUtc); var pcm = Path.Combine(Path.GetTempPath(), "itachi-" + Guid.NewGuid().ToString("n") + ".pcm");
        try
        {
            var i = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true }; foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-i", file, "-vn", "-ac", "1", "-ar", Rate.ToString(), "-f", "f32le", pcm }) i.ArgumentList.Add(a);
            using var p = Process.Start(i)!; Leash.Hold(p); var err = p.StandardError.ReadToEndAsync(CancellationToken.None); try { await p.WaitForExitAsync(c); } catch (OperationCanceledException) { p.Kill(true); throw; } await err; if (p.ExitCode != 0 || !File.Exists(pcm)) return new(false, "That file has no sound I can read.");
            var b = await File.ReadAllBytesAsync(pcm, c); var s = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, s, 0, s.Length * 4); var lines = new List<Line>();
            foreach (var (from, to) in Pieces(s)) { c.ThrowIfCancellationRequested(); at?.Invoke(from / (double)s.Length); var o = from / (double)Rate; lines.AddRange((await hear(s[from..to], c)).Select(l => l with { From = l.From + o, To = Math.Min(l.To, (to - from) / (double)Rate) + o })); }
            lines = [.. lines.Where(l => l.Text.Trim().Length > 0)]; if (lines.Count == 0) return new(false, "I couldn't hear any speech in it.");
            var dst = Path.ChangeExtension(file, ".srt"); for (var n = 2; File.Exists(dst); n++) dst = Path.Combine(Path.GetDirectoryName(file)!, $"{Path.GetFileNameWithoutExtension(file)}-{n}.srt");
            var text = Srt(lines.SelectMany(Fit)); await File.WriteAllTextAsync(dst, text, new UTF8Encoding(false), c); was.Refresh();
            var good = await File.ReadAllTextAsync(dst, c) == text && lines[^1].To <= length + 1 && stamp == (was.Length, was.LastWriteTimeUtc); return new(true, $"Subtitles are in {Path.GetFileName(dst)}, beside the recording. Read them through before you publish; names can be misheard.", good, new { file = dst, lines = lines.Count, seconds = length });
        }
        finally { File.Delete(pcm); }
    }
}
