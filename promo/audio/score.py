"""The score and the sounds of the film. Nothing is sampled, everything is worked out here.

    .venv/bin/python audio/score.py out/events-ko.json out/audio-ko.wav [--parts DIR]

100 BPM. The first three beats belong to the hands: letters that are selected, ⌘ and C. The music comes in on beat 3, when the clip leaves the
Mac, so bar n begins on beat 3 + 4n. A plucked bass, a muted guitar, a kick, a rim and a shaker, and the voice of the clip: three notes, long,
long, short, like the three bars it wears on its way (C, D, F). They fit every chord of the piece and come home to F with the icon.
On the dark floor, which is underground, the music goes through a wall. When the message for nobody shows up on the slide it stops dead, and
when it is taken back the tape runs backwards. The times of all sounds come from the stage (film/cues.js).
"""
import json
import os
import sys

import numpy as np
from scipy import signal
from scipy.io import wavfile

SR = 48000
BEAT = 0.6
S16 = BEAT / 4
rng = np.random.default_rng(19)


# ---------------------------------------------------------------------------- small tools
def n_of(sec):
    return int(round(sec * SR))


def ts(sec):
    return np.arange(n_of(sec)) / SR


def hz(m):
    return 440.0 * 2 ** ((m - 69) / 12)


def noise(sec):
    return rng.standard_normal(n_of(sec))


def filt(x, kind, f, order=2):
    return signal.sosfilt(signal.butter(order, f, kind, fs=SR, output="sos"), x, axis=-1)


def edges(x, a=0.0005, r=0.01):
    x = x.copy()
    na, nr = max(1, n_of(a)), max(1, n_of(r))
    x[..., :na] *= np.linspace(0, 1, na)
    x[..., -nr:] *= np.linspace(1, 0, nr)
    return x


def lev(x, db, win=0.02):
    """The same sound with its loudest 20 ms at this level (RMS, dBFS)."""
    p = (x ** 2).sum(axis=0) if x.ndim == 2 else x ** 2
    k = max(1, min(len(p), n_of(win)))
    top = np.sqrt(np.convolve(p, np.ones(k) / k).max() + 1e-20)
    return x * 10 ** (db / 20) / top


def pan2(x, p=0.0):
    a = (p + 1) * np.pi / 4
    return np.vstack([x * np.cos(a), x * np.sin(a)]) * np.sqrt(2) * 0.75


def glide(f):
    """The phase of a tone whose frequency goes like f."""
    return 2 * np.pi * np.cumsum(f) / SR


def modes(sec, parts):
    """Things that are struck: [(frequency, decay in seconds, loudness)]."""
    t = ts(sec)
    return sum(a * np.sin(2 * np.pi * f * t + 0.7 * i) * np.exp(-t / d) for i, (f, d, a) in enumerate(parts))


def swept(x, f, q=1.1):
    """Noise through a band whose middle goes like f (one value per sample), in blocks of 64."""
    out, zi, block = np.zeros_like(x), np.zeros(2), 64
    for i in range(0, len(x), block):
        w = 2 * np.pi * min(float(f[min(i, len(f) - 1)]), SR * 0.45) / SR
        al = np.sin(w) / (2 * q)
        a0 = 1 + al
        out[i:i + block], zi = signal.lfilter([al / a0, 0, -al / a0], [1, -2 * np.cos(w) / a0, (1 - al) / a0], x[i:i + block], zi=zi)
    return out


def shelf(x, f0, db, high=False):
    """A shelving filter (RBJ)."""
    A, w = 10 ** (db / 40), 2 * np.pi * f0 / SR
    al, c, q = np.sin(w) / np.sqrt(2), np.cos(w), 2 * np.sqrt(A) * np.sin(w) / np.sqrt(2)
    s = -1 if high else 1
    b = [A * ((A + 1) - s * (A - 1) * c + q), s * 2 * A * ((A - 1) - s * (A + 1) * c), A * ((A + 1) - s * (A - 1) * c - q)]
    a = [(A + 1) + s * (A - 1) * c + q, -s * 2 * ((A - 1) + s * (A + 1) * c), (A + 1) + s * (A - 1) * c - q]
    return signal.lfilter(np.array(b) / a[0], np.array(a) / a[0], x, axis=-1)


class Bus:
    def __init__(self, sec):
        self.x = np.zeros((2, n_of(sec)))

    def add(self, s, t, p=0.0, gain=1.0):
        s = s if s.ndim == 2 else pan2(s, p)
        i = n_of(t)
        if i < 0:
            s, i = s[:, -i:], 0
        j = min(self.x.shape[1], i + s.shape[1])
        if j > i:
            self.x[:, i:j] += s[:, : j - i] * gain


