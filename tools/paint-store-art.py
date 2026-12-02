# MS Paint style art: aliased wobbly brush strokes, Comic Sans with no anti-aliasing, flat bucket fills.
import math
import random
import sys
from PIL import Image, ImageDraw, ImageFont

scratch, out, photo = sys.argv[1], sys.argv[2], sys.argv[3]
random.seed(1337)
F = "C:/Windows/Fonts/"

RED, YEL, GRN, BLU, BLK, WHT = (237, 28, 36), (255, 242, 0), (34, 177, 76), (63, 72, 204), (0, 0, 0), (255, 255, 255)
PINK, ORG, PURP, GRAY = (255, 174, 201), (255, 127, 39), (163, 73, 164), (195, 195, 195)


def font(name, size):
    return ImageFont.truetype(F + name, size)


def canvas(img):
    d = ImageDraw.Draw(img)
    d.fontmode = "1"  # Paint text has no anti-aliasing
    return d


def wobble(points, jitter=2.0, steps=6):
    out = []
    for (x0, y0), (x1, y1) in zip(points, points[1:]):
        for i in range(steps):
            t = i / steps
            out.append((x0 + (x1 - x0) * t + random.uniform(-jitter, jitter),
                        y0 + (y1 - y0) * t + random.uniform(-jitter, jitter)))
    out.append(points[-1])
    return out


def stroke(d, points, color, width, jitter=2.0):
    pts = wobble(points, jitter)
    for a, b in zip(pts, pts[1:]):
        d.line([a, b], fill=color, width=width)
        r = width // 2
        d.ellipse([b[0] - r, b[1] - r, b[0] + r, b[1] + r], fill=color)


def circle(d, cx, cy, rx, ry, color, width, turns=1.15):
    n = 40
    pts = [(cx + rx * math.cos(2 * math.pi * turns * i / n) * random.uniform(0.95, 1.05),
            cy + ry * math.sin(2 * math.pi * turns * i / n) * random.uniform(0.95, 1.05)) for i in range(n + 1)]
    stroke(d, pts, color, width, 1)


def arrow(d, x0, y0, x1, y1, color, width):
    stroke(d, [(x0, y0), ((x0 + x1) / 2 + 8, (y0 + y1) / 2 - 8), (x1, y1)], color, width)
    a = math.atan2(y1 - y0, x1 - x0)
    for s in (2.5, -2.5):
        stroke(d, [(x1, y1), (x1 - 22 * math.cos(a + s), y1 - 22 * math.sin(a + s))], color, width, 0.5)


def text(d, xy, s, f, color, outline=None, angle=0, img=None):
    if angle and img is not None:
        w, h = d.textbbox((0, 0), s, font=f)[2:]
        layer = Image.new("RGBA", (w + 12, h + 12), (0, 0, 0, 0))
        ld = canvas(layer)
        if outline:
            for ox in (-2, 0, 2):
                for oy in (-2, 0, 2):
                    ld.text((6 + ox, 6 + oy), s, font=f, fill=outline)
        ld.text((6, 6), s, font=f, fill=color)
        layer = layer.rotate(angle, expand=True, resample=Image.NEAREST)
        img.paste(layer, xy, layer)
        return
    if outline:
        for ox in (-2, 0, 2):
            for oy in (-2, 0, 2):
                d.text((xy[0] + ox, xy[1] + oy), s, font=f, fill=outline)
    d.text(xy, s, font=f, fill=color)


def star(d, cx, cy, r, color):
    pts = []
    for i in range(11):
        rr = r if i % 2 == 0 else r * 0.45
        a = -math.pi / 2 + i * math.pi / 5
        pts.append((cx + rr * math.cos(a), cy + rr * math.sin(a)))
    d.polygon(pts, fill=color, outline=BLK)


# ------------------------------------------------------------------------- icon: the original, "updated"
icon = Image.open(scratch + "/orig_icon.png").convert("RGB").resize((256, 256), Image.NEAREST)
d = canvas(icon)
text(d, (6, 2), "FIXED", font("impact.ttf", 46), RED, BLK, angle=-12, img=icon)
circle(d, 190, 200, 50, 34, RED, 5)
text(d, (150, 182), "0.5.4", font("comicbd.ttf", 26), YEL, BLK)
star(d, 222, 40, 30, YEL)
text(d, (204, 28), "NEW", font("comicbd.ttf", 13), RED)
stroke(d, [(30, 150), (60, 180), (110, 110)], GRN, 9)  # tick
text(d, (8, 212), "+terminal!!", font("comicbd.ttf", 22), WHT, BLK, angle=6, img=icon)
icon.save(out + "/icon.png")

# ------------------------------------------------------------------------- gallery 1: me when 90 fps
W, H = 800, 500
g = Image.new("RGB", (W, H), WHT)
d = canvas(g)
d.rectangle([0, 380, W, H], fill=GRN)  # grass, obviously
d.ellipse([620, 30, 740, 150], fill=YEL, outline=BLK)  # sun
for i in range(8):
    a = i * math.pi / 4
    stroke(d, [(680 + 70 * math.cos(a), 90 + 70 * math.sin(a)), (680 + 100 * math.cos(a), 90 + 100 * math.sin(a))], ORG, 5)
