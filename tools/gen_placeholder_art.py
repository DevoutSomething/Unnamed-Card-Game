"""Generate placeholder art PNGs for the card pipeline (stdlib only, no PIL).

Outputs (all consumed by Cards > Pipeline > Import All in Unity):
  Assets/GameData/art/cards/{cardId}__base.png   stick-figure-in-a-field placeholder, one per card JSON
  Assets/GameData/art/borders/{borderId}.png     colored frame with a transparent center, one per borders.json entry
  Assets/Resources/UI/packs, UI/fx               pack art and effect sprites
  Assets/Resources/UI/heroes/{heroId}__{skinId}.png   a bust per hero ("base") and per skin in heroes.json

Swap any of these by dropping a real PNG over the generated file and re-running
Import All.

Guys get the stick figure; spells get a glowing orb on a violet sky. Only
missing files are written — plus a spell still showing the guys' untouched
stick figure (or vice versa) is swapped to the right placeholder. Real card art
(e.g. Giant Ape) is NEVER overwritten, even with --force: only images this
script recognises as its own placeholders are ever replaced. --force
regenerates those placeholders (and the UI art) anyway.

Hero portraits and the spare Knight art are only ever written when missing, not
even --force redoes them. To get a fresh one, delete the file first.

Usage:  py tools/gen_placeholder_art.py [--force]
"""
import functools
import hashlib
import json
import sys
import math
import struct
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CARDS_DIR = ROOT / "Assets" / "GameData" / "cards"
ART_DIR = ROOT / "Assets" / "GameData" / "art" / "cards"
BORDER_DIR = ROOT / "Assets" / "GameData" / "art" / "borders"
BORDERS_JSON = ROOT / "Assets" / "GameData" / "borders.json"
HEROES_JSON = ROOT / "Assets" / "GameData" / "heroes.json"
SKINS_JSON = ROOT / "Assets" / "GameData" / "skins.json"
PORTRAIT_DIR = ROOT / "Assets" / "Resources" / "UI" / "heroes"

# The frame says a card's RARITY. In step with CardPalette.cs, which colours the
# same rarities in the shop, on augments and in the dev panel.
BORDER_COLORS = {
    "common":    (140, 140, 140),
    "rare":      (64, 140, 230),
    "epic":      (153, 76, 217),
    "mythic":    (215, 45, 55),
    "legendary": (255, 199, 56),    # gold
}


# ---------------------------------------------------------------- PNG writing

def write_png(path: Path, width: int, height: int, pixels: bytearray) -> None:
    """pixels = RGBA bytes, row-major, top row first."""
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(encode_png(width, height, pixels))


def encode_png(width: int, height: int, pixels: bytearray) -> bytes:
    """Deterministic PNG bytes, so a file can be recognised as an untouched placeholder."""
    def chunk(tag: bytes, data: bytes) -> bytes:
        return (struct.pack(">I", len(data)) + tag + data
                + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF))

    raw = bytearray()
    stride = width * 4
    for y in range(height):
        raw.append(0)  # filter type: None
        raw.extend(pixels[y * stride:(y + 1) * stride])

    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(bytes(raw), 9))
            + chunk(b"IEND", b""))


class Canvas:
    def __init__(self, width: int, height: int, fill=(0, 0, 0, 0)):
        self.w, self.h = width, height
        self.px = bytearray(width * height * 4)
        r, g, b, a = fill
        for i in range(0, len(self.px), 4):
            self.px[i:i + 4] = bytes((r, g, b, a))

    def set(self, x: int, y: int, color) -> None:
        if 0 <= x < self.w and 0 <= y < self.h:
            i = (y * self.w + x) * 4
            r, g, b = color[:3]
            a = color[3] if len(color) > 3 else 255
            self.px[i:i + 4] = bytes((r, g, b, a))

    def rect(self, x0: int, y0: int, x1: int, y1: int, color) -> None:
        for y in range(max(0, y0), min(self.h, y1)):
            for x in range(max(0, x0), min(self.w, x1)):
                self.set(x, y, color)

    def disc(self, cx: float, cy: float, radius: float, color) -> None:
        r2 = radius * radius
        for y in range(int(cy - radius) - 1, int(cy + radius) + 2):
            for x in range(int(cx - radius) - 1, int(cx + radius) + 2):
                if (x - cx) ** 2 + (y - cy) ** 2 <= r2:
                    self.set(x, y, color)

    def line(self, x0: float, y0: float, x1: float, y1: float, thickness: float, color) -> None:
        steps = int(max(abs(x1 - x0), abs(y1 - y0))) + 1
        for i in range(steps + 1):
            t = i / steps
            self.disc(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, thickness / 2, color)

    def circle_outline(self, cx: float, cy: float, radius: float, thickness: float, color) -> None:
        for deg in range(0, 3600):
            ang = math.radians(deg / 10)
            self.disc(cx + radius * math.cos(ang), cy + radius * math.sin(ang), thickness / 2, color)