def room(sec, damp, seed, early=()):
    r, n = np.random.default_rng(seed), n_of(sec)
    t = np.arange(n) / SR
    ir = np.vstack([filt(r.standard_normal(n), "lowpass", damp, 1) for _ in range(2)]) * np.exp(-t / (sec / 6.0))
    ir[:, : n_of(0.004)] *= np.linspace(0, 1, n_of(0.004))
    for k, (d, g) in enumerate(early):
        ir[k % 2, n_of(d)] += g * 8
    return ir / np.sqrt((ir ** 2).sum(axis=1, keepdims=True))


def wet(x, ir):
    return np.vstack([signal.fftconvolve(x[c], ir[c])[: x.shape[1]] for c in range(2)])


# ---------------------------------------------------------------------------- strings, and the voice of the clip
CACHE = {}


def string(m, sec, t60, bright, pick=0.16, seed=0):
    """A plucked string (Karplus and Strong): a burst of noise that goes round in a loop as long as the period and loses its highs."""
    key = ("string", m, round(sec, 3), t60, bright, pick, seed)
    if key in CACHE:
        return CACHE[key]
    f, n = hz(m), n_of(sec)
    period = SR / f
    loss = 0.5 * (1 - bright) + 0.06
    M = int(period - loss)
    frac = period - loss - M
    g = 10 ** (-3 / (f * t60))
    loop = np.convolve([1 - loss, loss], [1 - frac, frac]) * g
    x = np.zeros(n)
    burst = np.random.default_rng(1000 + m * 7 + seed).standard_normal(M)
    burst = signal.lfilter([1 - 0.75 * (1 - bright)], [1, -0.75 * (1 - bright)], burst)
    burst -= burst.mean()
    x[:M] = burst[: min(M, n)]
    d = max(1, int(M * pick))
    x[d:] -= 0.9 * x[:-d].copy()
    a = np.zeros(M + 3)
    a[0] = 1
    a[M: M + 3] -= loop
    y = signal.lfilter([1], a, x)
    CACHE[key] = y / (np.abs(y).max() + 1e-9)
    return CACHE[key]


def cut(y, sec, r=0.03):
    """The finger comes back on the string."""
    y = y.copy()
    i, k = n_of(sec), n_of(r)
    if i < len(y):
        y[i:] *= np.exp(-np.arange(len(y) - i) / k)
    return edges(y, 0.0004, 0.01)


def bass(m, sec, vel=1.0):
    n = sec + 0.12
    t = ts(n)
    y = 0.62 * filt(string(m, n, 1.5, 0.42, 0.11), "lowpass", 1500, 2) + 0.55 * np.sin(2 * np.pi * hz(m) * t) * np.exp(-t / 0.55) * np.minimum(1, t / 0.006)
    return cut(np.tanh(1.5 * y * vel) / 1.5, sec, 0.022)


def mute(m, vel=1.0):
    y = string(m, 0.22, 0.17, 0.5, 0.2)
    return edges(filt(filt(y, "highpass", 110, 1), "lowpass", 3800, 1) * vel, 0.0003, 0.04)


def strum(notes, sec, vel=1.0, up=False, gap=0.007):
    out = np.zeros((2, n_of(sec + 0.3)))
    for k, m in enumerate(notes[::-1] if up else notes):
        y = cut(string(m, sec + 0.2, 1.6, 0.66, 0.14, k), sec, 0.025) * vel * (0.86 + 0.14 * (k % 2))
        s, i = pan2(filt(y, "highpass", 130, 1), -0.35 + 0.23 * k), n_of(k * gap)
        out[:, i: i + s.shape[1]] += s[:, : out.shape[1] - i]
    return out


def voice(m, vel=1.0, sec=1.1):
    """The clip: a small bar of wood that rings a little, struck with felt."""
    f, t = hz(m), ts(sec)
    y = np.zeros((2, len(t)))
    for c, cents in enumerate((-2.5, 2.5)):
        g = f * 2 ** (cents / 1200)
        y[c] = np.sin(2 * np.pi * g * t) * np.exp(-t / 0.34) + 0.22 * np.sin(4 * np.pi * g * t) * np.exp(-t / 0.2) + 0.34 * np.sin(2 * np.pi * 3.98 * g * t) * np.exp(-t / 0.06) + 0.1 * np.sin(2 * np.pi * 9.1 * g * t) * np.exp(-t / 0.016)
    felt = filt(noise(0.03), "bandpass", [900, 4200]) * np.exp(-ts(0.03) / 0.004) * 0.35
    y[:, : len(felt)] += felt
    return edges(y * vel * np.minimum(1, t / 0.0012), 0.0002, 0.08)


