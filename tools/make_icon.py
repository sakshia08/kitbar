# SPDX-License-Identifier: GPL-3.0-or-later
"""Generates src/Kitbar.App/Assets/kitbar.ico with no dependencies (pure Python + zlib).

Mark: rounded square with a violet->blue gradient and a white "K" built from strokes.
Usage: python3 tools/make_icon.py
"""
import math
import os
import struct
import zlib

SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
SS = 4  # supersampling factor


def seg_dist(px, py, ax, ay, bx, by):
    dx, dy = bx - ax, by - ay
    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy)))
    cx, cy = ax + t * dx, ay + t * dy
    return math.hypot(px - cx, py - cy)


def inside_round_rect(x, y, r):
    # unit square [0,1], corner radius r
    cx = min(max(x, r), 1 - r)
    cy = min(max(y, r), 1 - r)
    return math.hypot(x - cx, y - cy) <= r


def render(size):
    # strokes of the K in unit coords, thicker at small sizes for legibility
    w = 0.14 if size <= 24 else 0.115
    strokes = [((0.34, 0.25), (0.34, 0.75)), ((0.35, 0.53), (0.68, 0.25)), ((0.45, 0.45), (0.69, 0.75))]
    rows = []
    for y in range(size):
        row = bytearray([0])  # filter type none
        for x in range(size):
            acc = [0.0, 0.0, 0.0, 0.0]
            for sy in range(SS):
                for sx in range(SS):
                    u = (x + (sx + 0.5) / SS) / size
                    v = (y + (sy + 0.5) / SS) / size
                    if not inside_round_rect(u, v, 0.22):
                        continue
                    t = (u + v) / 2
                    r, g, b = (124 + (59 - 124) * t, 77 + (130 - 77) * t, 255 + (246 - 255) * t)
                    if any(seg_dist(u, v, *a, *b2) <= w / 2 for a, b2 in strokes):
                        r, g, b = 255, 255, 255
                    acc[0] += r; acc[1] += g; acc[2] += b; acc[3] += 255
            n = SS * SS
            a = acc[3] / n
            if a == 0:
                row += bytes([0, 0, 0, 0])
            else:
                cov = acc[3] / 255
                row += bytes([int(acc[0] / cov), int(acc[1] / cov), int(acc[2] / cov), int(a)])
        rows.append(bytes(row))
    raw = b"".join(rows)

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out = os.path.join(root, "src", "Kitbar.App", "Assets", "kitbar.ico")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    images = [render(s) for s in SIZES]
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = b""
    for s, png in zip(SIZES, images):
        dim = 0 if s >= 256 else s
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(png), offset)
        offset += len(png)
    with open(out, "wb") as f:
        f.write(header + entries + b"".join(images))
    print("wrote", out)


if __name__ == "__main__":
    main()
