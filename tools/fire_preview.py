"""Preview the Legendary card fire without Unity.

A line-for-line numpy port of the fragment shader in
Assets/Resources/Shaders/CardFire.shader, composited additively over the table
colour with a card drawn on top. Renders frames across the flare cycle (calm ->
full flare -> the reveal burst) side by side into one image, so the shader's
look can be tuned by eye. Keep this and the shader in step if you change one.

Usage:  py tools/fire_preview.py [out.png] [name=value ...]
   e.g. py tools/fire_preview.py fire.png lean=1.2 rise=0.6 tongue=26
Needs numpy and Pillow.
"""
import sys

import numpy as np
from PIL import Image

# Defaults = what PackCardFx sets on the material (keep in step with the C#).
PARAMS = dict(card=(240, 336), radius=8, margin=80, tongue=30, stretch=3.0, warp=0.6,
              rise=0.45, lean=0.9, seed=3.1, intensity=1.0)
FRAMES = [("calm", dict(reach=0.35, time=1.0)), ("mid", dict(reach=0.8, time=1.3)),
          ("flare", dict(reach=1.25, time=1.6)), ("reveal", dict(reach=1.3, time=2.0, intensity=1.9))]
QUAD_MARGIN = 1.45   # the fire quad is the card plus this x margin on every side


def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)


def hash21(px, py):
    px, py = np.mod(px * 123.34, 1.0), np.mod(py * 456.21, 1.0)
    dd = px * (px + 45.32) + py * (py + 45.32)
    px, py = px + dd, py + dd
    return np.mod(px * py, 1.0)


def wrap_noise(x, y, period):
    ix, iy = np.floor(x), np.floor(y)
    fx, fy = x - ix, y - iy
    ux, uy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    x0 = ix - period * np.floor((ix + 0.5) / period)
    x1 = (ix + 1) - period * np.floor((ix + 1.5) / period)
    a, b = hash21(x0, iy), hash21(x1, iy)
    c, d = hash21(x0, iy + 1), hash21(x1, iy + 1)
    top = a + (b - a) * ux
    return top + ((c + (d - c) * ux) - top) * uy


def fbm(x, y, period):
    v, amp = 0.0, 0.5
    for _ in range(4):
        v = v + amp * wrap_noise(x, y, period)
        x, y, period, amp = x * 2, y * 2 + 13.7, period * 2, amp * 0.5
    return v / 0.9375


def sd_round_box(px, py, bx, by, r):
    qx, qy = np.abs(px) - bx + r, np.abs(py) - by + r
    return np.hypot(np.maximum(qx, 0), np.maximum(qy, 0)) + np.minimum(np.maximum(qx, qy), 0) - r


def perimeter01(px, py, cx, cy, rr):
    la = 1.5707963 * rr
    total = 4 * cx + 4 * cy + 4 * la
    vx, vy = px - np.clip(px, -cx, cx), py - np.clip(py, -cy, cy)
    in_x, in_y = np.abs(px) <= cx, np.abs(py) <= cy
    s = np.select(
        [in_x & (py > 0), ~in_x & ~in_y & (px > 0) & (py > 0), in_y & (px > 0), ~in_x & ~in_y & (px > 0),
         in_x, ~in_y & (py < 0), in_y],
        [px + cx, 2 * cx + np.arctan2(vx, vy) * rr, 2 * cx + la + (cy - py),
         2 * cx + la + 2 * cy + np.arctan2(-vy, vx) * rr, 2 * cx + 2 * la + 2 * cy + (cx - px),
         4 * cx + 2 * la + 2 * cy + np.arctan2(-vx, -vy) * rr, 4 * cx + 3 * la + 2 * cy + (py + cy)],
        4 * cx + 3 * la + 4 * cy + np.arctan2(vy, -vx) * rr)
    return s / total