def pad(notes, sec, attack, release):
    """A small organ behind a curtain: a few overtones that breathe, each at its own pace."""
    t, r = ts(sec), np.random.default_rng(int(sum(notes)))
    y = np.zeros((2, len(t)))
    for m in notes:
        for h in range(1, 7):
            if hz(m) * h > 5200:
                break
            for c in range(2):
                f = hz(m) * h * 2 ** (r.uniform(-4, 4) / 1200)
                y[c] += h ** -1.55 * np.sin(2 * np.pi * f * t + r.uniform(0, 6.28)) * (0.72 + 0.28 * np.sin(2 * np.pi * r.uniform(0.12, 0.5) * t + r.uniform(0, 6.28)))
    env = np.minimum(1, t / attack) ** 1.4 * np.minimum(1, np.maximum(0, (sec - t) / release)) ** 1.4
    return y * env / len(notes)


# ---------------------------------------------------------------------------- drums
def kick():
    t = ts(0.3)
    y = np.sin(glide(47 + 85 * np.exp(-t / 0.022))) * np.exp(-t / 0.11)
    return edges(np.tanh(2 * y) + filt(noise(0.3), "lowpass", 2600) * np.exp(-t / 0.003) * 0.25, 0.0004, 0.03)


def rim():
    return edges(modes(0.12, [(1720, 0.012, 0.8), (505, 0.018, 0.7), (2650, 0.006, 0.4)]) + filt(noise(0.12), "bandpass", [1200, 6500]) * np.exp(-ts(0.12) / 0.004) * 0.5, 0.0002, 0.02)


def snap():
    t, y = ts(0.16), np.zeros(n_of(0.16))
    for off, g, d in ((0.0, 0.35, 0.003), (0.011, 1.0, 0.016)):
        k = n_of(off)
        y[k:] += filt(noise(0.16), "bandpass", [1500, 3600], 1)[: len(y) - k] * np.exp(-t[: len(y) - k] / d) * g
    return edges(y, 0.0003, 0.03)


def shake():
    t = ts(0.07)
    return edges(filt(noise(0.07), "bandpass", [4800, 11000]) * np.minimum(1, t / 0.012) * np.exp(-t / 0.016), 0.001, 0.01)


# ---------------------------------------------------------------------------- the sounds of the hands
def key_down(big=False, light=False):
    """A cap that hits the plate: a tick on the way and a short wooden thock."""
    b, s = (0.82 if big else 1.0), 0.1
    y = modes(s, [(295 * b, 0.013, 0.9), (760 * b, 0.009, 0.6), (1480 * b, 0.006, 0.45), (2900 * b, 0.003, 0.3)])
    y += filt(noise(s), "bandpass", [600, 5200]) * np.exp(-ts(s) / 0.0045) * 0.5
    y[: n_of(0.012)] += filt(noise(0.012), "highpass", 4200) * np.exp(-ts(0.012) / 0.0012) * 0.35
    if light:
        y = filt(y, "highpass", 480, 1)
    return edges(y, 0.0002, 0.02)


def key_up():
    s = 0.05
    return edges(modes(s, [(1150, 0.006, 0.6), (2350, 0.004, 0.5), (3900, 0.002, 0.3)]) + filt(noise(s), "highpass", 2600) * np.exp(-ts(s) / 0.0025) * 0.4, 0.0002, 0.01)


def mouse():
    out = np.zeros(n_of(0.12))
    for d, g in ((0.0, 1.0), (0.062, 0.5)):
        y = (modes(0.03, [(2450, 0.003, 0.7), (4100, 0.002, 0.5), (640, 0.005, 0.4)]) + filt(noise(0.03), "highpass", 3000) * np.exp(-ts(0.03) / 0.0014) * 0.5) * g
        out[n_of(d): n_of(d) + len(y)] += y
    return edges(out, 0.0002, 0.01)


def finger():
    t = ts(0.13)
    return edges(np.sin(glide(118 + 120 * np.exp(-t / 0.009))) * np.exp(-t / 0.028) + filt(noise(0.13), "bandpass", [700, 3000]) * np.exp(-t / 0.0035) * 0.42, 0.0004, 0.02)


def stamp(soft=False):
    """A word is set down on the floor: felt on wood."""
    t = ts(0.22)
    y = np.sin(glide(88 + 96 * np.exp(-t / 0.014))) * np.exp(-t / 0.042) + filt(noise(0.22), "lowpass", 1100) * np.exp(-t / 0.009) * 0.9 + filt(noise(0.22), "bandpass", [2200, 5200]) * np.exp(-t / 0.0025) * 0.22
    return edges(filt(y, "lowpass", 900, 1) if soft else y, 0.0004, 0.03)


def paper(sec, f0, f1, q=0.9):
    u = np.linspace(0, 1, n_of(sec))
    return edges(swept(noise(sec), f0 * (f1 / f0) ** u, q) * np.sin(np.pi * u ** 0.6) ** 1.5, 0.002, 0.02)


