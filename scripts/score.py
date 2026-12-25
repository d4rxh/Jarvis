"""Builds every V2 interface sound from scratch. No recording, sample or model is used, so there is nothing to license.

    python scripts/score.py            writes assets/sounds/v2/*.wav (48 kHz, 16-bit, stereo)

Impacts land on the times in assets/cues.json, which the animation reads too.
"""
import json, sys, pathlib
import numpy as np
from scipy.signal import butter, sosfilt, fftconvolve
from scipy.io import wavfile

SR = 48000
ROOT = pathlib.Path(__file__).resolve().parent.parent
CUE = json.loads((ROOT / "assets/cues.json").read_text())
OUT = ROOT / "assets/sounds/v2"
rng = np.random.default_rng(71)


def t(d): return np.arange(int(d * SR)) / SR
def noise(d): return rng.standard_normal(int(d * SR))
def band(x, lo=None, hi=None, order=2):
    if lo and hi: s = butter(order, [lo, hi], "band", fs=SR, output="sos")
    elif lo: s = butter(order, lo, "high", fs=SR, output="sos")
    else: s = butter(order, hi, "low", fs=SR, output="sos")
    return sosfilt(s, x)
def env(d, a, r, curve=3.0):
    """Rise over a seconds, then fall away over the rest."""
    n = int(d * SR); k = max(1, int(a * SR)); e = np.ones(n); e[:k] = np.linspace(0, 1, k) ** 1.5; e[k:] = np.exp(-np.arange(n - k) / SR / r) if n > k else 1
    tail = min(n, int(.02 * SR)); e[-tail:] *= np.linspace(1, 0, tail); return e
def swept(x, f0, f1, q=.5, steps=96):
    """Noise through a band that travels; blocks overlap, so there are no steps to hear."""
    n = len(x); hop = n // steps + 1; w = np.hanning(hop * 2); y = np.zeros(n + hop * 5)
    for i in range(steps):
        a = i * hop - hop; seg = np.zeros(hop * 2); s, e = max(0, a), min(n, a + hop * 2)
        if e <= s: continue
        seg[s - a:e - a] = x[s:e]; f = f0 * (f1 / f0) ** (i / (steps - 1)); lo, hi = f * (1 - q / 2), min(f * (1 + q / 2), 22000)
        y[a + hop:a + hop * 3] += sosfilt(butter(2, [lo, hi], "band", fs=SR, output="sos"), seg * w)
    return y[hop:hop + n]