# semibot: round head, visor, peg arms
d.ellipse([300, 120, 440, 260], fill=GRAY, outline=BLK, width=4)
d.rounded_rectangle([290, 160, 450, 210], 14, fill=BLK)  # headset
d.rectangle([320, 172, 360, 198], fill=BLU)
d.rectangle([380, 172, 420, 198], fill=BLU)
stroke(d, [(370, 260), (370, 380)], BLK, 6)
stroke(d, [(370, 290), (250, 220)], BLK, 6)
stroke(d, [(370, 290), (500, 230)], BLK, 6)
stroke(d, [(370, 380), (320, 450)], BLK, 6)
stroke(d, [(370, 380), (420, 450)], BLK, 6)
d.rectangle([480, 205, 520, 235], fill=(222, 200, 150), outline=BLK, width=3)  # the terminal
text(d, (30, 20), "me when", font("comicbd.ttf", 48), BLK)
text(d, (30, 80), "90 FPS", font("impact.ttf", 72), RED, BLK)
text(d, (480, 300), "no reprojection", font("comici.ttf", 28), BLU)
text(d, (500, 340), "(real)", font("comic.ttf", 22), BLK)
g.save(out + "/1-me-when-90fps.png")

# ------------------------------------------------------------------------- gallery 2: stonks
g = Image.new("RGB", (W, H), WHT)
d = canvas(g)
text(d, (30, 15), "GPU TIME PER FRAME", font("comicbd.ttf", 40), BLK)
stroke(d, [(80, 430), (740, 430)], BLK, 5, 0.5)
stroke(d, [(80, 430), (80, 90)], BLK, 5, 0.5)
d.rectangle([150, 430 - 30 * 10.6, 300, 430], fill=RED, outline=BLK, width=3)
d.rectangle([450, 430 - 30 * 4.8, 600, 430], fill=GRN, outline=BLK, width=3)
text(d, (160, 440), "before", font("comic.ttf", 28), BLK)
text(d, (470, 440), "after", font("comic.ttf", 28), BLK)
text(d, (165, 95), "10.6ms", font("comicbd.ttf", 32), WHT, BLK)
text(d, (470, 240), "4.8ms", font("comicbd.ttf", 32), WHT, BLK)
arrow(d, 330, 130, 470, 270, BLU, 7)
text(d, (560, 110), "stonks", font("impact.ttf", 64), GRN, BLK, angle=8, img=g)
text(d, (600, 200), "(lower is\n good here)", font("comic.ttf", 20), GRAY)
g.save(out + "/2-stonks.png")

# ------------------------------------------------------------------------- gallery 3: its on ur arm
g = Image.new("RGB", (W, H), (153, 217, 234))
d = canvas(g)
d.polygon([(0, 330), (560, 170), (600, 290), (0, 470)], fill=PURP, outline=BLK)  # arm peg
d.ellipse([540, 150, 680, 310], fill=PURP, outline=BLK, width=3)  # hand ball
d.rectangle([240, 205, 400, 335], fill=(222, 200, 150), outline=BLK, width=4)  # terminal
d.rectangle([265, 225, 375, 300], fill=BLK)
d.rectangle([270, 230, 370, 250], fill=(20, 60, 20))
text(d, (274, 230), "100 40", font("comicbd.ttf", 16), GRN)
d.rectangle([300, 262, 330, 290], fill=BLU)
for x in (230, 400):
    d.rectangle([x - 6, 200, x + 6, 345], fill=(120, 70, 30), outline=BLK)  # straps
text(d, (30, 20), "its on ur arm", font("comicbd.ttf", 52), BLK)
arrow(d, 150, 110, 245, 210, RED, 7)
circle(d, 320, 270, 120, 95, RED, 6)
text(d, (450, 380), "look at it", font("comici.ttf", 34), RED)
text(d, (470, 425), "and it turns on", font("comici.ttf", 26), BLK)
g.save(out + "/3-its-on-ur-arm.png")

# ------------------------------------------------------------------------- gallery 4: real photo, defaced
g = Image.open(photo).convert("RGB").resize((W, int(W * 960 / 1280)), Image.NEAREST)
d = canvas(g)
circle(d, 470, 180, 120, 95, RED, 7)
arrow(d, 700, 470, 560, 260, RED, 8)
text(d, (560, 470), "MAP", font("impact.ttf", 60), YEL, BLK)
text(d, (20, 20), "actual footage", font("comicbd.ttf", 44), WHT, BLK)
text(d, (20, 520), "not photoshop (it was paint)", font("comic.ttf", 28), YEL, BLK)
star(d, 740, 60, 40, YEL)
text(d, (716, 46), "WOW", font("comicbd.ttf", 18), RED)
g.save(out + "/4-actual-footage.png")

# ------------------------------------------------------------------------- gallery 5: the patch notes
g = Image.new("RGB", (W, H), (255, 255, 200))
d = canvas(g)
text(d, (40, 20), "PATCH NOTES", font("impact.ttf", 70), BLU, BLK)
lines = ["- game works now", "- menus click", "- hands grab stuff", "- way less lag", "- arm computer", "- i fixed it"]
for i, s in enumerate(lines):
    text(d, (60, 120 + i * 58), s, font("comic.ttf", 36), BLK)
stroke(d, [(54, 434), (300, 430)], RED, 4)
text(d, (330, 412), "(DaXcess made the mod tho)", font("comicbd.ttf", 26), RED)
for x, y in ((640, 140), (700, 260), (610, 330)):
    star(d, x, y, 34, random.choice([YEL, PINK, ORG]))
g.save(out + "/5-patch-notes.png")
print("ok")
