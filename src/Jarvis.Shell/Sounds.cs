using System.Diagnostics;
using System.Runtime.InteropServices;
using Jarvis.Core.Sound;
using Vortice.Multimedia;
using Vortice.XAudio2;

namespace Jarvis.Shell;

/// <summary>
/// Plays the score and reports how much of it has actually been heard. Cinematic motion takes its time from here, so
/// picture follows sound instead of hoping both started together.
/// </summary>
public sealed class Sounds : IDisposable
{
    readonly IXAudio2? _x; readonly IXAudio2MasteringVoice? _m;
    readonly Dictionary<string, AudioBuffer> _buf = []; readonly Dictionary<string, short[]> _pcm = []; readonly List<IXAudio2SourceVoice> _live = [];
    public float Interface { get; set; } = .7f;
    public float Startup { get; set; } = .8f;
    public bool Muted { get; set; }

    public Sounds()
    {
        try { _x = XAudio2.XAudio2Create(); _m = _x.CreateMasteringVoice(); }
        catch (Exception e) { Log.Error("no audio device; running silent", e); _x = null; }
    }

    /// <summary>Synthesis takes real time, so it happens once, off the UI thread, before anything needs it.</summary>
    public void Prepare() { foreach (var n in Synth.Names) Pcm(n); }
    short[] Pcm(string n) { lock (_pcm) { if (!_pcm.TryGetValue(n, out var p)) _pcm[n] = p = Synth.Render(n); return p; } }

    public Clock Play(string name)
    {
        var vol = name is "wake" or "shutdown" ? Startup : Interface;
        if (_x == null || Muted || vol <= 0) return new(null);
        try
        {
            for (int i = _live.Count - 1; i >= 0; i--) if (_live[i].State.BuffersQueued == 0) { _live[i].DestroyVoice(); _live.RemoveAt(i); }
            if (!_buf.TryGetValue(name, out var b)) _buf[name] = b = new AudioBuffer(MemoryMarshal.AsBytes(Pcm(name).AsSpan()).ToArray(), BufferFlags.EndOfStream);
            var v = _x.CreateSourceVoice(new WaveFormat(Synth.Rate, 16, 2)); v.Volume = vol; v.SubmitSourceBuffer(b); v.Start(); _live.Add(v);
            return new(v);
        }
        catch (Exception e) { Log.Error("play " + name, e); return new(null); }
    }

    public void Stop() { foreach (var v in _live) { v.Stop(); v.DestroyVoice(); } _live.Clear(); }
    public void Dispose() { Stop(); foreach (var b in _buf.Values) b.Dispose(); _m?.Dispose(); _x?.Dispose(); }

    public sealed class Clock(IXAudio2SourceVoice? voice)
    {
        readonly Stopwatch _w = Stopwatch.StartNew(); double _last, _off;

        /// <summary>Seconds of sound played. Uses wall time when silent, and bridges the 10 ms steps of the audio engine.</summary>
        public double Now
        {
            get
            {
                var wall = _w.Elapsed.TotalSeconds; if (voice == null) return Math.Max(0, wall + _off);
                if (voice.NativePointer == 0) { voice = null; return Math.Max(0, wall + _off); }
                var s = voice.State.SamplesPlayed / (double)Synth.Rate;
                if (s == 0 && _last == 0) return wall > .25 ? wall : 0; // an engine that never starts must not freeze the picture
                if (s != _last) { _last = s; var err = s - (wall + _off); _off += Math.Abs(err) > .05 ? err : err * .15; }
                return Math.Max(0, wall + _off);
            }
        }
    }
}