# ---------------------------------------------------------------- artwork

def stick_figure_art() -> Canvas:
    """The placeholder: stick figure standing in a field."""
    c = Canvas(512, 512, fill=(148, 205, 235, 255))          # sky
    c.rect(0, 400, 512, 512, (96, 176, 88))                  # grass
    ink = (20, 20, 20)
    c.circle_outline(256, 150, 44, 9, ink)                   # head
    c.line(256, 194, 256, 330, 9, ink)                       # body
    c.line(256, 235, 188, 292, 9, ink)                       # arms
    c.line(256, 235, 324, 292, 9, ink)
    c.line(256, 330, 198, 436, 9, ink)                       # legs
    c.line(256, 330, 314, 436, 9, ink)
    return c


def spell_art() -> Canvas:
    """The spell placeholder: a glowing orb with sparkles on a violet night sky —
    nothing like the guys' stick figure, so a spell is obvious at a glance."""
    c = Canvas(512, 512)
    for y in range(512):                                     # violet gradient, darker at the top
        t = y / 511
        row = (int(40 + 50 * t), int(18 + 22 * t), int(70 + 60 * t), 255)
        c.rect(0, y, 512, y + 1, row)
    cx, cy = 256, 256
    for r in range(150, 0, -2):                              # soft glow fading into the orb
        t = r / 150
        c.disc(cx, cy, r, (int(255 - 90 * t), int(225 - 150 * t), int(255 - 40 * t), 255))
    c.circle_outline(cx, cy, 170, 5, (230, 200, 255))        # magic ring
    for sx, sy, s in [(96, 110, 14), (420, 140, 11), (110, 400, 10), (400, 410, 15), (256, 60, 9), (60, 260, 8)]:
        c.line(sx - s, sy, sx + s, sy, 4, (255, 245, 200))   # four-point sparkles
        c.line(sx, sy - s, sx, sy + s, 4, (255, 245, 200))
    return c


def alternate_guy_art() -> Canvas:
    """The spare art that lets equipping be tried out: the same stick figure,
    armed, at dusk. Unmistakably not the normal placeholder."""
    c = Canvas(512, 512)
    for y in range(400):                                     # sunset, orange at the horizon
        t = y / 399
        c.rect(0, y, 512, y + 1, (int(62 + 185 * t), int(38 + 104 * t), int(98 - 12 * t)))
    c.disc(384, 330, 58, (255, 214, 120))                    # low sun
    c.rect(0, 400, 512, 512, (58, 48, 78))                   # ground in shadow
    ink, steel, gold = (18, 14, 28), (206, 212, 226), (255, 205, 84)
    c.line(256, 194, 256, 330, 9, ink)                       # body
    c.line(256, 235, 176, 286, 9, ink)                       # arms
    c.line(256, 235, 334, 270, 9, ink)
    c.line(256, 330, 198, 436, 9, ink)                       # legs
    c.line(256, 330, 314, 436, 9, ink)
    c.disc(256, 150, 48, steel)                              # helmet
    c.rect(222, 142, 290, 156, ink)                          # visor
    c.rect(252, 156, 260, 186, ink)
    fill_polygon(c, [(250, 104), (262, 104), (296, 60), (236, 74)], (214, 58, 62))   # plume
    fill_polygon(c, [(118, 232), (210, 232), (210, 300), (164, 356), (118, 300)], gold)   # shield
    fill_polygon(c, [(128, 242), (200, 242), (200, 296), (164, 340), (128, 296)], (52, 84, 160))
    c.line(334, 270, 398, 134, 11, steel)                    # sword
    c.line(322, 246, 362, 264, 9, gold)
    return c


PACK_DIR = ROOT / "Assets" / "Resources" / "UI" / "packs"

