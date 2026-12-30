#!/usr/bin/env python3
"""Generate K750.ico (the application icon) with only the Python standard
library -- no Pillow needed. Renders a sun + battery motif at several sizes
(supersampled for anti-aliasing) and packs them into a PNG-based .ico.

Run:  python3 tools/make_icon.py        # writes K750.ico in the repo root
"""
import math, os, struct, zlib

SS = 4  # supersampling factor


def blank(w, h):
    return [[0, 0, 0, 0] for _ in range(w * h)]


def over(buf, w, x, y, col):
    """Source-over composite col (r,g,b,a 0..255) onto pixel (x,y)."""
    if x < 0 or y < 0 or x >= w or y >= len(buf) // w:
        return
    i = y * w + x
    sr, sg, sb, sa = col
    a = sa / 255.0
    d = buf[i]
    da = d[3] / 255.0
    oa = a + da * (1 - a)
    if oa <= 0:
        buf[i] = [0, 0, 0, 0]
        return
    for k in range(3):
        buf[i][k] = int(round((col[k] * a + d[k] * da * (1 - a)) / oa))
    buf[i][3] = int(round(oa * 255))


def fill_circle(buf, w, cx, cy, r, col):
    x0, x1 = int(cx - r - 1), int(cx + r + 1)
    y0, y1 = int(cy - r - 1), int(cy + r + 1)
    for y in range(y0, y1 + 1):
        for x in range(x0, x1 + 1):
            if (x + 0.5 - cx) ** 2 + (y + 0.5 - cy) ** 2 <= r * r:
                over(buf, w, x, y, col)


def fill_round_rect(buf, w, x0, y0, x1, y1, rad, col):
    for y in range(int(y0), int(y1) + 1):
        for x in range(int(x0), int(x1) + 1):
            px, py = x + 0.5, y + 0.5
            cx = min(max(px, x0 + rad), x1 - rad)
            cy = min(max(py, y0 + rad), y1 - rad)
            if (px - cx) ** 2 + (py - cy) ** 2 <= rad * rad:
                over(buf, w, x, y, col)


def thick_line(buf, w, ax, ay, bx, by, width, col):
    hw = width / 2.0
    x0, x1 = int(min(ax, bx) - hw - 1), int(max(ax, bx) + hw + 1)
    y0, y1 = int(min(ay, by) - hw - 1), int(max(ay, by) + hw + 1)
    dx, dy = bx - ax, by - ay
    L2 = dx * dx + dy * dy
    for y in range(y0, y1 + 1):
        for x in range(x0, x1 + 1):
            px, py = x + 0.5, y + 0.5
            t = 0.0 if L2 == 0 else ((px - ax) * dx + (py - ay) * dy) / L2
            t = max(0.0, min(1.0, t))
            qx, qy = ax + t * dx, ay + t * dy
            if (px - qx) ** 2 + (py - qy) ** 2 <= hw * hw:
                over(buf, w, x, y, col)


def downsample(buf, W, H, s):
    w, h = W // s, H // s
    out = blank(w, h)
    for y in range(h):
        for x in range(w):
            r = g = b = a = 0
            for yy in range(s):
                for xx in range(s):
                    p = buf[(y * s + yy) * W + (x * s + xx)]
                    pa = p[3]
                    r += p[0] * pa
                    g += p[1] * pa
                    b += p[2] * pa
                    a += pa
            i = y * w + x
            if a > 0:
                out[i] = [int(r / a), int(g / a), int(b / a), int(a / (s * s))]
            else:
                out[i] = [0, 0, 0, 0]
    return out, w, h


def render(size):
    W = H = size * SS
    buf = blank(W, H)
    u = W  # normalized * W
    GREEN = (46, 165, 80, 255)
    GREEN_D = (28, 110, 54, 255)
    SUN = (255, 186, 28, 255)

    # Battery (bottom-left), dark outline then green fill, plus a terminal nub.
    fill_round_rect(buf, W, 0.08 * u, 0.55 * u, 0.70 * u, 0.86 * u, 0.09 * u, GREEN_D)
    fill_round_rect(buf, W, 0.11 * u, 0.58 * u, 0.67 * u, 0.83 * u, 0.07 * u, GREEN)
    fill_round_rect(buf, W, 0.70 * u, 0.655 * u, 0.76 * u, 0.755 * u, 0.02 * u, GREEN_D)
    # two light "charge" bars inside
    fill_round_rect(buf, W, 0.17 * u, 0.63 * u, 0.26 * u, 0.78 * u, 0.02 * u, (235, 255, 240, 230))
    fill_round_rect(buf, W, 0.31 * u, 0.63 * u, 0.40 * u, 0.78 * u, 0.02 * u, (235, 255, 240, 230))

    # Sun (top-right): rays then core.
    cx, cy, r = 0.66 * u, 0.34 * u, 0.16 * u
    for k in range(8):
        ang = k * math.pi / 4
        x0 = cx + math.cos(ang) * (r + 0.03 * u)
        y0 = cy + math.sin(ang) * (r + 0.03 * u)
        x1 = cx + math.cos(ang) * (r + 0.11 * u)
        y1 = cy + math.sin(ang) * (r + 0.11 * u)
        thick_line(buf, W, x0, y0, x1, y1, 0.05 * u, SUN)
    fill_circle(buf, W, cx, cy, r, SUN)
    fill_circle(buf, W, cx, cy, r * 0.62, (255, 214, 92, 255))

    return downsample(buf, W, H, SS)


def png_bytes(buf, w, h):
    raw = bytearray()
    for y in range(h):
        raw.append(0)
        for x in range(w):
            raw += bytes(buf[y * w + x])
    comp = zlib.compress(bytes(raw), 9)

    def chunk(typ, data):
        return struct.pack(">I", len(data)) + typ + data + struct.pack(">I", zlib.crc32(typ + data) & 0xffffffff)

    sig = b"\x89PNG\r\n\x1a\n"
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return sig + chunk(b"IHDR", ihdr) + chunk(b"IDAT", comp) + chunk(b"IEND", b"")


def ico_bytes(imgs):
    n = len(imgs)
    hdr = struct.pack("<HHH", 0, 1, n)
    entries = b""
    offset = 6 + 16 * n
    datas = b""
    for (w, h, png) in imgs:
        entries += struct.pack("<BBBBHHII", w & 0xFF, h & 0xFF, 0, 0, 1, 32, len(png), offset)
        offset += len(png)
        datas += png
    return hdr + entries + datas


def main():
    out = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "K750.ico")
    imgs = []
    for size in (16, 32, 48, 256):
        buf, w, h = render(size)
        imgs.append((w, h, png_bytes(buf, w, h)))
    with open(out, "wb") as f:
        f.write(ico_bytes(imgs))
    print("wrote", out, os.path.getsize(out), "bytes")


if __name__ == "__main__":
    main()