def pop(f0, f1, sec=0.07):
    t = ts(sec)
    return edges(np.sin(glide(f0 + (f1 - f0) * (1 - np.exp(-t / (sec / 3))))) * np.exp(-t / (sec / 3.2)), 0.0006, 0.01)


def bezier(x, x1, y1, x2, y2):
    u = np.linspace(0, 1, 2001)
    at = lambda a, b: ((1 - 3 * b + 3 * a) * u + (3 * b - 6 * a)) * u * u + 3 * a * u
    return np.interp(x, at(x1, x2), at(y1, y2))


def flight(sec, tunnel=False, soft=False, wide=False):
    """The clip goes past: air that is as loud and as bright as it is fast."""
    n = n_of(sec + 0.12)
    u = np.arange(n) / n_of(sec)
    v = np.gradient(bezier(np.clip(u, 0, 1), 0.36, 0.02, 0.12, 1)) * n_of(sec)
    v = signal.filtfilt(*signal.butter(1, 14, fs=SR), v) / 4.0
    v = np.clip(v / (v.max() + 1e-9), 0, 1)
    f = (170 if tunnel else 260) + (1500 if tunnel else 2500) * v ** 1.1
    y = np.vstack([swept(noise(n / SR)[:n], f, 0.75), swept(noise(n / SR)[:n], f * 1.06, 0.75)]) * v ** 1.25
    mix = (y[0] + y[1]) * 0.35
    y = y * (0.8 if wide else 0.5) + mix
    y += np.sin(glide(52 + 60 * v)) * v ** 1.6 * 0.1
    return edges(y * (0.7 if soft else 1), 0.004, 0.05)


MOTIF = (72, 74, 77)


def three(vel=1.0, shift=0, step=S16, order=(0, 1, 2)):
    """Long, long, short."""
    out = np.zeros((2, n_of(2 * step + 1.2)))
    for k, j in enumerate(order):
        y = voice(MOTIF[j] + shift, vel * (0.9, 0.95, 1.0)[k])
        if k == 2:
            y = y * np.exp(-ts(1.1) / 0.16)
        i = n_of(k * step)
        out[:, i: i + y.shape[1]] += y[:, : out.shape[1] - i]
    return out


# ---------------------------------------------------------------------------- the music
CHORDS = {  # notes of the guitar, root of the bass, how far its upper neighbour is
    "Dm": ([50, 57, 60, 65], 38, 10), "G": ([53, 57, 60, 62], 43, 10), "Bb": ([53, 58, 62, 69], 34, 9),
    "C": ([55, 58, 60, 65], 36, 10), "F": ([53, 57, 62, 67], 41, 9),
}
# One entry per bar, two chords when it changes on the third beat, and how much is going on.
BARS = [("Dm", "Dm", "in"), ("Dm", "G", "full"), ("Dm", "Dm", "full"), ("Dm", "G", "full"), ("Bb", "C", "full"), ("Dm", "Dm", "full"), ("F", "F", "full"),
        ("Dm", "Dm", "typing"), ("G", "Bb", "typing"), ("C", "F", "full"), ("F", "Bb", "files"), ("Dm", "Dm", "full"), (None, None, "off"), (None, None, "off"),
        (None, None, "map"), (None, None, "map"), ("Dm", "G", "light"), ("Bb", "C", "pour"), ("F", "F", "end"), ("F", "F", "end")]


