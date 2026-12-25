using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Service;

namespace Jarvis.Tests;

/// <summary>Uses the real FFmpeg on a generated recording whose pauses are known exactly.</summary>
public class MediaTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-media-" + Guid.NewGuid().ToString("n"));
    public MediaTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    static string Run(params string[] a) { var i = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, CreateNoWindow = true }; foreach (var x in a) i.ArgumentList.Add(x); using var p = Process.Start(i)!; var s = p.StandardError.ReadToEnd(); p.WaitForExit(); return s; }

    /// <summary>Picture is white exactly while the tone sounds, and black in the pauses, so sound and picture can be compared afterwards.</summary>
    string Make()
    {
        var f = Path.Combine(_dir, "take.mp4"); const string on = "lt(t,3)+between(t,5,7)+gte(t,8.5)";
        Run("-hide_banner", "-y", "-f", "lavfi", "-i", $"color=black:s=320x180:r=30:d=11.5,format=yuv420p,geq=lum='if(lt(T,3)+between(T,5,7)+gte(T,8.5),235,16)':cb=128:cr=128", "-f", "lavfi", "-i", $"aevalsrc='0.4*sin(2*PI*440*t)*({on})':s=48000:d=11.5", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", f); return f;
    }

    [Fact] public async Task Silence_is_removed_from_a_copy_and_picture_stays_with_sound()
    {
        var f = Make(); var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))); var o = await Media.CutSilence(f); Assert.True(o.Ok && o.Verified, o.Message); var copy = Path.Combine(_dir, "take.tight.mp4");
        Assert.InRange(await Media.Length(copy), 8.5, 8.95); Assert.Equal(hash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        var log = Run("-hide_banner", "-i", copy, "-vf", "blackdetect=d=0.1:pix_th=0.2", "-af", "silencedetect=noise=-35dB:d=0.1", "-f", "null", "-"); double[] T(string p) => [.. Regex.Matches(log, p).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
        var dark = T(@"black_start:([\d.]+)"); var quiet = T(@"silence_start: ([\d.]+)"); Assert.Equal(2, dark.Length); Assert.Equal(2, quiet.Length); for (int i = 0; i < 2; i++) Assert.True(Math.Abs(dark[i] - quiet[i]) < .07, $"picture {dark[i]} and sound {quiet[i]} have drifted apart");
        await Media.CutSilence(f); Assert.True(File.Exists(Path.Combine(_dir, "take.tight-2.mp4"))); // an existing copy is never replaced
    }

    [Fact] public async Task Two_hundred_cuts_do_not_drift()
    {
        var f = Path.Combine(_dir, "long.mp4"); const string on = "lt(mod(t,1.7),0.83)"; Run("-hide_banner", "-y", "-f", "lavfi", "-i", "color=black:s=160x90:r=30000/1001:d=340,format=yuv420p,geq=lum='if(lt(mod(T,1.7),0.83),235,16)':cb=128:cr=128", "-f", "lavfi", "-i", $"aevalsrc='0.4*sin(2*PI*440*t)*{on}':s=48000:d=340", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", f);
        var o = await Media.CutSilence(f); Assert.True(o.Ok && o.Verified, o.Message); var log = Run("-hide_banner", "-ss", "225", "-copyts", "-i", Path.Combine(_dir, "long.tight.mp4"), "-vf", "blackdetect=d=0.1:pix_th=0.2", "-af", "silencedetect=noise=-35dB:d=0.1", "-f", "null", "-"); double[] T(string p) => [.. Regex.Matches(log, p).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
        var dark = T(@"black_start:([\d.]+)").Skip(1).ToArray(); var quiet = T(@"silence_start: ([\d.]+)"); Assert.NotEmpty(dark); Assert.All(dark, d => Assert.True(quiet.Min(q => Math.Abs(q - d)) < .07, $"picture went dark at {d}, nearest silence {quiet.MinBy(q => Math.Abs(q - d))}"));
    }

    [Fact] public async Task A_file_that_is_not_a_video_is_refused_and_nothing_is_written() { var f = Path.Combine(_dir, "x.mp4"); File.WriteAllText(f, "hello"); await Assert.ThrowsAsync<InvalidOperationException>(() => Media.CutSilence(f)); Assert.Single(Directory.GetFiles(_dir)); }

    [Fact] public async Task Subtitles_are_timed_from_the_recording_and_never_replace_a_file()
    {
        var f = Make(); Task<List<Jarvis.Service.Line>> Hear(float[] s, CancellationToken c) => Task.FromResult(new List<Jarvis.Service.Line> { new(0, 3, "First the plan"), new(5, 7, "then a much longer sentence that certainly cannot fit on two short lines of forty two characters each, so it is divided"), new(8.5, 99, "and the end") });
        var o = await Subtitles.Make(f, Hear); Assert.True(o.Ok && o.Verified, o.Message); var t = File.ReadAllText(Path.Combine(_dir, "take.srt")); Assert.StartsWith("1\n00:00:00,000 --> 00:00:03,000\nFirst the plan\n", t); Assert.Contains("00:00:08,500 --> 00:00:11,", t);
        foreach (var l in t.Split('\n').Where(x => x.Length > 0 && !char.IsDigit(x[0]))) Assert.True(l.Length <= 46, l); await Subtitles.Make(f, Hear); Assert.True(File.Exists(Path.Combine(_dir, "take-2.srt"))); Assert.Equal(t, File.ReadAllText(Path.Combine(_dir, "take.srt")));
    }

    [Fact] public void Long_sound_is_divided_in_the_pauses()
    {
        var s = new float[16000 * 70]; for (var i = 0; i < s.Length; i++) s[i] = i / 16000.0 % 10 < 9 ? .3f * MathF.Sin(i * .2f) : 0; var p = Subtitles.Pieces(s); Assert.Equal(0, p[0].From); Assert.Equal(s.Length, p[^1].To); for (var i = 1; i < p.Count; i++) { Assert.Equal(p[i - 1].To, p[i].From); Assert.True(p[i].From / 16000.0 % 10 > 9); } Assert.All(p, x => Assert.True(x.To - x.From <= 26 * 16000));
    }

    [Fact] public async Task The_owner_can_ask_for_it_and_for_a_workspace_in_words()
    {
        using var k = new Kernel(Path.Combine(_dir, "data"), minds: _ => [new Scripted("local")]); var folder = Path.Combine(_dir, "videos"); Directory.CreateDirectory(folder); File.Move(Make(), Path.Combine(folder, "take.mp4")); k.Settings.Set("recordings.folders", folder, Origin.Owner);
        Assert.Contains("take.tight.mp4", (await k.Assistant.Ask("remove the silence from my recording", "cli", false)).Text); Assert.Contains("OBS", (await k.Assistant.Ask("set recording workspace: OBS, Chrome and Discord", "cli", false)).Text); Assert.Equal("OBS, Chrome, Discord", k.Settings.Get("workspace.recording"));
    }
}
