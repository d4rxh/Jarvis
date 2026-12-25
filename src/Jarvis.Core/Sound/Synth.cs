namespace Jarvis.Core.Sound;

/// <summary>
/// The shared timeline. The animation and the sound score are both generated from these moments, so a click is heard on
/// the frame in which the part seats. Times are seconds from the first sample.
/// </summary>
public static class Cues
{
    public static class Wake
    {
        public static readonly double[] Lock = [.58, .76, .92, 1.06, 1.18];
        public const double Travel = .46, LeavesIn = 1.24, LeavesShut = 1.66, Ignite = 1.92, Ready = 2.45, Reduce = 2.75, End = 3.4;
    }
    public static class Deepen { public const double Charge = .05, Part = .30, Peak = .98, End = 1.7; }
    public static class Open { public const double Seat = .16, Ignite = .24, End = .6; }
    public static class Close { public const double Shut = .30, Release = .42, End = .8; }
}

/// <summary>
/// Every sound JARVIS makes, synthesised here from oscillators, filtered noise and modal resonators. Nothing is sampled,
/// so there is nothing to license. 48 kHz stereo, with headroom: no sound peaks above -6 dBFS.
/// </summary>
public static class Synth
{
    public const int Rate = 48000;
    public static readonly string[] Names = ["wake", "open", "deepen", "agent", "close", "shutdown", "listen", "heard", "start", "reveal", "tick", "done", "warn", "error", "dismiss"];

    sealed class Mix(double seconds, int seed)
    {
        public readonly double[] L = new double[(int)(seconds * Rate)], R = new double[(int)(seconds * Rate)], Send = new double[(int)(seconds * Rate)]; public readonly Random Rnd = new(seed);
        public void Add(double at, double len, Func<double, double> f, double gain = 1, double pan = 0, double wet = .25)
        {
            int o = (int)(at * Rate), n = (int)(len * Rate); double gl = Math.Cos((pan + 1) * Math.PI / 4), gr = Math.Sin((pan + 1) * Math.PI / 4);
            for (int i = 0; i < n && o + i < L.Length; i++) { if (o + i < 0) continue; var v = f(i / (double)Rate) * gain; L[o + i] += v * gl; R[o + i] += v * gr; Send[o + i] += v * wet; }
        }
        public double Noise() => Rnd.NextDouble() * 2 - 1;
    }

    static double Env(double t, double a, double d) => t < 0 ? 0 : t < a ? t / a : Math.Exp(-(t - a) / d);
    static double S(double x) => Math.Sin(2 * Math.PI * x);
    static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    static double Hump(double t, double p) => t is < 0 or > 1 ? 0 : Math.Pow(Math.Sin(Math.PI * t), p);

    /// <summary>Two-pole resonant filter run over noise; its centre can move.</summary>
    static Func<double, double> Air(Mix m, Func<double, double> freq, double q, Func<double, double> amp)
    {
        double lo = 0, bp = 0;
        return t => { var f = 2 * Math.Sin(Math.PI * Math.Clamp(freq(t), 20, 7000) / Rate); lo += f * bp; var hi = m.Noise() - lo - bp / q; bp += f * hi; return bp * amp(t); };
    }

    /// <summary>Struck metal: a few inharmonic modes plus a one-millisecond contact tick. This is the "seat" of every part.</summary>
    static void Seat(Mix m, double at, double weight, double pitch, double pan, double gain)
    {
        double[] ratio = [1, 1.58, 2.41, 3.37, 4.83, 6.71]; var ph = ratio.Select(_ => m.Rnd.NextDouble()).ToArray();
        m.Add(at, .5, t => { double v = 0; for (int k = 0; k < ratio.Length; k++) v += S(pitch * ratio[k] * t + ph[k]) * Math.Exp(-t / (.085 / (1 + k * .75))) / (1 + k * .7); return v * Math.Min(1, t * 4000); }, gain * .20, pan, .35);
        m.Add(at, .012, Air(m, _ => 5200, 1.2, t => Math.Exp(-t / .0016)), gain * .9, pan, .2);
        if (weight > 0) m.Add(at, .28, t => S(58 * t + 1.1 * (1 - Math.Exp(-t / .016))) * Env(t, .001, .055), gain * weight * .75, 0, .05);
    }

    static void Servo(Mix m, double at, double len, double f0, double f1, double pan, double gain)
    {
        double ph = 0; m.Add(at, len, t => { var u = t / len; ph += (f0 + (f1 - f0) * Smooth(u)) / Rate; return (S(ph) * .5 + S(ph * 2.01) * .22 + S(ph * 3.02) * .12) * Hump(u, 1.4); }, gain * .10, pan, .3);
        m.Add(at, len, Air(m, t => 900 + 2300 * t / len, 3, t => Hump(t / len, 1.6)), gain * .16, pan, .3);
    }

