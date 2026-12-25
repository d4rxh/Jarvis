using System.Diagnostics;
using System.Runtime.InteropServices;
using Jarvis.Shell;
using Vortice.Multimedia;
using Vortice.XAudio2;

namespace Jarvis.Spatial;

/// <summary>Plays the prepared sounds and says how much of one has been heard, so motion can follow it.</summary>
public sealed class Score : IDisposable
{
    readonly IXAudio2? _x; readonly IXAudio2MasteringVoice? _m; readonly Dictionary<string, (AudioBuffer B, WaveFormat F)> _b = []; readonly List<IXAudio2SourceVoice> _live = []; readonly Dictionary<string, int> _n = [];
    public float Volume { get; set; } = .8f; public bool Muted { get; set; } public string[] Names { get; }
    public Score()
    {
        var dir = Path.Combine(Assets.Root, "sounds", "v2"); var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.wav") : []; Names = [.. files.Select(f => Path.GetFileNameWithoutExtension(f)!).Order()];
        try { _x = XAudio2.XAudio2Create(); _m = _x.CreateMasteringVoice(); foreach (var f in files) Load(Path.GetFileNameWithoutExtension(f), f); }
        catch (Exception e) { Log.Error("no audio device; running silent", e); _x = null; }
    }
    /// <summary>Adds one 16-bit recording, such as a clip the owner supplied, which lives with their data and not with the program.</summary>
    public bool Load(string name, string path) { if (_b.ContainsKey(name)) return true; var b = File.ReadAllBytes(path); int at = b.AsSpan().IndexOf("data"u8) + 8; if (at < 44 || BitConverter.ToInt16(b, 34) != 16) return false; _b[name] = (new AudioBuffer(b[at..], BufferFlags.EndOfStream), new WaveFormat(BitConverter.ToInt32(b, 24), 16, b[22])); return true; }
    /// <returns>A clock in seconds that follows the audio device.</returns>
    public Func<double> Play(string name, float gain = 1)
    {
        Log.Info($"sound {name} {gain:0.00}"); var w = Stopwatch.StartNew(); if (_x == null || Muted || !_b.TryGetValue(name, out var s)) return () => w.Elapsed.TotalSeconds;
        try
        {
            for (int i = _live.Count - 1; i >= 0; i--) if (_live[i].State.BuffersQueued == 0) { _live[i].DestroyVoice(); _live.RemoveAt(i); }
            // Small things that happen often are never exactly the same twice.
            var v = _x.CreateSourceVoice(s.F); v.Volume = Volume * gain; if (s.B.AudioBytes < 48000 * 4) { var n = _n[name] = _n.GetValueOrDefault(name) + 1; v.SetFrequencyRatio(1 + ((n * 7) % 5 - 2) * .012f, 0); }
            v.SubmitSourceBuffer(s.B); v.Start(); _live.Add(v); double off = 0, last = 0, rate = s.F.SampleRate;
            return () => { var wall = w.Elapsed.TotalSeconds; if (v.NativePointer == 0) return wall + off; var t = v.State.SamplesPlayed / rate; if (t == 0 && last == 0) return wall > .25 ? wall : 0; if (t != last) { last = t; var err = t - (wall + off); off += Math.Abs(err) > .05 ? err : err * .15; } return Math.Max(0, wall + off); };
        }
        catch (Exception e) { Log.Error("play " + name, e); return () => w.Elapsed.TotalSeconds; }
    }
    public void Stop() { foreach (var v in _live) { v.Stop(); v.DestroyVoice(); } _live.Clear(); }
    public void Dispose() { Stop(); _m?.Dispose(); _x?.Dispose(); }
}
