# Джаз для трейлера Google Play (65 с, 120 BPM, свінг). Усе синтезовано тут — без авторських прав.
# Rhodes (FM), контрабас (walking bass), щітки й райд, приглушена труба. Сцени трейлера — на долях:
# 0–4.5 ніч (лише рояль) · 4.5 бас · 9.5 логотип (щітки) · 13.5 увесь бенд · 19–29 монтаж карти (соло)
# · 44.5–59.5 соло знову · 59.5 фінальний акорд.
# python jazz.py out.wav [тривалість]
import numpy as np, wave, sys

SR = 44100
D = float(sys.argv[2]) if len(sys.argv) > 2 else 65.0
N = int(SR * D)
L = np.zeros(N); R = np.zeros(N)
BEAT = 0.5; BAR = 4 * BEAT
SW = BEAT * 2 / 3  # свінгова друга восьма
rng = np.random.default_rng(7)

def hz(n): return 440.0 * 2 ** ((n - 69) / 12)
def place(sig, start, pan=0.0, gain=1.0):
    s = int(start * SR)
    if s >= N: return
    e = min(N, s + len(sig)); sig = sig[:e - s] * gain
    L[s:e] += sig * np.sqrt(0.5 * (1 - pan)); R[s:e] += sig * np.sqrt(0.5 * (1 + pan))
def tt(dur): return np.arange(int(dur * SR)) / SR

# ── Гармонія: ii–V–I–VI у C і міст, по такту на акорд. Ноти — MIDI (без баса). ─────────────────
CH = {
    'Dm9':   (38, [53, 57, 60, 64]),   # F A C E
    'G13':   (43, [53, 59, 64, 69]),   # F B E A
    'Cmaj9': (36, [52, 55, 59, 62]),   # E G B D
    'A7b9':  (45, [55, 58, 61, 67]),   # G Bb C# G
    'Fmaj9': (41, [52, 57, 60, 67]),   # E A C G
    'Fm9':   (41, [51, 56, 60, 67]),   # Eb Ab C G
    'Em7':   (40, [50, 55, 59, 62]),   # D G B D
    'Ebmaj9':(39, [50, 55, 58, 65]),
    'Dm7':   (38, [53, 57, 60, 65]),
    'Db7':   (37, [53, 59, 60, 65]),   # tritone sub
}
FORM = ['Dm9', 'G13', 'Cmaj9', 'A7b9', 'Dm9', 'G13', 'Cmaj9', 'Cmaj9',
        'Fmaj9', 'Fm9', 'Em7', 'A7b9', 'Dm7', 'Db7', 'Cmaj9', 'A7b9']
def chord(bar): return CH[FORM[bar % len(FORM)]]

def level(x):  # інтенсивність секцій
    if x < 4.5: return 0
    if x < 9.5: return 1
    if x < 13.5: return 2
    if x < 59.5: return 3
    return 4  # фінал
FINAL = 59.5

# ── Інструменти ───────────────────────────────────────────────────────────────────────────────
def rhodes(f, dur, vel=1.0):
    t = tt(dur + 1.2)
    env = np.exp(-t * 2.2) * np.minimum(1, t / 0.004)
    rel = np.clip((dur + 1.2 - t) / 1.2, 0, 1)
    mi = 1.6 * np.exp(-t * 9) + 0.25
    s = np.sin(2 * np.pi * f * t + mi * np.sin(2 * np.pi * f * t))
    s += 0.18 * np.sin(2 * np.pi * 2 * f * t) * np.exp(-t * 4)
    trem = 1 + 0.12 * np.sin(2 * np.pi * 4.8 * t)
    return s * env * rel * trem * vel

def bass(f, dur, vel=1.0):
    t = tt(dur + 0.25)
    env = np.minimum(1, t / 0.006) * np.exp(-t * 3.0) * np.clip((dur + 0.25 - t) / 0.12, 0, 1)
    s = np.sin(2 * np.pi * f * t) + 0.45 * np.sin(2 * np.pi * 2 * f * t) * np.exp(-t * 5) + 0.12 * np.sin(2 * np.pi * 3 * f * t) * np.exp(-t * 8)
    thump = 0.5 * np.sin(2 * np.pi * f * 0.5 * t) * np.exp(-t * 30)
    return (s + thump) * env * vel

