# Renders the Snapus icon (blue tile, white selection corners, red arrow) into a multi-size PNG-based ICO.
import math, struct, sys, zlib

def seg(px, py, ax, ay, bx, by):
    dx, dy = bx - ax, by - ay
    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy)))
    return math.hypot(px - ax - t * dx, py - ay - t * dy)

def rrect(px, py, x0, y0, x1, y1, r):
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    qx, qy = abs(px - cx) - ((x1 - x0) / 2 - r), abs(py - cy) - ((y1 - y0) / 2 - r)
    return math.hypot(max(qx, 0), max(qy, 0)) + min(max(qx, qy), 0) - r

A, B, L = 0.20, 0.80, 0.20
CORNERS = [(A, A, 1, 1), (B, A, -1, 1), (A, B, 1, -1), (B, B, -1, -1)]
TIP, TAIL = (0.64, 0.36), (0.36, 0.64)
d = (TAIL[0] - TIP[0], TAIL[1] - TIP[1]); n = math.hypot(*d); d = (d[0] / n, d[1] / n)
def rot(v, a): return (v[0] * math.cos(a) - v[1] * math.sin(a), v[0] * math.sin(a) + v[1] * math.cos(a))
HEAD = [rot(d, a) for a in (0.6, -0.6)]

def sample(x, y, w):
    col = (0, 0, 0, 0)
    if rrect(x, y, 0.04, 0.04, 0.96, 0.96, 0.22) <= 0:
        t = y
        col = (int(0x29 + (0x15 - 0x29) * t), int(0x8B + (0x5A - 0x8B) * t), int(0xF2 + (0xC8 - 0xF2) * t), 255)
        sw = w / 2
        if any(min(seg(x, y, cx, cy, cx + sx * L, cy), seg(x, y, cx, cy, cx, cy + sy * L)) <= sw for cx, cy, sx, sy in CORNERS):
            col = (255, 255, 255, 255)
        if seg(x, y, *TIP, *TAIL) <= sw or any(seg(x, y, *TIP, TIP[0] + h[0] * 0.17, TIP[1] + h[1] * 0.17) <= sw for h in HEAD):
            col = (255, 82, 82, 255)
    return col

def render(size, ss=4):
    w = 0.10 if size <= 24 else 0.085
    rows = []
    for j in range(size):
        row = bytearray([0])
        for i in range(size):
            acc = [0, 0, 0, 0]
            for sj in range(ss):
                for si in range(ss):
                    c = sample((i + (si + 0.5) / ss) / size, (j + (sj + 0.5) / ss) / size, w)
                    acc[0] += c[0] * c[3]; acc[1] += c[1] * c[3]; acc[2] += c[2] * c[3]; acc[3] += c[3]
            a = acc[3]
            row += bytes([round(acc[0] / a), round(acc[1] / a), round(acc[2] / a), round(a / ss / ss)] if a else [0, 0, 0, 0])
        rows.append(bytes(row))
    def chunk(t, data): return struct.pack(">I", len(data)) + t + data + struct.pack(">I", zlib.crc32(t + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"".join(rows), 9)) + chunk(b"IEND", b""))

sizes = [16, 20, 24, 32, 40, 48, 64, 256]
pngs = [render(s) for s in sizes]
out = struct.pack("<HHH", 0, 1, len(sizes)); off = 6 + 16 * len(sizes)
for s, p in zip(sizes, pngs):
    out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(p), off); off += len(p)
open(sys.argv[1], "wb").write(out + b"".join(pngs))
open(sys.argv[1] + ".256.png", "wb").write(pngs[-1]); open(sys.argv[1] + ".32.png", "wb").write(pngs[3])