    static void Sub(Mix m, double at, double f0, double f1, double decay, double gain)
    { double ph = 0; m.Add(at, decay * 5, t => { ph += (f1 + (f0 - f1) * Math.Exp(-t / .05)) / Rate; return Math.Tanh(1.5 * S(ph)) * Env(t, .004, decay); }, gain, 0, .12); }

    static void Tone(Mix m, double at, double f, double a, double d, double gain, double pan = 0) =>
        m.Add(at, a + d * 6, t => (S(f * t) + .22 * S(2 * f * t + .1) * Math.Exp(-t / (d * .5)) + .07 * S(3.01 * f * t) * Math.Exp(-t / (d * .3)) + .35 * S(f * 1.0035 * t)) * Env(t, a, d), gain * .5, pan, .5);

    static void Rise(Mix m, double at, double len, double gain, double low = 180, double high = 3200) =>
        m.Add(at, len, Air(m, t => low * Math.Pow(high / low, t / len), 2.4, t => Math.Pow(t / len, 2.2) * Math.Min(1, (len - t) / .012)), gain * .55, 0, .45);

    static (double, Action<Mix>) Recipe(string name) => name switch
    {
        "wake" => (4.2, m =>
        {
            m.Add(0, 2.4, t => (S(41.2 * t) + .5 * S(61.8 * t) + .25 * S(82.5 * t)) * Smooth(t / 1.4) * (1 - Smooth((t - 1.95) / .4)), .17, 0, .1);
            double[] pan = [.55, -.6, .25, -.35, 0]; var run = Cues.Wake.Travel * .8;
            for (int i = 0; i < 5; i++) { Servo(m, Cues.Wake.Lock[i] - run, run, 150 + i * 22, 250 + i * 34, pan[i], .8); Seat(m, Cues.Wake.Lock[i], .55 + i * .11, 640 + i * 46, pan[i], .62 + i * .07); }
            Servo(m, Cues.Wake.LeavesIn, Cues.Wake.LeavesShut - Cues.Wake.LeavesIn, 320, 760, 0, 1.2);
            for (int i = 0; i < 9; i++) Seat(m, Cues.Wake.LeavesIn + .08 + i * .036, 0, 1500 + i * 95, (i - 4) / 7.0, .16);
            Rise(m, Cues.Wake.Ignite - .62, .62, .75);
            Sub(m, Cues.Wake.Ignite, 98, 43, .30, .62); Seat(m, Cues.Wake.Ignite, .4, 430, 0, .5);
            foreach (var (f, d, p) in new[] { (220.0, 0.0, 0.0), (329.63, .015, -.35), (493.88, .03, .35), (739.99, .05, 0) }) Tone(m, Cues.Wake.Ignite + d, f, .012, .52, .15, p);
        }),
        "open" => (1.1, m => { Servo(m, 0, Cues.Open.Seat, 300, 620, 0, .7); Seat(m, Cues.Open.Seat, .35, 900, 0, .42); Tone(m, Cues.Open.Ignite, 493.88, .006, .14, .12); Tone(m, Cues.Open.Ignite + .04, 739.99, .006, .16, .08); }),
        "deepen" => (3.2, m =>
        {
            m.Add(0, Cues.Deepen.Peak, t => (S(49 * t) + .6 * S(73.5 * t)) * Math.Pow(t / Cues.Deepen.Peak, 1.5), .26, 0, .1);
            var span = Cues.Deepen.Peak - Cues.Deepen.Part;
            for (int i = 0; i < 9; i++) { var u = i / 8.0; Seat(m, Cues.Deepen.Part + (span - .06) * (1 - Math.Pow(1 - u, 1.35)) * .96, .12 + u * .25, 1250 - i * 72, (i % 2 == 0 ? -1 : 1) * (.65 - u * .5), .24 + u * .16); }
            Servo(m, Cues.Deepen.Part, span, 190, 610, -.3, 1.1); Servo(m, Cues.Deepen.Part, span, 720, 240, .3, .9);
            Rise(m, .18, Cues.Deepen.Peak - .18, 1.05, 140, 4200);
            Sub(m, Cues.Deepen.Peak, 120, 36.7, .46, .80); Seat(m, Cues.Deepen.Peak, .6, 310, 0, .85);
            foreach (var (f, d, p) in new[] { (146.83, 0.0, 0.0), (220.0, .01, -.4), (349.23, .025, .4), (523.25, .045, -.2), (659.26, .07, .2) }) Tone(m, Cues.Deepen.Peak + d, f, .02, .62, .13, p);
        }),
        "agent" => (.6, m => { Seat(m, 0, .1, 1180, -.2, .30); Tone(m, .01, 587.33, .005, .09, .08, .2); }),
        "close" => (1.0, m => { Servo(m, 0, Cues.Close.Shut, 640, 260, 0, .8); Seat(m, Cues.Close.Shut, .5, 560, 0, .40); }),
        "shutdown" => (2.6, m => { Tone(m, 0, 493.88, .02, .30, .10); Tone(m, .12, 329.63, .02, .35, .12); Servo(m, .1, .8, 620, 120, 0, 1); for (int i = 0; i < 5; i++) Seat(m, .42 + i * .13, .3, 820 - i * 70, (i - 2) / 3.0, .34); m.Add(.2, 1.8, t => S(41.2 * t) * (1 - Smooth(t / 1.7)) * Smooth(t / .2), .24, 0, .1); }),
        "listen" => (.5, m => { Tone(m, 0, 659.26, .006, .07, .13); Tone(m, .055, 880, .006, .10, .12); }),
        "heard" => (.4, m => { Tone(m, 0, 880, .004, .05, .08); Tone(m, .045, 659.26, .004, .08, .08); }),
        "start" => (.45, m => { Seat(m, 0, .25, 1020, 0, .32); Tone(m, .012, 440, .006, .08, .07); }),
        "reveal" => (.8, m => { m.Add(0, .5, Air(m, t => 700 + 3400 * t, 1.6, t => Hump(t / .5, 2)), .16, 0, .5); Tone(m, .16, 987.77, .03, .12, .045, .2); }),
        "tick" => (.12, m => Seat(m, 0, 0, 1900, 0, .14)),
        "done" => (1.0, m => { Seat(m, 0, .3, 760, 0, .26); Tone(m, .015, 440, .006, .17, .13, -.15); Tone(m, .095, 659.26, .006, .26, .14, .15); }),
        "warn" => (1.0, m => { Tone(m, 0, 392, .008, .16, .20); Tone(m, .17, 369.99, .008, .24, .20); Sub(m, 0, 80, 52, .10, .22); }),
        "error" => (1.0, m => { Seat(m, 0, .6, 280, 0, .5); Tone(m, .01, 233.08, .006, .18, .22); Tone(m, .15, 196, .006, .26, .22); }),
        "dismiss" => (.35, m => m.Add(0, .22, Air(m, t => 2600 - 9000 * t, 1.6, t => Hump(t / .22, 2)), .12, 0, .4)),
        _ => throw new ArgumentException($"No sound called “{name}”."),
    };