PARTIALS = np.array([3.0, 4.16, 5.43, 6.79, 8.21, 10.3]) * 1000
def ride(vel=1.0, dur=1.4):
    t = tt(dur)
    s = sum(np.sin(2 * np.pi * p * t + rng.uniform(0, 6.28)) for p in PARTIALS) / len(PARTIALS)
    n = rng.standard_normal(len(t)); n = np.diff(np.concatenate([[0], n]))  # хай-пас
    env = np.exp(-t * 3.2) * np.minimum(1, t / 0.002)
    ping = np.exp(-t * 40)
    return (0.55 * s * env + 0.35 * n * env * 0.5 + 0.4 * s * ping) * vel

def hat(vel=1.0):
    t = tt(0.09); n = rng.standard_normal(len(t)); n = np.diff(np.concatenate([[0], n]))
    return n * np.exp(-t * 60) * vel * 0.5

def brush(vel=1.0, dur=0.32):
    t = tt(dur); n = rng.standard_normal(len(t))
    # «шурх» щіткою: м'який шум із повільною атакою, трохи відфільтрований
    k = np.ones(6) / 6; n = np.convolve(n, k, 'same')
    env = np.minimum(1, t / 0.03) * np.exp(-t * 9)
    return n * env * vel

def kick(vel=1.0):
    t = tt(0.3); f = 55 + 60 * np.exp(-t * 35)
    return np.sin(2 * np.pi * np.cumsum(f) / SR) * np.exp(-t * 14) * vel

def trumpet(f, dur, vel=1.0):  # приглушена труба: пила крізь фільтр, вібрато наприкінці
    t = tt(dur + 0.12)
    vib = 1 + 0.006 * np.sin(2 * np.pi * 5.5 * t) * np.clip((t - 0.15) / 0.2, 0, 1)
    ph = 2 * np.pi * np.cumsum(f * vib) / SR
    s = sum(np.sin(k * ph) / k ** 1.3 for k in range(1, 9))
    br = np.clip(t / 0.05, 0, 1)  # «дух» на атаці
    env = np.minimum(1, t / 0.035) * np.clip((dur + 0.12 - t) / 0.1, 0, 1) * (0.85 + 0.15 * np.exp(-t * 6))
    air = rng.standard_normal(len(t)) * 0.04 * np.exp(-t * 20)
    out = (s * 0.5 + air) * env * vel
    k = np.ones(5) / 5  # приглушка (wah-wah mute) — м'якше
    return np.convolve(out, k, 'same')

# ── Партії ────────────────────────────────────────────────────────────────────────────────────
bars = int(np.ceil(D / BAR))
for b in range(bars):
    t0 = b * BAR
    if t0 >= FINAL: break
    root, voic = chord(b); lv = level(t0)
    nxt_root = chord(b + 1)[0]
    # Rhodes: Чарльстон (1 і «і» другої), іноді передуючий удар на «і» четвертої
    vel = 0.5 if lv == 0 else 0.42
    hits = [(0, 0.9), (BEAT + SW, 0.35)] if lv else [(0, 1.6)]
    if lv >= 3 and b % 2 == 1: hits.append((3 * BEAT + SW, 0.3))
    for off, dur in hits:
        for i, n in enumerate(voic):
            place(rhodes(hz(n), dur, vel * (0.9 if i else 1.0)), t0 + off + i * 0.006, pan=-0.25, gain=0.16)
    # Walking bass: корінь, терція/квінта, хроматичний підхід до наступного кореня
    if lv >= 1:
        pcs = [root, root + (3 if 'm' in FORM[b % len(FORM)] else 4), root + 7, nxt_root + (1 if (b % 3) else -1)]
        if lv == 1: pcs = [root, None, root + 7, None]
        for k, n in enumerate(pcs):
            if n is None: continue
            place(bass(hz(n), BEAT * 0.92, 1.0 if k == 0 else 0.85), t0 + k * BEAT, pan=0.0, gain=0.32)
    # Барабани: райд «дін, дін-ґа», хет на 2 і 4, щітка на 2 і 4, легкий кік
    if lv >= 2:
        for k in range(4):
            place(ride(0.55 if k % 2 == 0 else 0.45), t0 + k * BEAT, pan=0.35, gain=0.11)
            if k % 2 == 1:
                place(ride(0.32), t0 + k * BEAT + SW, pan=0.35, gain=0.11)
                place(hat(0.7), t0 + k * BEAT, pan=0.2, gain=0.22)
                place(brush(0.8), t0 + k * BEAT - 0.02, pan=-0.1, gain=0.09)
        if lv >= 3: place(kick(0.5), t0, gain=0.25)
        if lv >= 3 and b % 4 == 3: place(brush(1.2, 0.5), t0 + 3 * BEAT + SW, pan=-0.1, gain=0.12)  # акцент перед новою фразою