# pack id -> (body top color, body bottom color, emblem color, sparkles?)
PACK_THEMES = {
    "free": ((60, 200, 140), (18, 105, 75), (255, 255, 255), False),
    "cheap": ((205, 140, 90), (100, 58, 30), (255, 235, 205), False),       # bronze
    "rare": ((72, 150, 240), (16, 52, 122), (255, 205, 60), True),
    "all_rare": ((70, 145, 245), (16, 45, 120), (255, 255, 255), False),    # the Rare blue
    "spell": ((235, 85, 175), (95, 15, 75), (255, 230, 250), True),         # magenta
    "tribal": ((165, 195, 60), (65, 88, 18), (255, 245, 185), False),       # moss
    "big": ((225, 70, 55), (95, 18, 15), (255, 220, 185), False),           # red
    "legendary": ((250, 190, 60), (70, 40, 8), (255, 250, 225), True),
    "test": ((120, 128, 140), (45, 50, 60), (80, 230, 255), False),
}


def point_in_polygon(x: float, y: float, pts) -> bool:
    inside = False
    j = len(pts) - 1
    for i in range(len(pts)):
        xi, yi = pts[i]
        xj, yj = pts[j]
        if (yi > y) != (yj > y) and x < (xj - xi) * (y - yi) / (yj - yi) + xi:
            inside = not inside
        j = i
    return inside


def fill_polygon(c: Canvas, pts, color) -> None:
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    for y in range(int(min(ys)), int(max(ys)) + 1):
        for x in range(int(min(xs)), int(max(xs)) + 1):
            if point_in_polygon(x + 0.5, y + 0.5, pts):
                c.set(x, y, color)


def star_points(cx, cy, outer, inner, n=5):
    pts = []
    for k in range(n * 2):
        r = outer if k % 2 == 0 else inner
        ang = -math.pi / 2 + k * math.pi / n
        pts.append((cx + r * math.cos(ang), cy + r * math.sin(ang)))
    return pts


def pack_art(top, bottom, emblem, sparkles) -> Canvas:
    """A foil booster pack: crimped top/bottom seals, gradient body, a diagonal
    shine, a big star emblem, and a dark band for the name Unity writes on it."""
    w, h = 300, 440
    c = Canvas(w, h, fill=(0, 0, 0, 0))
    x0, x1, y0, y1 = 22, w - 22, 44, h - 44
    for y in range(y0, y1):                                  # body gradient
        t = (y - y0) / (y1 - y0)
        col = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        c.rect(x0, y, x1, y + 1, col)
    metal = tuple(min(255, int(v * 0.6 + 110)) for v in top) + (255,)
    ridge = tuple(max(0, v - 35) for v in metal[:3]) + (255,)
    # Top seal: solid strip y 22..44, teeth pointing up to y 14, ridges across it.
    c.rect(x0 - 4, 22, x1 + 4, y0, metal)
    for tx in range(x0 - 4, x1 + 4, 16):
        fill_polygon(c, [(tx, 22), (tx + 8, 14), (tx + 16, 22)], metal)
    for ry in range(26, y0 - 2, 6):
        c.rect(x0, ry, x1, ry + 2, ridge)
    # Bottom seal: mirror image.
    c.rect(x0 - 4, y1, x1 + 4, h - 22, metal)
    for tx in range(x0 - 4, x1 + 4, 16):
        fill_polygon(c, [(tx, h - 22), (tx + 8, h - 14), (tx + 16, h - 22)], metal)
    for ry in range(y1 + 4, h - 24, 6):
        c.rect(x0, ry, x1, ry + 2, ridge)
    for y in range(y0, y1):                                  # diagonal shine
        for x in range(x0, x1):
            d = (x - x0) + (y - y0) * 0.55 - 120
            if 0 <= d < 34:
                i = (y * w + x) * 4
                for ch in range(3):
                    c.px[i + ch] = min(255, c.px[i + ch] + 55)
    c.rect(x0, y1 - 96, x1, y1 - 30, (12, 12, 20, 210))     # name band
    fill_polygon(c, star_points(w / 2, 170, 78, 33), tuple(max(0, v - 70) for v in emblem))   # emblem shadow
    fill_polygon(c, star_points(w / 2, 164, 74, 31), emblem)
    if sparkles:
        for sx, sy, s in [(70, 90, 12), (232, 104, 10), (64, 246, 9), (238, 236, 13)]:
            c.line(sx - s, sy, sx + s, sy, 4, (255, 240, 170))
            c.line(sx, sy - s, sx, sy + s, 4, (255, 240, 170))
    return c


# Only the placeholder portraits use these; the game doesn't colour-code classes.
CLASS_COLORS = {
    "Tank":     (70, 112, 168),
    "Bruiser":  (196, 92, 48),
    "Assassin": (112, 66, 158),
    "Mage":     (38, 150, 178),
    "Healer":   (74, 158, 96),
}

