"""SeewoHack splash generator (ASCII-only source, Chinese via escapes)."""
from PIL import Image, ImageDraw, ImageFont, ImageFilter

W, H = 780, 522
GREEN_TOP = (58, 205, 129)
GREEN_BOTTOM = (32, 178, 104)
WHITE = (255, 255, 255)
MARGIN_X, MARGIN_Y = 16, 16
CARD_W, CARD_H = W - MARGIN_X * 2, H - MARGIN_Y * 2
RADIUS = 18

SEEWO = "\u5e0c\u6c83\u6613+"          # 希沃易+
TITLE = "\u5e0c\u6c83\u767d\u677f"      # 希沃白板
ERASED = "\u5df2\u64e6\u9664"          # 已擦除
SUB = "BIG \u6a21\u5f0f \u00b7 \u6b63\u5728\u542f\u52a8\u2026"  # BIG 模式 · 正在启动…


def vgrad(size, top, bottom):
    w, h = size
    img = Image.new("RGB", (w, max(1, h)), top)
    d = ImageDraw.Draw(img)
    for y in range(max(1, h)):
        t = y / max(1, h - 1)
        d.line([(0, y), (w, y)],
               fill=tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)))
    return img


def font(size, bold=True):
    cands = []
    if bold:
        cands.append(r"C:\Windows\Fonts\msyhbd.ttc")
    cands += [r"C:\Windows\Fonts\msyh.ttc", r"C:\Windows\Fonts\simhei.ttf"]
    for c in cands:
        try:
            return ImageFont.truetype(c, size)
        except Exception:
            continue
    return ImageFont.load_default()


def rounded_mask(size, radius):
    m = Image.new("L", size, 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, size[0] - 1, size[1] - 1],
                                        radius=radius, fill=255)
    return m


# background + shadow
base = Image.new("RGB", (W, H), (243, 244, 246))
shadow = Image.new("RGBA", (W, H), (0, 0, 0, 0))
sd = ImageDraw.Draw(shadow)
sd.rounded_rectangle([MARGIN_X + 3, MARGIN_Y + 7,
                      MARGIN_X + CARD_W + 3, MARGIN_Y + CARD_H + 7],
                     radius=RADIUS, fill=(50, 85, 70, 65))
shadow = shadow.filter(ImageFilter.GaussianBlur(10))
base = Image.alpha_composite(base.convert("RGBA"), shadow).convert("RGB")

# card
card = vgrad((CARD_W, CARD_H), GREEN_TOP, GREEN_BOTTOM).convert("RGBA")
gloss = Image.new("RGBA", (CARD_W, 110), (255, 255, 255, 0))
gd = ImageDraw.Draw(gloss)
for y in range(110):
    gd.line([(0, y), (CARD_W, y)], fill=(255, 255, 255, int(38 * (1 - y / 110))))
_g = Image.new("RGBA", (CARD_W, CARD_H), (255, 255, 255, 0))
_g.paste(gloss.filter(ImageFilter.GaussianBlur(8)), (0, 0))
card = Image.alpha_composite(card, _g)

pk = ImageDraw.Draw(card)
for gx in range(20, CARD_W - 10, 24):
    for gy in range(20, CARD_H - 10, 24):
        if (gx // 24 + gy // 24) % 3 == 0:
            pk.ellipse([gx, gy, gx + 2, gy + 2], fill=(255, 255, 255, 24))

base.paste(card, (MARGIN_X, MARGIN_Y), rounded_mask((CARD_W, CARD_H), RADIUS))
d = ImageDraw.Draw(base, "RGBA")

# top-left brand
X0, Y0 = MARGIN_X + 34, MARGIN_Y + 26
d.text((X0, Y0), SEEWO, font=font(20), fill=WHITE)
d.line([(X0 + 100, Y0 + 6), (X0 + 100, Y0 + 26)], fill=(255, 255, 255, 150), width=1)
d.rounded_rectangle([X0 + 112, Y0 + 1, X0 + 148, Y0 + 32], radius=5, fill=WHITE)
d.text((X0 + 119, Y0 + 6), "EN", font=font(15), fill=(32, 178, 104))

# BIG badge
badge = Image.new("RGBA", (160, 70), (0, 0, 0, 0))
bd = ImageDraw.Draw(badge)
bd.rounded_rectangle([0, 0, 159, 69], radius=15, fill=(255, 208, 46, 255))
bd.rounded_rectangle([3, 3, 156, 66], radius=13, outline=(255, 255, 255, 110), width=2)
bf = font(40)
tw = bd.textlength("BIG", font=bf)
bd.text(((160 - tw) / 2, 9), "BIG", font=bf, fill=(28, 34, 46))
badge = badge.rotate(-11, expand=True, resample=Image.BICUBIC)
base.paste(badge, (W - MARGIN_X - 176, MARGIN_Y + 22), badge)

# board
bx0, by0, bx1, by1 = 178, 132, 602, 322
d.rounded_rectangle([bx0 + 5, by0 + 9, bx1 + 5, by1 + 9], radius=11, fill=(0, 60, 30, 55))
d.rounded_rectangle([bx0, by0, bx1, by1], radius=11, fill=WHITE)
d.rounded_rectangle([bx0 + 11, by0 + 11, bx1 - 11, by1 - 11], radius=6,
                    outline=(228, 233, 237), width=2)

d.line([(bx0 + 52, by1 - 62), (bx0 + 168, by1 - 122), (bx0 + 262, by1 - 74)],
       fill=(22, 110, 225), width=24, joint="curve")
d.ellipse([bx1 - 118, by1 - 108, bx1 - 42, by1 - 58], fill=(244, 246, 248))
d.text((bx1 - 114, by1 - 92), ERASED, font=font(13, bold=False), fill=(188, 195, 202))

cx = (bx0 + bx1) // 2
d.rounded_rectangle([cx - 6, by1 + 2, cx + 6, by1 + 38], radius=4, fill=(152, 162, 172))
d.line([(cx, by1 + 36), (bx0 + 48, by1 + 62)], fill=(120, 132, 140), width=8)
d.line([(cx, by1 + 36), (bx1 - 48, by1 + 62)], fill=(120, 132, 140), width=8)
for lx in (bx0 + 48, bx1 - 48):
    d.ellipse([lx - 9, by1 + 55, lx + 9, by1 + 73], fill=(98, 106, 114))

# title
tf = font(60)
tw = d.textlength(TITLE, font=tf)
tx = (W - tw) / 2
ty = 372
d.text((tx + 2, ty + 3), TITLE, font=tf, fill=(0, 80, 40, 60))
d.text((tx, ty), TITLE, font=tf, fill=WHITE)

sf = font(19, bold=False)
sw = d.textlength(SUB, font=sf)
d.text(((W - sw) / 2, ty + 68), SUB, font=sf, fill=(233, 255, 240))

foot = "Copyright \u00a9 2011-2026 Guangzhou Shirui. All Rights Reserved."
ff = font(11, bold=False)
fw = d.textlength(foot, font=ff)
d.text(((W - fw) / 2, H - MARGIN_Y - 22), foot, font=ff, fill=(206, 242, 220))

out = r"C:\Users\seewo\Documents\deepseek-harness\default-workspace\seewo-hack\shots\SplashScreen.big.png"
base.save(out, "PNG")
print("saved:", out, base.size)