def music(total):
    beat = Bus(total)      # kick, rim, snaps, shaker
    low = Bus(total)       # bass
    strings = Bus(total)   # guitar
    air = Bus(total)       # pads
    hall = Bus(total)      # what is sent to the large room
    K, R, N, H = lev(kick(), -13), lev(rim(), -22), lev(snap(), -22), lev(shake(), -38)
    for n, (first, second, mood) in enumerate(BARS):
        t0 = (3 + 4 * n) * BEAT
        odd = n % 2 == 1
        for step in range(16):
            t, name = t0 + step * S16, first if step < 8 else second
            if name is None:
                continue
            chord, root, top = CHORDS[name]
            groove = mood in ("in", "full", "files", "pour")
            # ---- drums
            if groove and (step in (0, 6, 10) or (odd and step == 13)) or mood == "typing" and step in (0, 10) or mood == "light" and step in (0, 10):
                beat.add(K * (1 if step in (0, 10) else 0.72), t)
            if groove and step in (4, 12):
                beat.add(R, t, 0.05); beat.add(N, t, -0.18)
                hall.add(N, t, -0.18, 0.12)
            if mood == "light" and step in (4, 12) or mood == "typing" and step == 12:
                beat.add(N * 0.85, t, -0.18); hall.add(N, t, -0.18, 0.18)
            if groove and n > 0:
                late = 0.003 * rng.standard_normal()
                beat.add(H * (1.5 if step % 4 == 2 else 0.8 if step % 2 == 0 else 0.6), t + late, 0.4)
            # ---- bass
            if mood in ("in", "full"):
                for s, up, length, vel in ((0, 0, 2.4, 1.0), (3, 12, 0.7, 0.7), (6, -2, 0.9, 0.8), (7, 0, 2.2, 0.95), (10, 7, 1.2, 0.85), (12, top, 1.0, 0.75), (14, 12, 0.9, 0.7)):
                    if s == step:
                        low.add(lev(bass(root + up, length * S16, vel), -18 + 20 * np.log10(vel)), t)
            elif mood == "typing" and step in (0, 8):
                low.add(lev(bass(root, 6.5 * S16, 0.9), -18.5), t)
            elif mood == "files" and step in (0, 3, 6, 9):
                low.add(lev(bass({0: 41, 3: 43, 6: 45, 9: 48}[step], 2.4 * S16, 1.0), -16.5), t)
            elif mood == "files" and step in (12, 14):
                low.add(lev(bass({12: 36, 14: 37}[step], 1.4 * S16, 0.8), -19), t)
            elif mood == "light" and step in (0, 7):
                low.add(lev(bass(root, (6 if step == 0 else 2) * S16, 0.9), -19), t)
            elif mood == "pour" and step % 2 == 0:
                low.add(lev(bass(root + (12 if step % 4 == 2 else 0), 1.5 * S16, 0.9), -18.5), t)
            # ---- guitar
            if mood in ("full", "in", "files"):
                if step in (3, 11) and mood != "files":
                    s = lev(strum(chord, 0.9 * S16 if step == 3 else 1.8 * S16, 1.0, up=step == 11), -21)
                    strings.add(s, t); hall.add(s, t, 0, 0.16)
                elif step in (2, 5, 8, 9, 14) or (mood == "files" and step in (3, 11)):
                    strings.add(lev(mute(chord[(step * 3 + n) % 4], 1.0), -26 + rng.uniform(-1.5, 1.5)), t + 0.0025 * rng.standard_normal(), -0.25)
            elif mood == "light" and step in (3, 11):
                s = lev(strum(chord, 1.2 * S16, 1.0, up=step == 11), -25)
                strings.add(s, t); hall.add(s, t, 0, 0.25)
            elif mood == "pour":
                strings.add(lev(mute(chord[step % 4] + (12 if step >= 8 else 0), 1.0), -26.5 + step * 0.35), t, -0.25 + 0.5 * (step % 2))
    # one string is plucked before everything starts
    strings.add(lev(mute(57), -26), 2.75 * BEAT, -0.2)
    b = lambda x: x * BEAT
    # the floor from above: nobody plays, the room does
    for notes, a, z, att, rel, db in (([34, 46, 53, 57, 60, 62], 58, 63.6, 0.7, 1.4, -21), ([36, 48, 55, 58, 60, 65], 62.8, 68, 0.9, 1.6, -22)):
        p = lev(pad(notes, b(z - a), att, rel), db, 0.4)
        air.add(p, b(a)); hall.add(p, b(a), 0, 0.3)
    # home: the chord, the low note and the three notes, one with every line on the screen
    c = lev(strum([41, 48, 53, 57, 62, 67], 4.0, 1.0, gap=0.012), -17)
    strings.add(c, b(75)); hall.add(c, b(75), 0, 0.35)
    low.add(lev(bass(29, 3.6, 1.0), -16), b(75)); low.add(lev(bass(41, 3.2, 0.8), -21), b(75))
    p = lev(pad([41, 53, 57, 60, 62, 67], 4.2, 0.03, 3.2), -23, 0.4)
    air.add(p, b(75)); hall.add(p, b(75), 0, 0.3)
    beat.add(K * 1.3, b(75))
    for k, (m, at, db) in enumerate(((72, 75, -17), (74, 76, -17), (77, 77, -16))):
        y = lev(voice(m, 1.0, 1.8), db)
        y = y * np.exp(-ts(1.8) / 0.22) if k == 2 else y
        strings.add(y, b(at)); hall.add(y, b(at), 0, 0.5)
        strings.add(lev(voice(m - 12, 1.0, 1.8), db - 7), b(at))
    return beat, low, strings, air, hall


