namespace Jarvis.VoiceLab;
public static class Devices
{
    public static void Run()
    {
        var n = 0; double peak = 0, sum = 0; using var m = new Jarvis.Voice.Mic(() => null); m.Heard += f => { n++; foreach (var x in f) { peak = Math.Max(peak, Math.Abs(x)); sum += x * x; } };
        m.Start(); Thread.Sleep(3000); m.Stop(); Console.WriteLine($"microphone “{m.Name}”: {n} frames in 3 s (expected about 94), rms {20 * Math.Log10(Math.Sqrt(sum / Math.Max(1, n * 512)) + 1e-9):0} dB, peak {20 * Math.Log10(peak + 1e-9):0} dB, Windows echo cancellation {(m.Echo ? "on" : "off")}, noise suppression {(m.Noise ? "on" : "off")}");
        using var s = new Jarvis.Voice.Speaker(() => null, () => 0); var w = System.Diagnostics.Stopwatch.StartNew(); s.Play(new float[24000]); s.Drained().Wait(); Console.WriteLine($"speaker: 1.00 s of silence drained in {w.ElapsedMilliseconds} ms"); w.Restart(); s.Play(new float[24000 * 5]); Thread.Sleep(300); var c = System.Diagnostics.Stopwatch.StartNew(); s.Cut(); s.Drained().Wait(); Console.WriteLine($"interruption: silent {c.ElapsedMilliseconds} ms after cut");
    }
}