class Mix:
    def __init__(s, d): s.n = int(d * SR); s.b = np.zeros((s.n, 2))
    def add(s, x, at=0.0, g=1.0, pan=0.0):
        i = int(at * SR); x = np.asarray(x)
        if x.ndim == 1: a = (pan + 1) * np.pi / 4; x = np.stack([x * np.cos(a), x * np.sin(a)], 1) * 1.414
        x = x.copy(); k = min(len(x) // 4, int(.03 * SR)); x[len(x) - k:] *= np.linspace(1, 0, k)[:, None] ** 2  # nothing is cut off short
        e = min(s.n, i + len(x))
        if e > i >= 0: s.b[i:e] += x[:e - i] * g
        return s


# ---- materials ---------------------------------------------------------------------------------------------------------
def steel(f, d=.5, hard=1.0, seed=0):
    """A struck machined part: inharmonic bar modes, the high ones gone first, with the contact itself on top."""
    r = np.random.default_rng(900 + seed); x = np.zeros(int(d * SR)); tt = t(d)
    for i, k in enumerate([1, 1.51, 2.76, 3.46, 5.40, 6.83, 8.93, 11.2]):
        fk = f * k * (1 + r.uniform(-.012, .012))
        if fk > 15000: break
        x += np.sin(2 * np.pi * fk * tt + r.uniform(0, 6.28)) * np.exp(-tt * (9 + 5.5 * i)) * (.9 ** i) * r.uniform(.55, 1)
    return x / 3 + band(noise(d), 2500, 9000) * np.exp(-tt / .004) * .55 * hard
def weight(f0, f1, d=.5, drop=.04, drive=1.6):
    """The mass behind an impact: a short falling tone, driven a little so that small speakers carry it too."""
    tt = t(d); f = f1 + (f0 - f1) * np.exp(-tt / drop); p = 2 * np.pi * np.cumsum(f) / SR
    return np.tanh(np.sin(p) * drive) * np.exp(-tt / (d * .28)) * np.minimum(1, tt / .0015)
def latch(f=420, d=.6, mass=1.0, seed=0):
    """Two contacts a few milliseconds apart: the part arriving, and the part seating."""
    m = Mix(d); m.add(steel(f * 1.7, d * .5, .9, seed), 0, .34); m.add(steel(f, d * .95, 1, seed + 1), .026, .62); m.add(weight(150, 52, d * .8), .026, .85 * mass); m.add(band(noise(.05), 150, 900) * np.exp(-t(.05) / .012), .026, .7); return m.b
def servo(d, f0, f1, seed=0):
    """A small motor under load, with gear noise; it is the movement between two impacts."""
    tt = t(d); u = tt / d; f = f0 + (f1 - f0) * np.sin(u * np.pi / 2); p = 2 * np.pi * np.cumsum(f) / SR; x = np.sin(p + 1.8 * np.sin(p * .5)) * .35 + np.sin(p * 3.01 + .8 * np.sin(p * 2)) * .14
    return (x * (1 + .5 * np.sin(2 * np.pi * 47 * tt)) + swept(noise(d), f0 * 3, f1 * 4, .8) * .5) * np.sin(np.pi * u) ** .7
def air(d, f0, f1, peak=.6, q=.7):
    u = t(d) / d; e = np.where(u < peak, (u / peak) ** 2.2, np.clip((1 - u) / (1 - peak), 0, 1) ** 1.4); return swept(noise(d), f0, f1, q) * e
def mass(d, f, parts=9, rise=0.0, beat=.35, dark=1.1):
    """A low reactor tone: harmonics beating against detuned copies, opening up as it rises. Stereo."""
    tt = t(d); u = tt / d; out = np.zeros((len(tt), 2))
    for c in range(2):
        g = 2 ** (rise * u ** 2 / 12); ph = 2 * np.pi * np.cumsum(f * g) / SR
        for k in range(1, parts + 1):
            a = 1 / k ** dark * np.clip((u * (parts + 2) - (k - 2)) / 2, 0, 1); out[:, c] += a * (np.sin(ph * k + k * c * .9) + .7 * np.sin(ph * k * (1 + .0035 * (1 + c)) + 2 * np.pi * beat * k * tt * .3))
    return np.tanh(out * .55)
def glass(f, d=.7, bright=1.0):
    tt = t(d); x = sum(np.sin(2 * np.pi * f * k * tt + i) * np.exp(-tt * (4.5 + 4 * i)) * a for i, (k, a) in enumerate([(1, 1), (2.01, .42), (2.99, .20 * bright), (4.1, .10 * bright), (5.43, .06 * bright)]))
    return x * np.minimum(1, tt / .003)
def grain(d, rate, f0, f1, seed=0):
    """Fine electrical detail: many tiny contacts, never in time with one another."""
    r = np.random.default_rng(300 + seed); m = Mix(d)
    for _ in range(int(d * rate)):
        at = r.uniform(0, d * .96); f = np.exp(r.uniform(np.log(f0), np.log(f1))); L = r.uniform(.004, .016); m.add(np.sin(2 * np.pi * f * t(L)) * np.hanning(int(L * SR)), at, r.uniform(.15, .8), r.uniform(-.8, .8))
    return m.b
def room(b, size=.9, wet=.16, dark=5200):
    """A large, damped space. It is made here as well: decaying noise, closing from the top."""
    d = size * 1.6; tt = t(d); ir = np.stack([band(noise(d), 180, dark) * np.exp(-tt / (size * .30)) * np.minimum(1, tt / .012) for _ in range(2)], 1); ir /= np.sqrt((ir ** 2).sum(0)); w = np.stack([fftconvolve(b[:, c], ir[:, c]) for c in range(2)], 1); out = np.zeros((len(w), 2)); out[:len(b)] += b; return out + w * wet * 2.2
def wide(x, ms=9):
    """Two slightly different arrivals of the same sound."""
    n = int(ms / 1000 * SR); return np.stack([np.pad(x, (0, n)), np.pad(x, (n, 0))], 1)


def save(name, b, peak=.80, loud=None, fade=.05):
    b = np.array(b, float); b -= b.mean(0); b = band(b.T, 34).T
    if loud: b = b * .62 + band(b.T, 150).T * .45 + band(b.T, 800).T * 1.25          # the weight stays, but a laptop speaker can tell the story too
    a = np.abs(b).max(); b /= a
    if loud: b = np.tanh(b * loud) / np.tanh(loud)
    q = np.abs(b).max(1); last = np.nonzero(q > .0022)[0]; b = b[:min(len(b), last[-1] + int(fade * SR))]; n = int(fade * SR); b[-n:] *= np.linspace(1, 0, n)[:, None] ** 2; b[:24] *= np.linspace(0, 1, 24)[:, None]
    b = b / np.abs(b).max() * peak; OUT.mkdir(parents=True, exist_ok=True); wavfile.write(OUT / f"{name}.wav", SR, (b * 32767).astype(np.int16))
    m = b.mean(1); S = np.abs(np.fft.rfft(m)) ** 2; f = np.fft.rfftfreq(len(m), 1 / SR); print(f"{name:10} {len(b) / SR:5.2f} s   below 250 Hz {S[f < 250].sum() / S.sum() * 100:3.0f}%   centroid {(S * f).sum() / S.sum():5.0f} Hz   rms {20 * np.log10(np.sqrt((b ** 2).mean())):5.1f} dB")


# ---- the score ---------------------------------------------------------------------------------------------------------
def startup():
    c = CUE["boot"]; m = Mix(5.0); ig = c["ignite"]
    m.add(mass(ig + .05, 41.2, 10, rise=12) * (t(ig + .05)[:, None] / ig) ** 1.6, 0, .40); m.add(air(ig, 180, 5200, .94), 0, .30); m.add(grain(ig, 55, 2400, 9000), 0, .10)
    for i, at in enumerate(c["cage"]): m.add(servo(.34, 190 + 40 * i, 420 + 90 * i, i), at - .33, .13, [-.6, .6, 0][i]); m.add(latch([310, 370, 262][i], .7, 1.0, i * 3), at - .026, [.60, .62, .80][i], [-.35, .35, 0][i])
    for i, at in enumerate(c["gimbal"]): m.add(air(.22, 900, 3600, .8), at - .2, .22, [.5, -.5][i]); m.add(latch([520, 610][i], .5, .6, 20 + i), at - .026, .46, [.4, -.4][i])
    m.add(servo(.30, 300, 900, 9), c["lens"] - .30, .16); m.add(latch(230, .9, 1.25, 31), c["lens"] - .026, .78)
    m.b[int((ig - .05) * SR):int(ig * SR)] *= .14
    m.add(weight(170, 36.7, 1.5, .07, 2.2), ig, 1.15); m.add(band(noise(.9), 60, 1800) * np.exp(-t(.9) / .16), ig, .34); d = 2.6; m.add(mass(d, 73.4, 12, 0, .5, 1.25) * np.exp(-t(d) / .85)[:, None], ig, .46)
    for k, f in enumerate([293.66, 440.0, 659.26]): m.add(wide(glass(f, 2.4, .8), 7 + 4 * k), ig + .015 * k, .13)
    m.add(air(.62, 5200, 420, .25), c["travel"], .30, .3); m.add(latch(560, .4, .45, 44), c["dock"] - .04, .30, .55); return room(m.b, 1.3, .20)
def panel():
    c = CUE["panel"]; m = Mix(1.3); m.add(air(.27, 500, 3000, .9), 0, .34); m.add(servo(.22, 260, 520, 3), .05, .12); m.add(latch(395, .55, .85, 5), c["lock"] - .026, .80); m.add(latch(840, .25, .12, 7), c["lock"] + .05, .20, .2); m.add(air(.30, 1400, 6800, .8, .5), c["lock"], .22); m.add(wide(glass(880, .45, .5)), c["glass"], .10); m.add(grain(.5, 60, 3000, 9000, 4), c["glass"], .05); return room(m.b, .6, .12)
def activate():
    m = Mix(1.4); m.add(mass(.5, 55, 8, 7) * env(.5, .42, .05)[:, None], 0, .5); m.add(weight(140, 49, .7), .42, .8); m.add(latch(460, .4, .4, 50), .40, .42); m.add(wide(glass(440, .9, .6)), .44, .20); m.add(wide(glass(660, .9, .5)), .50, .14); m.add(air(.42, 300, 3400, .95), 0, .25); return room(m.b, .8, .16)
def advanced():
    """The eye turns red, its three marks land one by one, it holds its breath, then they spin up and lock into the wheel."""
    c = CUE["deepen"]; pk, sp = c["peak"], c["spin"]; m = Mix(6.4)
    m.add(latch(300, .6, 1.1, 60), c["unlock"] - .026, .70); m.add(band(noise(.35), 300, 2600) * np.exp(-t(.35) / .07), c["unlock"], .26); m.add(air(.5, 240, 2400, .9), c["unlock"], .22)
    for i, at in enumerate(c["cage"]): m.add(air(.24, 700, 3600, .9), at - .23, .22, [-.5, .5, 0][i]); m.add(latch([233, 262, 311][i], .8, 1.2, 90 + 3 * i), at - .026, [.62, .68, .80][i], [-.4, .4, 0][i]); m.add(weight(130, 46, .7), at, .55); m.add(wide(glass([246.9, 293.7, 370.0][i], 1.2, .8)), at, .10)
    for at, g in ((c["cage"][2] + .34, .55), (c["cage"][2] + .50, .38)): m.add(weight(78, 41, .42, .05, 1.3), at, g)                                                       # one heartbeat while it looks at you
    d = pk - .5; m.add(mass(d, 36.7, 14, 19, .7, .95) * (t(d)[:, None] / d) ** 2.6, .5, .62); d = pk - sp; m.add(air(d, 200, 8200, .98, .6), sp, .50); m.add(servo(d, 90, 760, 17) * (t(d) / d) ** 1.2, sp, .20)
    for k in range(1, 15): at = sp + (k / 14) ** (1 / 2.2) * (pk - sp); m.add(air(.10, 500 + 190 * k, 2400 + 260 * k, .7), at - .07, .10 + .016 * k, (-1) ** k * .6)           # each mark passing, closer and closer, exactly as the picture turns
    m.b[int((pk - .045) * SR):int(pk * SR)] *= .10                                                                                                                         # a breath of nothing, then everything
    m.add(weight(210, 30.9, 2.2, .09, 3.0), pk, 1.30); m.add(band(noise(1.4), 45, 900) * np.exp(-t(1.4) / .22), pk, .60); m.add(band(noise(.4), 2000, 9000) * np.exp(-t(.4) / .05), pk, .24); m.add(latch(196, 1.1, 1.4, 120), pk - .026, .80)
    d = 2.8; tail = mass(d, 61.74, 14, 0, 1.1, 1.05) * np.exp(-t(d) / .9)[:, None]; tr = 1 + .35 * np.sin(2 * np.pi * 7.5 * t(d))[:, None] * np.exp(-t(d) / .6)[:, None]; m.add(tail * tr, pk, .62)
    for k, f in enumerate([246.9, 293.7, 370.0, 493.9]): m.add(wide(glass(f, 2.4, 1), 6 + 5 * k), pk + .02 + .012 * k, .10)
    return room(m.b, 1.5, .22, 4200)
def shift():
    m = Mix(2.0); d = .7; m.add(mass(d, 49, 12, 12, .6) * (t(d)[:, None] / d) ** 1.5, 0, .6); m.add(air(d, 260, 5200, .96), 0, .34); m.add(latch(290, .7, 1.1, 130), d - .026, .7); m.add(weight(190, 38.9, 1.1, .07, 2.4), d, 1.0); m.add(wide(glass(293.7, 1.1)), d, .12); m.add(wide(glass(349.2, 1.1)), d + .01, .10); return room(m.b, 1.0, .18, 4600)
def lattice():
    m = Mix(2.2)
    for i in range(12): m.add(steel(820 + 105 * i, .16, .8, 150 + i), .03 + i * .048 * (1 - i * .028), .13 + .012 * i, np.sin(i * 2.1) * .7)
    at = .56; m.add(air(at, 600, 8200, .97, .5), 0, .24); m.add(weight(220, 32.7, 1.5, .08, 2.8), at, 1.1); m.add(band(noise(.8), 60, 1100) * np.exp(-t(.8) / .14), at, .5); d = 1.5; m.add(mass(d, 65.4, 13, 0, 1.2, 1.0) * np.exp(-t(d) / .5)[:, None], at, .5); m.add(wide(glass(311.1, 1.4)), at, .10); m.add(wide(glass(466.2, 1.4)), at + .01, .08); return room(m.b, 1.2, .2, 4400)
def relax():
    c = CUE["relax"]["lock"]; m = Mix(1.7); m.add(mass(c, 73.4, 10, -10) * np.linspace(1, .4, int(c * SR))[:, None], 0, .42); m.add(air(c, 4200, 320, .15), 0, .30); m.add(latch(350, .7, .9, 160), c - .026, .78); m.add(weight(130, 49, .6), c, .5); return room(m.b, .9, .16)
def wake():
    m = Mix(.8); m.add(latch(720, .22, .22, 170), 0, .30); m.add(wide(glass(587.3, .6, .5)), .02, .34); m.add(wide(glass(880, .6, .5)), .085, .36); m.add(weight(120, 73, .22), .02, .30); return room(m.b, .5, .12)
def listen():
    m = Mix(.8); m.add(air(.20, 700, 2600, .85), 0, .20); m.add(wide(glass(440, .5, .3)), .12, .34); m.add(weight(98, 82, .35), .12, .36); m.add(steel(1500, .08, .4, 180), .12, .10); return room(m.b, .5, .12)
def task():
    m = Mix(1.0); m.add(servo(.16, 320, 640, 5), 0, .12); m.add(latch(540, .4, .55, 190), .15, .62); m.add(wide(glass(659.3, .5, .5)), .19, .14); m.add(air(.28, 900, 4200, .4), .16, .16); return room(m.b, .6, .12)
def reveal():
    m = Mix(1.2); m.add(air(.42, 700, 7000, .85, .5), 0, .34); m.add(grain(.55, 110, 2600, 9500, 8), .05, .11); m.add(weight(110, 65, .4), .34, .40); m.add(wide(glass(740, .7, .6)), .36, .20); m.add(wide(glass(1108.7, .6, .4)), .40, .11); return room(m.b, .8, .18)
def cursor():
    m = Mix(.16); m.add(steel(1350, .09, .8, 200), 0, .5); m.add(weight(180, 95, .09), 0, .45); return m.b
def tick():
    m = Mix(.3); m.add(steel(980, .14, .6, 210), 0, .5); m.add(wide(glass(987.8, .22, .3)), .006, .28); m.add(weight(140, 90, .1), 0, .32); return room(m.b, .3, .08)
def research():
    m = Mix(1.7)
    for i, f in enumerate([523.3, 659.3, 784.0]): m.add(steel(900 + 200 * i, .1, .5, 220 + i), .10 * i, .14, [-.6, .6, 0][i]); m.add(wide(glass(f, .8, .4)), .10 * i, .16)
    m.add(air(.34, 600, 3800, .9), 0, .18); m.add(latch(440, .6, .8, 230), .33, .55); m.add(wide(glass(1046.5, 1.1, .5)), .36, .18); return room(m.b, .9, .18)
def done():
    m = Mix(1.5); m.add(latch(480, .5, .75, 240), 0, .52); m.add(wide(glass(587.3, 1.0, .5)), .05, .26); m.add(wide(glass(880, 1.1, .5)), .16, .28); m.add(weight(110, 73.4, .5), .03, .40); return room(m.b, .9, .18)
def warning():
    m = Mix(1.2)
    for i in range(2): x = t(.22); m.add(np.tanh(2.2 * (np.sin(2 * np.pi * 233.1 * x) + .6 * np.sin(2 * np.pi * 277.2 * x))) * env(.22, .006, .10), i * .24, .30); m.add(weight(150, 58, .3), i * .24, .62); m.add(steel(620, .18, .8, 250 + i), i * .24, .20)
    return room(m.b, .6, .12)
def dismiss():
    m = Mix(.6); m.add(air(.26, 4200, 500, .15), 0, .42); m.add(latch(500, .22, .4, 260), .19, .46); return room(m.b, .4, .10)
def shutdown():
    m = Mix(3.0); d = 1.3; m.add(mass(d, 73.4, 11, -24) * np.linspace(1, .25, int(d * SR))[:, None], 0, .5); m.add(air(d, 4600, 160, .06), 0, .30)
    for i, at in enumerate([.42, .66, .84]): m.add(latch([470, 390, 310][i], .5, .7, 270 + 3 * i), at, .42 + .06 * i, [.4, -.4, 0][i])
    m.add(latch(220, 1.0, 1.3, 290), 1.20, .85); m.add(weight(100, 32.7, 1.1, .12), 1.22, .9); return room(m.b, 1.1, .2)


SET = dict(startup=(startup, .90, 1.5), panel=(panel, .62, None), activate=(activate, .68, None), advanced=(advanced, .95, 1.7), shift=(shift, .85, 1.3), lattice=(lattice, .85, 1.3), relax=(relax, .62, None), wake=(wake, .50, None), listen=(listen, .42, None), task=(task, .55, None),
           reveal=(reveal, .50, None), cursor=(cursor, .26, None), tick=(tick, .30, None), research=(research, .55, None), done=(done, .58, None), warning=(warning, .62, None), dismiss=(dismiss, .40, None), shutdown=(shutdown, .80, 1.2))
if __name__ == "__main__":
    for name in sys.argv[1:] or SET: f, p, l = SET[name]; save(name, f(), p, l)