# ---------------------------------------------------------------------------- the sounds of the picture
def effects(events, total):
    dry, near, far = Bus(total), Bus(total), Bus(total)   # dry, with a little room, with a lot
    F5 = [72, 74, 77, 79, 81, 84, 86, 89, 91]

    def put(s, t, p=0.0, small=0.12, large=0.0):
        s = s if s.ndim == 2 else pan2(s, p)
        dry.add(s, t); near.add(s, t, 0, small)
        if large:
            far.add(s, t, 0, large)

    for e in events:
        name, t, p, i = e["name"], e["t"], e.get("pan", 0.0), e.get("i", 0)
        if name == "letter":
            put(lev(edges(modes(0.02, [(2100 + 45 * i, 0.003, 1.0), (900, 0.004, 0.4)]), 0.0003, 0.005), -31), t, p)
        elif name == "key":
            put(lev(key_down(e.get("big")), (-14 if e.get("big") else -13.5) - (5 if e.get("soft") else 0)), t, p); put(lev(key_up(), -25 - (4 if e.get("soft") else 0)), e["up"], p)
        elif name == "lift":
            put(lev(pop(330, 720, 0.08), -21), t, p); put(lev(paper(0.13, 1200, 3600), -27), t, p)
        elif name == "fly":
            sec, tun = e["to"] - t, e.get("tunnel")
            s = lev(flight(sec, tun, e.get("soft"), e.get("wide")), -25 if e.get("soft") else -20 if not e.get("short") else -23, 0.06)
            put(s, t, 0, 0.1, 0.5 if tun else 0.08)
        elif name in ("arrive", "found"):
            put(lev(three(1.0, 12 if name == "found" else 0), -18), t, p, 0.15, 0.12)
            put(lev(pop(210, 120, 0.09), -20), t, p)
        elif name == "paste":
            put(lev(stamp(), -20), t, p)
        elif name == "bubble":
            put(lev(pop(410, 900, 0.07), -18), t, p); put(lev(pop(620, 1240, 0.05), -23), t + 0.05, p)
        elif name == "buzz":
            for k in range(2):
                u = ts(0.13)
                y = np.sign(np.sin(2 * np.pi * 158 * u)) * 0.5 + np.sin(2 * np.pi * 158 * u) + filt(noise(0.13), "bandpass", [900, 2600]) * 0.25 * (0.5 + 0.5 * np.sin(2 * np.pi * 158 * u))
                put(lev(edges(filt(y, "lowpass", 1500) * (1 + 0.25 * np.sin(2 * np.pi * 27 * u)), 0.008, 0.02), -19), t + 0.19 * k, p)
        elif name == "mark":
            put(lev(paper(0.18, 1500, 3400, 1.4), -26), t, p)
        elif name == "stamp":
            put(lev(stamp(e.get("soft")), -22 if e.get("soft") else -17 - 1.5 * i), t, p, 0.2)
        elif name == "click":
            put(lev(mouse(), -18), t, p)
        elif name == "digit":
            put(lev(voice(F5[i], 1.0, 0.4), -25), t, p); put(lev(key_down(light=True), -25), t, p)
        elif name == "ok":
            put(lev(voice(77, 1.0, 0.8), -22), t, p, 0.15, 0.15); put(lev(voice(84, 1.0, 0.9), -21), t + S16 / 2, p, 0.15, 0.15)
        elif name == "snip":
            for k in range(3):
                y = modes(0.07, [(4200 + 260 * k, 0.012, 0.6), (6350, 0.008, 0.5), (2900, 0.005, 0.4)]) + filt(noise(0.07), "highpass", 4200) * np.exp(-ts(0.07) / 0.005)
                put(lev(edges(y, 0.0004, 0.01), -22), t + 0.028 * k, p - 0.2 + 0.2 * k)
        elif name == "card":
            put(lev(filt(stamp(), "highpass", 260, 1), -24), t, p)
        elif name == "drop":
            put(lev(voice((65, 67, 69, 72)[i], 1.0, 0.6), -20), t, p, 0.15, 0.1); put(lev(stamp(), -21), t, p)
        elif name == "open":
            put(lev(paper(0.17, 2600, 1100, 0.8), -22), t, p)
        elif name == "dock":
            put(lev(pop(760, 250, 0.09), -19), t, p); put(lev(stamp(True), -21), t, p)
        elif name == "tap":
            put(lev(finger(), -14), t, p)
        elif name == "notch":
            put(lev(edges(modes(0.03, [(1500 if e.get("up") else 980, 0.006, 1.0), (3100, 0.003, 0.4)]), 0.0003, 0.008), -25), t, p)
        elif name == "sent":
            put(lev(voice(72, 1.0, 0.5), -24), t, p); put(lev(voice(79, 1.0, 0.6), -23), t + 0.075, p)
        elif name == "drawer":
            put(lev(paper(0.34, 260, 900, 0.7), -23), t, p); put(lev(stamp(), -21), t + 0.3, p)
        elif name == "riffle":
            fast = np.clip(0.09 / max(e["gap"], 0.012), 0, 6)
            y = filt(noise(0.03), "bandpass", [1500, 5200]) * np.exp(-ts(0.03) / 0.0032) + modes(0.03, [(620, 0.006, 0.35)])
            put(lev(edges(y, 0.0003, 0.008), -24 - 1.6 * fast), t, 0.35 - 0.7 * (i % 2) * 0.6)
        elif name == "type":
            s = key_down(big=e.get("space") or e.get("enter") or e.get("clear"), light=not e.get("enter"))
            put(lev(s, -14 if e.get("enter") else -18 if e.get("space") or e.get("clear") else -18.5 - 0.8 * (i % 2)), t, p - 0.12 + 0.06 * (i % 5)); put(lev(key_up(), -29), t + 0.055, p)
        elif name == "file":
            put(lev(stamp(), -16), t, p, 0.18); put(lev(voice((65, 67, 69, 72)[i], 1.0, 0.8), -19), t, p, 0.15, 0.15); put(lev(paper(0.1, 1800, 900), -27), t - 0.03, p)
        elif name == "notice":
            put(lev(three(), -15), t, p, 0.35)
        elif name == "heart":
            for d, g in ((0.0, -17), (0.16, -21)):
                put(lev(edges(np.sin(glide(44 + 34 * np.exp(-ts(0.2) / 0.02))) * np.exp(-ts(0.2) / 0.06), 0.002, 0.03), g), t + d)
        elif name == "taken":
            put(lev(three(1.0, 0, 0.075, (2, 1, 0)), -19), t, p, 0.2, 0.15)
        elif name == "home":
            put(lev(stamp(), -15), t, p, 0.2, 0.1); put(lev(voice(MOTIF[i] - 12, 1.0, 1.0), -20), t, p, 0.2, 0.3)
        elif name == "word":
            u = ts(1.3)
            boom = np.sin(glide((43.65, 43.65, 43.65, 43.65)[i] + 60 * np.exp(-u / 0.03))) * np.exp(-u / 0.32)
            put(lev(edges(np.tanh(1.6 * boom), 0.0006, 0.1), -13), t); put(lev(stamp(), -13), t, 0, 0.25, 0.5)
        elif name == "run":
            put(lev(voice(F5[(i * 3 + 1) % 7] - 12, 1.0, 0.9), -27), t, p, 0.1, 0.7)
        elif name == "focus":
            for k in range(2):
                y = np.sin(2 * np.pi * 1975 * ts(0.045)) + 0.2 * np.sin(2 * np.pi * 3950 * ts(0.045))
                put(lev(edges(y, 0.002, 0.012), -26), t + 0.085 * k, p)
        elif name == "row":
            put(lev(voice(F5[i] - 12, 1.0, 0.5), -22 + 0.4 * i), t, p, 0.15, 0.15); put(lev(filt(stamp(), "highpass", 260, 1), -25), t, p)
        elif name == "count":
            u, x = 0.0, t
            while x < e["to"]:
                put(lev(edges(modes(0.012, [(3100, 0.002, 1.0)]), 0.0003, 0.003), -37), x, p)
                u = (x - t) / (e["to"] - t); x += 0.05 - 0.032 * np.sin(np.pi * u)
        elif name == "dive":
            sec = e["to"] - t
            u = np.linspace(0, 1, n_of(sec))
            y = np.vstack([swept(noise(sec)[: len(u)], 240 * (26 ** u), 0.9) for _ in range(2)]) * u ** 2.1
            y += np.sin(glide(60 * 4 ** u)) * u ** 2 * 0.25
            put(lev(edges(y, 0.01, 0.006), -17, 0.06), t)
        elif name == "logo":
            u = ts(1.8)
            put(lev(edges(np.tanh(1.8 * np.sin(glide(43.65 + 70 * np.exp(-u / 0.03))) * np.exp(-u / 0.42)), 0.0006, 0.2), -11), t); put(lev(stamp(), -13), t, 0, 0.2, 0.4)
    return dry, near, far


