#!/usr/bin/env python3
"""Where the ink is in a screenshot: the runs of columns (or rows) inside a band that hold something other than
the band's background. For checking alignment and spacing by measurement instead of by eye:

    scripts/wsl-dev.sh shot page
    scripts/wsl-dev.sh ink page x 14 425 360 470        # left and right edges of what one sidebar row shows
    scripts/wsl-dev.sh ink page y 500 1095 520 1241 14  # top and bottom of the player's cover, threshold 14

Coordinates are pixels of the PNG (a full-window screenshot, so physical pixels; a cropped shot is zoomed 2x and
shifted). The background is the band's median luminance; a pixel is ink when it differs from it by more than the
threshold (default 40; lower it for dark pictures, raise it over noisy glass). Runs closer together than `gap`
pixels are joined (default 3). The second line gives the runs in logical pixels for the scale (default 1.5).

No dependencies: the PNG is read with zlib alone (8-bit RGB or RGBA, not interlaced, which is what the
screenshot helper writes).
"""
import struct
import sys
import zlib


def load(path):
    data = open(path, "rb").read()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise SystemExit(f"{path}: not a PNG")
    pos, idat, width, height, bpp = 8, [], 0, 0, 4
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + length]
        if kind == b"IHDR":
            width, height, depth, colour, _, _, interlace = struct.unpack(">IIBBBBB", body)
            if depth != 8 or interlace != 0 or colour not in (2, 6):
                raise SystemExit(f"{path}: only 8-bit RGB / RGBA without interlacing is read")
            bpp = 4 if colour == 6 else 3
        elif kind == b"IDAT":
            idat.append(body)
        pos += 12 + length
    raw = zlib.decompress(b"".join(idat))
    stride = width * bpp
    rows, prev, p = [], bytearray(stride), 0
    for _ in range(height):
        kind = raw[p]
        line = bytearray(raw[p + 1:p + 1 + stride])
        p += 1 + stride
        if kind == 1:
            for i in range(bpp, stride):
                line[i] = (line[i] + line[i - bpp]) & 255
        elif kind == 2:
            for i in range(stride):
                line[i] = (line[i] + prev[i]) & 255
        elif kind == 3:
            for i in range(stride):
                left = line[i - bpp] if i >= bpp else 0
                line[i] = (line[i] + ((left + prev[i]) >> 1)) & 255
        elif kind == 4:
            for i in range(stride):
                a = line[i - bpp] if i >= bpp else 0
                b = prev[i]
                c = prev[i - bpp] if i >= bpp else 0
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                line[i] = (line[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append(line)
        prev = line
    return width, height, bpp, rows


def main(argv):
    if len(argv) < 7 or argv[2] not in ("x", "y"):
        raise SystemExit(__doc__)
    path, axis = argv[1], argv[2]
    x0, y0, x1, y1 = (int(v) for v in argv[3:7])
    threshold = int(argv[7]) if len(argv) > 7 else 40
    gap = int(argv[8]) if len(argv) > 8 else 3
    scale = float(argv[9]) if len(argv) > 9 else 1.5
    width, height, bpp, rows = load(path)
    x1, y1 = min(x1, width), min(y1, height)
    if x0 >= x1 or y0 >= y1:
        raise SystemExit(f"the band {x0},{y0} .. {x1},{y1} is empty (the picture is {width}x{height})")

    def luminance(x, y):
        r, g, b = rows[y][x * bpp], rows[y][x * bpp + 1], rows[y][x * bpp + 2]
        return (r * 299 + g * 587 + b * 114) // 1000

    samples = sorted(luminance(x, y) for y in range(y0, y1, 2) for x in range(x0, x1, 2))
    background = samples[len(samples) // 2]

    def ink(x, y):
        return abs(luminance(x, y) - background) > threshold

    if axis == "x":
        marks, base = [any(ink(x, y) for y in range(y0, y1)) for x in range(x0, x1)], x0
    else:
        marks, base = [any(ink(x, y) for x in range(x0, x1)) for y in range(y0, y1)], y0
    runs, start, last = [], None, None
    for i, mark in enumerate(marks):
        if mark:
            start = i if start is None else start
            last = i
        elif start is not None and i - last > gap:
            runs.append((start + base, last + base))
            start = None
    if start is not None:
        runs.append((start + base, last + base))
    print(f"background {background}, ink along {axis} (px):", " ".join(f"{a}-{b}" for a, b in runs) or "none")
    print(f"logical (/{scale:g}):", " ".join(f"{a / scale:.1f}-{(b + 1) / scale:.1f}" for a, b in runs) or "none")


if __name__ == "__main__":
    main(sys.argv)
