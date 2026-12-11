"""Synthesize and verify the six GoldIsComing M2 WAV files.

Run: python tools/gen_sounds.py
Dependencies: Python 3.9+ standard library.
"""

import math
import random
import struct
import wave
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
RATE = 22_050
PCM_SCALE = 32_768
TARGET_DBFS = -3.2
FADE_SAMPLES = round(0.005 * RATE)


def track(seconds):
    return [0.0] * round(seconds * RATE)


def mix_modal(track_samples, start, duration, gain, modes, attack=0.0015):
    """Mix decaying sine modes specified as (frequency, strength, decay in seconds)."""
    first = round(start * RATE)
    count = min(round(duration * RATE), len(track_samples) - first)
    release = min(round(0.010 * RATE), count - 1)
    for i in range(count):
        t = i / RATE
        envelope = min(1.0, t / attack)
        if i >= count - release:
            envelope *= 0.5 - 0.5 * math.cos(math.pi * (count - 1 - i) / release)
        signal = sum(
            strength * math.exp(-t / decay) * math.sin(math.tau * frequency * t)
            for frequency, strength, decay in modes
        )
        track_samples[first + i] += gain * envelope * signal


def mix_texture(track_samples, start, duration, gain, rng, decay):
    """High-pass noise gives the strike a tine-like texture and the roll a soft rasp."""
    first = round(start * RATE)
    count = min(round(duration * RATE), len(track_samples) - first)
    low = 0.0
    for i in range(count):
        noise = rng.uniform(-1.0, 1.0)
        low += 0.27 * (noise - low)
        t = i / RATE
        onset = min(1.0, t / 0.002)
        release = min(1.0, (count - 1 - i) / (0.004 * RATE))
        track_samples[first + i] += (
            gain * (noise - low) * math.exp(-t / decay) * onset * release
        )


def add_coin(samples, time, base, strength, rng, duration=0.11):
    modes = [
        (base, 0.71, duration * 0.25),
        (base * 2.32, 0.24, duration * 0.13),
        (base * 3.85, 0.10, duration * 0.070),
        (base * 0.73, 0.10, duration * 0.23),
    ]
    mix_modal(samples, time, duration, strength, modes)
    mix_texture(samples, time, 0.015, strength * 0.20, rng, 0.003)


def sounds():
    for index, (base, duration) in enumerate(
        [(1850, 0.17), (2180, 0.18), (2540, 0.19)], start=1
    ):
        rng = random.Random(530 + index)
        samples = track(duration)
        add_coin(samples, 0.0, base, 1.0, rng, duration)
        yield f"coin_clink_{index}.wav", samples

    rng = random.Random(868)
    samples = track(0.65)
    for i in range(30):
        progress = i / 29
        start = max(0.0, 0.476 * progress**1.48 + rng.uniform(-0.008, 0.008))
        strength = rng.uniform(0.20, 0.65) * (1.0 - 0.64 * progress)
        add_coin(samples, start, rng.uniform(1260, 2510), strength, rng)
    mix_texture(samples, 0.27, 0.38, 0.035, rng, 0.115)
    yield "cascade.wav", samples

    samples = track(0.90)
    for i, note in enumerate((84, 86, 88, 91, 93, 96)):  # C6-D6-E6-G6-A6-C7
        frequency = 440 * 2 ** ((note - 69) / 12)
        modes = [
            (frequency, 0.80, 0.120),
            (frequency * 2, 0.21, 0.095),
            (frequency * 3.01, 0.075, 0.064),
            (frequency * 4.30, 0.032, 0.045),
        ]
        mix_modal(samples, i * 0.092, 0.44, 0.50 + 0.041 * i, modes, attack=0.004)
    yield "summon.wav", samples

    rng = random.Random(1381)
    samples = track(0.70)
    bell = [(1047, 0.72, 0.17), (1773, 0.35, 0.125), (2772, 0.24, 0.088),
            (4081, 0.14, 0.068), (6127, 0.07, 0.027)]
    mix_modal(samples, 0.0, 0.70, 0.80, bell, attack=0.0025)
    mix_texture(samples, 0.0, 0.023, 0.07, rng, 0.004)
    for i in range(15):
        progress = i / 14
        start = 0.078 + 0.472 * progress**1.36 + rng.uniform(-0.012, 0.012)
        strength = rng.uniform(0.13, 0.39) * (1.0 - 0.70 * progress)
        add_coin(samples, start, rng.uniform(1470, 2500), strength, rng)
    yield "burst.wav", samples


def write_pcm(path, samples):
    for i in range(FADE_SAMPLES):
        fade = 0.5 - 0.5 * math.cos(math.pi * i / (FADE_SAMPLES - 1))
        samples[i] *= fade
        samples[-1 - i] *= fade
    peak = max(map(abs, samples))
    gain = (PCM_SCALE - 1) * 10 ** (TARGET_DBFS / 20) / peak
    pcm = [round(sample * gain) for sample in samples]
    with wave.open(str(path), "wb") as wav:
        wav.setparams((1, 2, RATE, len(pcm), "NONE", "not compressed"))
        wav.writeframes(struct.pack(f"<{len(pcm)}h", *pcm))


def verify(path):
    with wave.open(str(path), "rb") as wav:
        fmt = wav.getnchannels(), wav.getsampwidth(), wav.getframerate(), wav.getcomptype()
        count = wav.getnframes()
        pcm = struct.unpack(f"<{count}h", wav.readframes(count))
    peak = 20 * math.log10(max(map(abs, pcm)) / PCM_SCALE)
    if fmt != (1, 2, RATE, "NONE") or peak > -3.0 or (pcm[0], pcm[-1]) != (0, 0):
        raise ValueError(f"{path.name}: invalid format, level or endpoints")
    print(f"{path.name:18} {count / RATE:.5f} s  {peak:.3f} dBFS  "
          f"{RATE} Hz / signed 16-bit PCM / mono  endpoints=0,0")


def main():
    output = ROOT / "assets" / "audio"
    output.mkdir(parents=True, exist_ok=True)
    for name, samples in sounds():
        path = output / name
        write_pcm(path, samples)
        verify(path)


if __name__ == "__main__":
    main()