# ---------------------------------------------------------------------------- everything together
def curve(points, n):
    """A line through [(second, value)], one value per sample."""
    return np.interp(np.arange(n) / SR, [p[0] for p in points], [p[1] for p in points])


def build(data):
    dur = data["duration"]
    total, n = dur + 3, n_of(dur)
    ev = {e["name"]: e for e in data["events"]}
    b = lambda x: x * BEAT
    beat, low, strings, air, hall = music(total)
    N = low.x.shape[1]
    # the kick makes room for itself
    env = np.abs(filt(beat.x.mean(axis=0), "lowpass", 160, 2))
    env = signal.lfilter([1 - np.exp(-1 / (SR * 0.03))], [1, -np.exp(-1 / (SR * 0.03))], env)
    duck = 1 - 0.38 * np.clip(env / (np.percentile(env, 99.5) + 1e-9), 0, 1)
    big = room(2.6, 5200, 5)
    m = beat.x + low.x * duck + strings.x * (0.6 + 0.4 * duck) + air.x + wet(hall.x, big) * 0.9
    # underground: through a wall, with the room of a tunnel
    dark = curve([(b(22.5), 0), (b(23.0), 1), (b(26.2), 1), (b(27.0), 0), (b(46.4), 0), (b(46.9), 1), (b(49.7), 1), (b(50.3), 0)], N)
    wall = filt(m, "lowpass", 620, 2) * 0.88
    wall = wall + wet(wall, big) * 0.35
    m = m * (1 - dark) + wall * dark
    # the slide: nothing at all, until it is taken back
    stop, again = b(51), b(56.95)
    tape = m[:, : n_of(stop)].copy()
    gate = curve([(stop - 0.004, 1), (stop, 0), (again, 0), (again + 0.01, 1)], N)
    m = m * gate
    if "rewind" in ev:
        t0, t1 = ev["rewind"]["t"], ev["rewind"]["to"]
        k = n_of(t1 - t0)
        u = np.linspace(0, 1, k)
        head = (stop - 0.05 - (b(51) - b(45)) * (u - np.sin(2 * np.pi * u) / (2 * np.pi) * 0.75)) * SR
        back = np.vstack([np.interp(head, np.arange(tape.shape[1]), tape[c]) for c in range(2)])
        m[:, n_of(t0): n_of(t0) + k] += edges(filt(filt(back, "highpass", 140, 1), "lowpass", 7500, 1), 0.02, 0.04) * 0.9
    m = filt(m, "highpass", 30, 2)
    dry, near, far = effects(data["events"], total)
    s = dry.x + wet(near.x, room(0.42, 7500, 8, ((0.007, 0.5), (0.011, 0.45), (0.017, 0.35)))) * 0.8 + wet(far.x, big) * 0.8
    # the music steps back a little when a hand does something
    loud = np.sqrt(signal.lfilter([1 - np.exp(-1 / (SR * 0.01))], [1, -np.exp(-1 / (SR * 0.01))], (dry.x ** 2).mean(axis=0)) + 1e-12)
    loud = signal.lfilter([1 - np.exp(-1 / (SR * 0.09))], [1, -np.exp(-1 / (SR * 0.09))], loud)
    m = m * (1 - 0.32 * np.clip(loud / 0.06, 0, 1))
    end = curve([(dur - 1.1, 1), (dur - 0.02, 0)], n) ** 1.6
    # a room is never quite silent
    hum = filt(rng.standard_normal((2, n)), "lowpass", 420, 1) * 10 ** (-66 / 20)
    return (m[:, :n] + hum) * end, s[:, :n] * end


