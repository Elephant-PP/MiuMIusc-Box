"""Rebuild sounds.pack from native/sounds. Run without arguments after changing a WAV.

Every sample is stored losslessly: 16-bit mono PCM -> linear prediction per 4096-sample
block -> Rice-coded residual. SoundPack.cs decodes it and the audio tests compare the
result with the WAV files bit for bit. Needs numpy.
"""
from pathlib import Path
import struct
import numpy as np

BLOCK, PART, ORDERS = 4096, 128, (0, 1, 2, 4, 8, 12, 16)
HISTORY = max(ORDERS)


def read_wav(path):
    data = path.read_bytes()
    assert data[:4] == b"RIFF" and data[8:12] == b"WAVE", path
    pos, rate = 12, 0
    while pos < len(data):
        name, size = data[pos:pos + 4], struct.unpack_from("<I", data, pos + 4)[0]
        if name == b"fmt ":
            kind, channels, rate, _, _, bits = struct.unpack_from("<HHIIHH", data, pos + 8)
            assert (kind, channels, bits) == (1, 1, 16), f"{path}: only 16-bit mono PCM is supported"
        elif name == b"data":
            return rate, np.frombuffer(data, "<i2", size // 2, pos + 8).astype(np.int64)
        pos += 8 + size + (size & 1)
    raise ValueError(f"{path}: no data chunk")


class Bits:
    def __init__(self):
        self.chunks = []

    def put(self, value, count):
        self.chunks.append(((int(value) >> np.arange(count - 1, -1, -1)) & 1).astype(np.uint8))

    def rice(self, codes, k):
        quotient = codes >> k
        ends = np.cumsum(quotient + 1 + k)
        out = np.zeros(int(ends[-1]), np.uint8)
        stops = ends - k - 1
        out[stops] = 1
        for bit in range(k):
            out[stops + 1 + bit] = (codes >> (k - 1 - bit)) & 1
        self.chunks.append(out)

    def bytes(self):
        return np.packbits(np.concatenate(self.chunks)).tobytes()


def predictor(samples, order):
    if order == 0:
        return np.zeros(0, np.int64), 0
    x = samples * np.sqrt(np.hanning(len(samples) + 2)[1:-1])
    auto = np.array([np.dot(x[:len(x) - lag], x[lag:]) for lag in range(order + 1)])
    if auto[0] == 0:
        return None
    matrix = auto[np.abs(np.subtract.outer(np.arange(order), np.arange(order)))]
    exact = np.linalg.solve(matrix + np.eye(order) * auto[0] * 1e-9, auto[1:])
    shift = int(np.clip(12 - np.floor(np.log2(np.abs(exact).max())), 0, 20))
    coefficients = np.round(exact * (1 << shift)).astype(np.int64)
    return (coefficients, shift) if np.abs(coefficients).max() < 1 << 14 else None


def rice_plan(residual):
    codes = np.where(residual >= 0, 2 * residual, -2 * residual - 1)
    plan, bits = [], 0
    for start in range(0, len(codes), PART):
        part = codes[start:start + PART]
        cost, k = min((int((part >> k).sum()) + len(part) * (k + 1), k) for k in range(16))
        plan.append((k, part))
        bits += cost + 4
    return bits, plan


def encode(samples):
    out = Bits()
    padded = np.concatenate([np.zeros(HISTORY, np.int64), samples])
    for start in range(0, len(samples), BLOCK):
        block = samples[start:start + BLOCK]
        best = None
        for order in ORDERS:
            found = predictor(padded[HISTORY + start - order:HISTORY + start + len(block)].astype(float), order) \
                if order < len(block) else None
            if found is None:
                continue
            coefficients, shift = found
            predicted = np.zeros(len(block), np.int64)
            for lag, c in enumerate(coefficients, 1):
                predicted += c * padded[HISTORY + start - lag:HISTORY + start - lag + len(block)]
            bits, plan = rice_plan(block - (predicted >> shift))
            if best is None or bits + order * 15 < best[0]:
                best = bits + order * 15, coefficients, shift, plan
        _, coefficients, shift, plan = best
        out.put(len(coefficients), 5)
        out.put(shift, 5)
        for c in coefficients:
            out.put(c & 0x7FFF, 15)
        for k, part in plan:
            out.put(k, 4)
            out.rice(part, k)
    return out.bytes()


if __name__ == "__main__":
    here = Path(__file__).resolve().parent
    sounds = here.parent.parent / "native" / "sounds"
    files = sorted(sounds.glob("*.wav")) + sorted((sounds / "fl").glob("*.wav"))
    table, body = bytearray(struct.pack("<4sH", b"MBS1", len(files))), bytearray()
    for path in files:
        rate, samples = read_wav(path)
        name, data = path.relative_to(sounds).with_suffix("").as_posix().encode(), encode(samples)
        table += struct.pack("<B", len(name)) + name + struct.pack("<iiii", rate, len(samples), len(body), len(data))
        body += data
    (here / "sounds.pack").write_bytes(table + body)
    print(f"{len(files)} samples, {sum(p.stat().st_size for p in files):,} -> {len(table) + len(body):,} bytes")