# Соло труби: фрази з акордових тонів, свінгові восьмі, на монтажі карти й ближче до фіналу
def phrase(start, notes):
    t = start
    for n, d in notes:
        if n is not None: place(trumpet(hz(n), d * 0.95, 0.9), t, pan=0.15, gain=0.16)
        t += d
E = BEAT  # чверть
sw1, sw2 = SW, BEAT - SW  # довга і коротка восьмі свінгу
phrase(19.0, [(74, sw1), (72, sw2), (69, E), (67, E), (None, E),           # Dm9: D C A G
              (71, sw1), (74, sw2), (77, E), (76, E * 2),                  # G13: B D F E
              (None, E), (67, sw1), (71, sw2), (74, E), (76, E),           # Cmaj9
              (79, E * 1.5), (77, sw2), (73, E), (None, E)])               # A7b9: G F C#
phrase(27.0, [(69, sw1), (72, sw2), (76, E), (74, E * 2), (None, E)])
phrase(45.0, [(76, E), (74, sw1), (72, sw2), (69, E), (72, E),
              (74, sw1), (77, sw2), (79, E * 2), (None, E),
              (81, sw1), (79, sw2), (76, E), (74, E), (72, E * 2)])
phrase(53.0, [(None, E), (71, sw1), (74, sw2), (76, E), (79, E * 1.5), (76, sw2), (74, E * 2), (72, E * 2)])

# Фінал: Cmaj9(#11) тремоло Rhodes + бас + «розкат» райда, усе згасає
fin = [52, 55, 59, 62, 66, 71]
for i, n in enumerate(fin):
    place(rhodes(hz(n), 4.0, 0.5), FINAL + i * 0.045, pan=-0.2, gain=0.16)
place(bass(hz(36), 3.5, 1.0), FINAL, gain=0.45)
for k in range(14):
    place(ride(0.12 + 0.03 * k), FINAL + 0.8 + k * 0.08, pan=0.35, gain=0.1)
place(ride(1.0, 4.0), FINAL + 1.95, pan=0.35, gain=0.14)
place(trumpet(hz(76), 2.6, 0.8), FINAL + 0.05, pan=0.15, gain=0.14)

# ── Зала: проста реверберація (експоненційний шум), м'який компресор, нормалізація ────────────────
def reverb(x, sec=1.6, mix=0.18):
    t = tt(sec); ir = rng.standard_normal(len(t)) * np.exp(-t * 3.5); ir[0] = 0
    k = np.ones(8) / 8; ir = np.convolve(ir, k, 'same'); ir /= np.sqrt((ir ** 2).sum())
    n = 1 << int(np.ceil(np.log2(len(x) + len(ir))))
    wet = np.fft.irfft(np.fft.rfft(x, n) * np.fft.rfft(ir, n), n)[:len(x)]
    return x + mix * wet
def highpass(x, fc=38.0):
    # FM Rhodes 1:1 дає складову на 0 Гц (f − f) — без цього фільтра в міксі гул і клацання.
    n = 1 << int(np.ceil(np.log2(len(x))))
    X = np.fft.rfft(x, n); f = np.fft.rfftfreq(n, 1 / SR)
    X *= np.clip((f - fc * 0.6) / (fc * 0.4), 0, 1) ** 2
    return np.fft.irfft(X, n)[:len(x)]
L = reverb(highpass(L)); R = reverb(highpass(R))
fade = np.clip((D - np.arange(N) / SR) / 3.0, 0, 1); fade_in = np.clip(np.arange(N) / SR / 0.3, 0, 1)
L *= fade * fade_in; R *= fade * fade_in
peak = max(np.abs(L).max(), np.abs(R).max())
L = np.tanh(L / peak * 1.3) / np.tanh(1.3); R = np.tanh(R / peak * 1.3) / np.tanh(1.3)
out = np.stack([L, R], 1) * 0.89
with wave.open(sys.argv[1], 'wb') as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR)
    w.writeframes((out * 32767).astype('<i2').tobytes())
print('ok', sys.argv[1], D, 's')