def master(x, target=-14.0, ceiling=-1.8):
    import pyloudnorm

    x = x * 10 ** ((target - pyloudnorm.Meter(SR).integrated_loudness(x.T)) / 20)
    top = 10 ** (ceiling / 20)
    for _ in range(2):
        peak = np.abs(signal.resample_poly(x, 4, 1, axis=1)).max(axis=0)[: x.shape[1] * 4].reshape(-1, 4).max(axis=1)
        want = np.minimum(1.0, top / np.maximum(peak, 1e-9))
        look = n_of(0.004)
        want = np.minimum.reduce([np.roll(want, -k) for k in range(0, look, 4)] + [want])
        g, hold, rel = np.empty_like(want), 1.0, np.exp(-1 / (SR * 0.09))
        for i, w in enumerate(want):
            hold = w if w < hold else w + (hold - w) * rel
            g[i] = hold
        smooth = np.ones(look) / look
        x = x * np.minimum(np.convolve(np.pad(g, (look - 1, 0), mode="edge"), smooth, "valid"), 1)
        x = x * 10 ** ((target - pyloudnorm.Meter(SR).integrated_loudness(x.T)) / 20) if _ == 0 else x
    over = np.abs(signal.resample_poly(x, 4, 1, axis=1)).max()
    return x * min(1.0, top / over)


def save(path, x):
    wavfile.write(path, SR, (np.clip(x.T, -1, 1) * 32767).astype(np.int16))


def main():
    data = json.load(open(sys.argv[1]))
    m, s = build(data)
    if "--parts" in sys.argv:
        where = sys.argv[sys.argv.index("--parts") + 1]
        os.makedirs(where, exist_ok=True)
        save(os.path.join(where, "music.wav"), m); save(os.path.join(where, "sounds.wav"), s)
    out = master(shelf(shelf(m + s, 60, -3.0), 4500, 2.0, True))
    save(sys.argv[2], out)
    print(sys.argv[2], "%.2f s" % (out.shape[1] / SR), "peak %.2f dBFS" % (20 * np.log10(np.abs(out).max())))


if __name__ == "__main__":
    main()