    /// <summary>Interleaved 16-bit stereo.</summary>
    public static short[] Render(string name)
    {
        var (len, paint) = Recipe(name); var m = new Mix(len, 7 + name.Length * 31 + name[0]); paint(m); int n = m.L.Length; var wl = new double[n]; var wr = new double[n];
        // A small, dark room: four damped delays per side, unequal so the tail is wide but never metallic.
        void Room(double[] o, int[] d) { foreach (var z in d) { double lp = 0; var b = new double[z]; for (int i = 0; i < n; i++) { var y = b[i % z]; lp += (y - lp) * .32; b[i % z] = m.Send[i] + lp * .72; o[i] += y * .25; } } }
        Room(wl, [1487, 1949, 2543, 3191]); Room(wr, [1571, 2063, 2447, 3343]);
        double pl = 0, pr = 0, xl = 0, xr = 0, peak = 1e-9;
        for (int i = 0; i < n; i++)
        {
            double a = Math.Tanh((m.L[i] + wl[i] * .55) * 1.1), b = Math.Tanh((m.R[i] + wr[i] * .55) * 1.1);
            pl = a - xl + .9985 * pl; xl = a; pr = b - xr + .9985 * pr; xr = b; var f = Math.Min(1, (n - i) / (.04 * Rate)); m.L[i] = pl * f; m.R[i] = pr * f;
            peak = Math.Max(peak, Math.Max(Math.Abs(m.L[i]), Math.Abs(m.R[i])));
        }
        var g = Math.Min(1, .5 / peak) * 32767; var s = new short[n * 2];
        for (int i = 0; i < n; i++) { s[2 * i] = (short)(m.L[i] * g); s[2 * i + 1] = (short)(m.R[i] * g); }
        return s;
    }

    public static void WriteWav(string path, short[] s, int rate = Rate, short ch = 2)
    {
        using var w = new BinaryWriter(File.Create(path)); int n = s.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + n); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write(ch); w.Write(rate); w.Write(rate * ch * 2); w.Write((short)(ch * 2)); w.Write((short)16); w.Write("data"u8); w.Write(n);
        w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.AsSpan()));
    }
}