# (hero id, skin id) -> the two background colours, for a skin whose look isn't
# simply its hero's classes. A skin not listed gets its classes' colours, darker.
SKIN_COLORS = {
    ("berserker", "ember"): ((255, 142, 38), (92, 14, 18)),
}

PORTRAIT_SIZE = 384


def hero_portrait(hero: dict, skin_id: str) -> Canvas:
    """A hero's stand-in portrait: a dark bust on its two class colours, wearing
    something only that hero wears, so they can be told apart by shape alone. A
    hero this doesn't know yet gets the bare bust."""
    size, zoom = PORTRAIT_SIZE, 2                            # drawn double size, then shrunk: smooth edges
    c = Canvas(size * zoom, size * zoom)

    def poly(pts, color):
        fill_polygon(c, [(x * zoom, y * zoom) for x, y in pts], color)

    def disc(x, y, r, color):
        c.disc(x * zoom, y * zoom, r * zoom, color)

    def line(x0, y0, x1, y1, thick, color):
        c.line(x0 * zoom, y0 * zoom, x1 * zoom, y1 * zoom, thick * zoom, color)

    hero_id, is_skin = hero["heroId"], skin_id != "base"
    classes = [CLASS_COLORS[a] for a in hero.get("archetypes", []) if a in CLASS_COLORS] or [(110, 116, 130)]
    first, second = SKIN_COLORS.get((hero_id, skin_id)) or (classes[0], classes[-1])
    if is_skin and (hero_id, skin_id) not in SKIN_COLORS:
        first, second = (tuple(v // 2 for v in col) for col in (first, second))

    side = size * zoom
    for y in range(side):                                    # first colour top left, second bottom right
        for x in range(side):
            t = min(1.0, max(0.0, ((x + y) / (2 * side) - 0.5) * 1.8 + 0.5))
            light = 1.12 - 0.5 * math.hypot(x / side - 0.5, y / side - 0.42)
            i = (y * side + x) * 4
            c.px[i:i + 4] = bytes([*(min(255, int((a + (b - a) * t) * light)) for a, b in zip(first, second)), 255])

    if is_skin:                                              # drifting sparks behind the bust
        for x, y, r in [(48, 300, 7), (74, 196, 5), (40, 110, 4), (112, 66, 5), (330, 250, 7),
                        (346, 150, 5), (300, 74, 4), (356, 330, 6), (92, 262, 4), (318, 196, 3)]:
            disc(x, y, r + 3, second)
            disc(x, y, r, (255, 214, 110))

    ink = (24, 26, 38)
    trim = (255, 186, 74) if is_skin else (238, 232, 214)
    # Worn behind the head.
    if hero_id == "berserker":                               # long horns
        for s in (-1, 1):
            poly([(192 + s * 40, 128), (192 + s * 96, 112), (192 + s * 122, 48),
                  (192 + s * 134, 124), (192 + s * 104, 160), (192 + s * 46, 164)], trim)
    elif hero_id == "oceanlord":                             # trident over the shoulder
        line(312, 384, 312, 86, 9, trim)
        line(276, 112, 348, 112, 9, trim)
        for x in (276, 312, 348):
            line(x, 112, x, 66, 9, trim)
            poly([(x - 12, 72), (x + 12, 72), (x, 44)], trim)

    shoulders = [(192 + 146 * math.cos(math.radians(a)), 384 - 122 * math.sin(math.radians(a)))
                 for a in range(0, 181, 5)]
    poly(shoulders, ink)
    poly([(164, 200), (220, 200), (228, 290), (156, 290)], ink)
    disc(192, 168, 62, ink)

    if hero_id == "thief":                                   # pointed hood and a mask
        poly([(192, 60), (258, 128), (276, 216), (244, 290), (140, 290), (108, 216), (126, 128)], ink)
        poly([(192, 104), (232, 146), (238, 200), (192, 238), (146, 200), (152, 146)], (62, 56, 84))
        poly([(150, 192), (234, 192), (226, 214), (192, 240), (158, 214)], trim)
    elif hero_id == "oceanlord":                             # finned crest and a scaled collar
        poly([(136, 142), (150, 92), (170, 112), (192, 66), (214, 112), (234, 92), (248, 142)], ink)
        line(138, 138, 246, 138, 7, trim)
        for x in range(112, 281, 28):
            disc(x, 318 - (1 - ((x - 192) / 100) ** 2) * 14, 11, trim)
    elif hero_id == "headmaster":                            # square cap, tassel and glasses
        poly([(140, 112), (244, 112), (250, 148), (134, 148)], ink)
        poly([(192, 62), (296, 100), (192, 138), (88, 100)], ink)
        line(192, 100, 278, 106, 4, trim)
        line(278, 106, 278, 158, 4, trim)
        disc(278, 164, 9, trim)
    elif hero_id == "king":                                  # crown and a fur collar
        poly([(126, 136), (116, 58), (156, 96), (192, 44), (228, 96), (268, 58), (258, 136)], (255, 205, 84))
        for x, y in ((116, 58), (192, 44), (268, 58)):
            disc(x, y, 9, (255, 205, 84))
        disc(192, 112, 10, (196, 48, 58))
        for x in range(92, 293, 25):
            disc(x, 322 - (1 - ((x - 192) / 112) ** 2) * 24, 17, trim)
    elif hero_id == "bloodmage":                             # high collar and a drop of blood
        poly([(192, 300), (84, 196), (104, 330), (192, 384)], ink)
        poly([(192, 300), (300, 196), (280, 330), (192, 384)], ink)
        line(84, 196, 186, 296, 5, (214, 44, 58))
        line(300, 196, 198, 296, 5, (214, 44, 58))
        disc(192, 338, 19, (214, 44, 58))
        poly([(175, 330), (209, 330), (192, 292)], (214, 44, 58))
        poly([(134, 158), (142, 104), (192, 84), (242, 104), (250, 158), (192, 124)], (120, 24, 40))
    elif hero_id == "berserker":                             # iron cap, war paint and a beard
        poly([(130, 150), (136, 112), (164, 88), (192, 80), (220, 88), (248, 112), (254, 150)], (96, 100, 116))
        line(130, 150, 254, 150, 8, trim)
        poly([(140, 196), (244, 196), (230, 252), (192, 296), (154, 252)], (128, 52, 30))
        disc(192, 214, 14, ink)

    eyes = (255, 236, 150) if is_skin else (246, 248, 255)
    for x in (168, 216):
        disc(x, 174, 7, eyes)
        if hero_id == "headmaster":
            for a in range(0, 360, 4):
                disc(x + 17 * math.cos(math.radians(a)), 174 + 17 * math.sin(math.radians(a)), 2, trim)
    if hero_id == "headmaster":
        line(185, 174, 199, 174, 4, trim)
    if hero_id == "berserker":
        for x in (156, 168):
            line(x, 184, x - 6, 200, 4, (214, 44, 58))

    small = Canvas(size, size)
    row = side * 4
    for y in range(size):
        for x in range(size):
            i = y * zoom * row + x * zoom * 4
            small.set(x, y, [(c.px[i + k] + c.px[i + 4 + k] + c.px[i + row + k] + c.px[i + row + 4 + k]) // 4
                             for k in range(3)])
    return small


FX_DIR = ROOT / "Assets" / "Resources" / "UI" / "fx"

# Where the rip tears the pack (px from the top of the 440px-tall pack art):
# just under the top crimp. Keep in step with PackRipFx.TearFromTop.
PACK_TEAR_Y = 60


def tear_line(x: int) -> float:
    """The jagged tear: a couple of waves plus per-pixel jitter, deterministic."""
    jitter = (((x // 3) * 7919) % 13) / 13.0 - 0.5     # small steps every 3px, not per-pixel fuzz
    return PACK_TEAR_Y + 3.2 * math.sin(x * 0.21) + 2.0 * math.sin(x * 0.67 + 1.3) + 1.2 * jitter


def split_pack(art: Canvas):
    """Splits a pack along the jagged tear line into (top, body) — two full-size
    canvases that line up exactly when overlaid — with a bright torn-foil edge
    on both sides of the tear."""
    top = Canvas(art.w, art.h, fill=(0, 0, 0, 0))
    body = Canvas(art.w, art.h, fill=(0, 0, 0, 0))
    for x in range(art.w):
        ty = tear_line(x)
        for y in range(art.h):
            i = (y * art.w + x) * 4
            r, g, b, a = art.px[i:i + 4]
            if a == 0:
                continue
            dist = abs(y + 0.5 - ty)
            if dist < 2.5:   # torn foil catches the light: lighten towards white
                k = 0.75 * (1 - dist / 2.5)
                r, g, b = (int(v + (255 - v) * k) for v in (r, g, b))
            (top if y + 0.5 < ty else body).set(x, y, (r, g, b, a))
    return top, body


def card_back() -> Canvas:
    """Face-down pack card: deep navy, gold frame, diamond lattice, star seal."""
    w, h = 240, 336
    c = Canvas(w, h, fill=(24, 28, 52, 255))
    gold = (214, 172, 72, 255)
    for y in range(h):                                       # diamond lattice
        for x in range(w):
            if (x + y) % 28 < 2 or (x - y) % 28 < 2:
                c.set(x, y, (36, 42, 76, 255))
    for d in range(7):                                       # double gold frame
        if d < 3 or 5 <= d < 7:
            c.rect(d + 6, d + 6, w - d - 6, d + 7, gold)
            c.rect(d + 6, h - d - 7, w - d - 6, h - d - 6, gold)
            c.rect(d + 6, d + 6, d + 7, h - d - 6, gold)
            c.rect(w - d - 7, d + 6, w - d - 6, h - d - 6, gold)
    c.disc(w / 2, h / 2, 62, gold)                           # seal
    c.disc(w / 2, h / 2, 54, (24, 28, 52, 255))
    fill_polygon(c, star_points(w / 2, h / 2 + 3, 44, 19), gold)
    return c


def glow() -> Canvas:
    """Soft white radial glow; tinted per rarity in-game."""
    n = 256
    c = Canvas(n, n, fill=(255, 255, 255, 0))
    for y in range(n):
        for x in range(n):
            r = math.hypot(x - n / 2 + 0.5, y - n / 2 + 0.5) / (n / 2)
            a = max(0.0, 1.0 - r) ** 2
            c.set(x, y, (255, 255, 255, int(255 * a)))
    return c


def rays() -> Canvas:
    """A white sunburst of 16 soft light rays; spun and tinted in-game."""
    n = 512
    c = Canvas(n, n, fill=(255, 255, 255, 0))
    for y in range(n):
        for x in range(n):
            dx, dy = x - n / 2 + 0.5, y - n / 2 + 0.5
            r = math.hypot(dx, dy) / (n / 2)
            if r >= 1.0:
                continue
            beam = max(0.0, math.cos(math.atan2(dy, dx) * 8)) ** 6
            a = beam * (1.0 - r) * min(1.0, r * 4)          # fade out at the rim, open hole in the middle
            c.set(x, y, (255, 255, 255, int(255 * a)))
    return c


def ring() -> Canvas:
    """A soft white ring: the shockwave that bursts out of a Legendary reveal."""
    n = 256
    c = Canvas(n, n, fill=(255, 255, 255, 0))
    for y in range(n):
        for x in range(n):
            r = math.hypot(x - n / 2 + 0.5, y - n / 2 + 0.5) / (n / 2)
            a = math.exp(-((r - 0.82) / 0.07) ** 2) + 0.35 * math.exp(-((r - 0.82) / 0.2) ** 2)
            c.set(x, y, (255, 255, 255, int(255 * min(1.0, a))))
    return c


def flame() -> Canvas:
    """One tongue of fire, pointing up, white-hot at the base and fading to a
    soft tip; tinted gold/orange in-game. Base at the bottom edge so it can
    grow outward from a card's rim."""
    w, h = 64, 128
    c = Canvas(w, h, fill=(255, 255, 255, 0))
    for y in range(h):
        t = 1.0 - y / (h - 1)                  # 0 at the bottom (base) .. 1 at the top (tip)
        # Teardrop half-width: swells just above the base, tapers to a point.
        half = (w / 2 - 2) * (math.sin(math.pi * min(1.0, (t + 0.08) ** 0.75)) ** 1.2)
        for x in range(w):
            d = abs(x + 0.5 - w / 2)
            if d >= half:
                continue
            edge = 1.0 - d / max(half, 0.001)  # 1 at the centre line, 0 at the edge
            a = (edge ** 0.8) * (1.0 - t ** 1.6)
            core = int(255 * min(1.0, 0.75 + 0.25 * edge))
            c.set(x, y, (255, core, core, int(255 * max(0.0, min(1.0, a)))))
    return c


def board_bg() -> Canvas:
    """The table: a deep teal-slate felt lit from the middle, with a vignette.
    Small on purpose — it's a soft gradient, so Unity stretching it is fine."""
    w, h = 480, 270
    c = Canvas(w, h)
    for y in range(h):
        for x in range(w):
            nx, ny = (x - w / 2) / (w / 2), (y - h / 2) / (h / 2)
            light = max(0.0, 1.0 - math.hypot(nx * 0.85, ny * 1.1))       # pool of light mid-table
            vignette = min(1.0, (nx * nx + ny * ny) ** 1.4 * 0.55)
            grain = ((x * 7 + y * 13) % 5) * 0.6                             # faint felt texture
            r = 14 + 26 * light - 12 * vignette + grain
            g = 20 + 36 * light - 14 * vignette + grain
            b = 28 + 40 * light - 16 * vignette + grain
            c.set(x, y, (max(0, int(r)), max(0, int(g)), max(0, int(b)), 255))
    return c


def rounded() -> Canvas:
    """A white anti-aliased rounded square, 9-sliced in-game (16px corners)
    for every panel, slot, plate and button."""
    n, rad = 64, 16
    c = Canvas(n, n, fill=(255, 255, 255, 0))
    for y in range(n):
        for x in range(n):
            cx = min(max(x + 0.5, rad), n - rad)
            cy = min(max(y + 0.5, rad), n - rad)
            d = math.hypot(x + 0.5 - cx, y + 0.5 - cy)
            a = max(0.0, min(1.0, rad - d + 0.5))
            c.set(x, y, (255, 255, 255, int(255 * a)))
    return c


def border_frame(color, width=480, height=672, edge=26) -> Canvas:
    """Colored frame with a transparent center and a thin inner accent line."""
    c = Canvas(width, height, fill=(0, 0, 0, 0))
    r, g, b = color
    dark = (max(0, r - 60), max(0, g - 60), max(0, b - 60))
    light = (min(255, r + 55), min(255, g + 55), min(255, b + 55))
    for y in range(height):
        for x in range(width):
            d = min(x, y, width - 1 - x, height - 1 - y)     # distance to nearest edge
            if d < 3:
                c.set(x, y, dark)
            elif d < edge - 4:
                c.set(x, y, color)
            elif d < edge:
                c.set(x, y, light)
    return c


# ------------------------------------------------------- telling art from filler

def decode_png(data: bytes):
    """(width, height, RGBA bytes), or None if it can't be read here.

    Files this script wrote (8-bit RGBA, no row filters) are read with the
    standard library. Anything else goes through Pillow; without Pillow the
    answer is None, which every caller treats as "might be real art".
    """
    try:
        width, height, depth, colour, _, _, interlace = struct.unpack(">IIBBBBB", data[16:29])
        if data[:8] == b"\x89PNG\r\n\x1a\n" and (depth, colour, interlace) == (8, 6, 0):
            idat, at = b"", 8
            while at < len(data):
                size = struct.unpack(">I", data[at:at + 4])[0]
                if data[at + 4:at + 8] == b"IDAT":
                    idat += data[at + 8:at + 8 + size]
                at += size + 12
            raw, row = zlib.decompress(idat), width * 4 + 1
            if len(raw) == row * height and not any(raw[::row]):
                return width, height, b"".join(raw[y * row + 1:(y + 1) * row] for y in range(height))
    except (struct.error, zlib.error):
        pass
    try:
        import io
        from PIL import Image
        with Image.open(io.BytesIO(data)) as img:
            img = img.convert("RGBA")
            return img.width, img.height, img.tobytes()
    except Exception:
        return None


# Fingerprints of every filler picture this script has ever drawn. Looking one up
# is instant; drawing both pictures again to compare takes three seconds. ADD to
# this when the drawings change (write_placeholder tells you to), so cards still
# carrying the old filler aren't mistaken for finished ones.
PLACEHOLDER_PRINTS = {
    "c8fa9e45c417c55e39ebb644ff1e3578": "guy",
    "9214f42413493c4acedd447ed0ca4d76": "spell",
    "cb2c5c8dc6b8f83d7f1873d38cdcd863": "alternate",
}


@functools.lru_cache(maxsize=None)
def _placeholder_pixels(kind: str) -> bytes:
    draw = {"guy": stick_figure_art, "spell": spell_art, "alternate": alternate_guy_art}[kind]
    return bytes(draw().px)


def write_placeholder(path: Path, kind: str) -> None:
    """The filler picture for a "guy" or a "spell", or the spare "alternate" one."""
    pixels = _placeholder_pixels(kind)
    print_ = hashlib.md5(pixels).hexdigest()
    if PLACEHOLDER_PRINTS.get(print_) != kind:
        raise RuntimeError(f'the {kind} placeholder has been redrawn: add "{print_}": "{kind}" to '
                           f"PLACEHOLDER_PRINTS, or it will be mistaken for real art")
    write_png(path, 512, 512, pixels)


def placeholder_kind(data: bytes) -> str | None:
    """"guy", "spell", "alternate" or "flat" for filler, None for real art.

    Compares the PICTURE, not the file: another zlib build, or re-saving the
    same image, gives different bytes for identical pixels. "flat" is a single
    solid colour, which is what Unity's old placeholder menu used to write.
    """
    decoded = decode_png(data)
    if decoded is None:
        return None
    width, height, pixels = decoded
    if pixels == pixels[:4] * (width * height):
        return "flat"
    return PLACEHOLDER_PRINTS.get(hashlib.md5(pixels).hexdigest())


def is_placeholder(data: bytes) -> bool:
    """True only for filler; anything this can't recognise counts as real art."""
    return placeholder_kind(data) is not None


def art_status(path: Path) -> str:
    """"missing", "placeholder" or "real": the one answer every tool shares."""
    if not path.exists():
        return "missing"
    return "placeholder" if is_placeholder(path.read_bytes()) else "real"


def main() -> None:
    force = "--force" in sys.argv[1:]
    made = 0
    for card_json in sorted(CARDS_DIR.glob("*.json")):
        card = json.loads(card_json.read_text(encoding="utf-8"))
        want = "spell" if card.get("type") == "spell" else "guy"
        out = ART_DIR / f"{card['cardId']}__base.png"
        if out.exists():
            have = placeholder_kind(out.read_bytes())
            # Real art is NEVER touched, not even with --force. Only a picture
            # this script recognises as filler can be replaced.
            if have is None:
                continue
            # Without --force, only fix filler that's wrong for the card's type.
            if have == want and not force:
                continue
        write_placeholder(out, want)
        print(f"  {out.name}")
        made += 1
    # The spare Knight art, for as long as skins.json lists it: delete the picture
    # and that entry together and it stays gone.
    spare = ART_DIR / "knight_01__alt.png"
    skins = json.loads(SKINS_JSON.read_text(encoding="utf-8"))["skins"]
    if not spare.exists() and any(s.get("cardId") == "knight_01" and s.get("artId") == "alt" for s in skins):
        write_placeholder(spare, "alternate")
        print(f"  {spare.name}")
        made += 1
    print(f"wrote {made} card art PNG(s) to {ART_DIR}")

    made = 0
    for hero in json.loads(HEROES_JSON.read_text(encoding="utf-8"))["heroes"]:
        listed = [(s.get("skinId") or "").strip() for s in hero.get("skins") or []]
        for skin_id in dict.fromkeys(["base", *filter(None, listed)]):
            out = PORTRAIT_DIR / f"{hero['heroId']}__{skin_id}.png"
            if out.exists():                                 # may be painted by hand: never replaced
                continue
            art = hero_portrait(hero, skin_id)
            write_png(out, art.w, art.h, art.px)
            print(f"  {out.name}")
            made += 1
    print(f"wrote {made} hero portrait(s) to {PORTRAIT_DIR}")

    borders = json.loads(BORDERS_JSON.read_text(encoding="utf-8"))["borders"]
    made = 0
    for entry in borders:
        border_id = entry["borderId"]
        out = BORDER_DIR / f"{border_id}.png"
        if out.exists() and not force:
            continue
        frame = border_frame(BORDER_COLORS.get(border_id, (128, 128, 128)))
        write_png(out, frame.w, frame.h, frame.px)
        made += 1
    print(f"wrote {made} border PNG(s) to {BORDER_DIR}")

    made = 0
    for pack_id, theme in PACK_THEMES.items():
        out = PACK_DIR / f"pack_{pack_id}.png"
        top_out = PACK_DIR / f"pack_{pack_id}_top.png"
        body_out = PACK_DIR / f"pack_{pack_id}_body.png"
        if out.exists() and top_out.exists() and body_out.exists() and not force:
            continue
        art = pack_art(*theme)
        write_png(out, art.w, art.h, art.px)
        top, body = split_pack(art)   # the two halves the rip animation tears apart
        write_png(top_out, top.w, top.h, top.px)
        write_png(body_out, body.w, body.h, body.px)
        made += 1
    print(f"wrote {made} pack(s) (+ torn halves) to {PACK_DIR}")

    made = 0
    for name, make in (("card_back", card_back), ("glow", glow), ("rays", rays),
                       ("board_bg", board_bg), ("rounded", rounded), ("flame", flame), ("ring", ring)):
        out = FX_DIR / f"{name}.png"
        if out.exists() and not force:
            continue
        art = make()
        write_png(out, art.w, art.h, art.px)
        made += 1
    print(f"wrote {made} fx PNG(s) to {FX_DIR}")


if __name__ == "__main__":
    main()