def frag(px, py, P):
    bx, by, r = P["card"][0] / 2, P["card"][1] / 2, P["radius"]
    d = sd_round_box(px, py, bx, by, r)
    up = np.clip(py / (by + P["margin"]), -1, 1)
    reach = np.maximum(P["margin"] * P["reach"] * (1 + P["rise"] * up), 1.0)
    n = np.clip(d / reach, 0, 1)

    cx, cy, rr = bx - r, by - r, r + P["margin"] * 0.5
    total = 4 * (cx + cy) + 6.2831853 * rr
    T, t, seed = P["tongue"], P["time"], P["seed"]
    period = max(4.0, 2.0 * np.floor(total / (2.0 * T) + 0.5))
    around = perimeter01(px, py, cx, cy, rr)
    out = np.maximum(d, 0)

    vx, vy = px - np.clip(px, -cx, cx), py - np.clip(py, -cy, cy)
    around = around + out * P["lean"] * (vx / np.maximum(np.hypot(vx, vy), 1e-3)) / total

    body = fbm(around * period * 0.5, out / (T * 4.5) - t * 0.55 + seed * 1.7, period * 0.5)
    tongues = fbm(around * period + (body - 0.5) * P["warp"], out / (T * P["stretch"]) - t * 1.9 + seed, period)
    noise = smoothstep(0.30, 0.70, tongues * 0.7 + body * 0.3)

    h = noise - n * 1.05 + 0.06 * (1 - n)
    alpha = smoothstep(0.0, 0.10, h)
    hx, hy = bx + P["margin"] * QUAD_MARGIN, by + P["margin"] * QUAD_MARGIN
    alpha = alpha * smoothstep(0.0, 14.0, np.minimum(hx - np.abs(px), hy - np.abs(py)))

    temp = np.clip(h * 1.25 + np.exp(-out / 4.0) * 0.7, 0, 1)

    def lerp(a, b, k):
        return a + (np.array(b) - a) * k[..., None]
    col = lerp(np.array([0.55, 0.05, 0.01]), [0.98, 0.25, 0.02], smoothstep(0.00, 0.20, temp))
    col = lerp(col, [1.00, 0.52, 0.05], smoothstep(0.20, 0.45, temp))
    col = lerp(col, [1.00, 0.82, 0.28], smoothstep(0.45, 0.75, temp))
    col = lerp(col, [1.00, 0.98, 0.88], smoothstep(0.85, 1.00, temp))
    col = col * (1 + max(0, P["intensity"] - 1) * 0.6)
    return col, np.clip(alpha * P["intensity"], 0, 1)


def render(P):
    qw = P["card"][0] + 2 * QUAD_MARGIN * P["margin"]
    qh = P["card"][1] + 2 * QUAD_MARGIN * P["margin"]
    W, H = int(qw + 40), int(qh + 40)
    ys, xs = np.mgrid[0:H, 0:W].astype(float)
    px, py = xs - W / 2 + 0.5, (H / 2 - 0.5) - ys          # y up, like the shader's UVs
    col, alpha = frag(px, py, P)
    alpha = np.where((np.abs(px) <= qw / 2) & (np.abs(py) <= qh / 2), alpha, 0)
    img = np.clip(np.array([0.08, 0.11, 0.15]) + col * alpha[..., None], 0, 1)   # additive over the table
    img[sd_round_box(px, py, P["card"][0] / 2, P["card"][1] / 2, P["radius"]) < 0] = [0.10, 0.12, 0.22]
    return Image.fromarray((img * 255).astype(np.uint8))


def main():
    out = "fire_preview.png"
    params = dict(PARAMS)
    for arg in sys.argv[1:]:
        if "=" in arg:
            k, v = arg.split("=", 1)
            params[k] = float(v)
        else:
            out = arg
    tiles = []
    for _, extra in FRAMES:
        P = dict(params)
        P.update(extra)
        tiles.append(render(P))
    sheet = Image.new("RGB", (sum(t.width for t in tiles), tiles[0].height))
    x = 0
    for tile in tiles:
        sheet.paste(tile, (x, 0))
        x += tile.width
    sheet.save(out)
    print(f"wrote {out} (calm, mid, flare, reveal)")


if __name__ == "__main__":
    main()
