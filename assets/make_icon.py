"""Generate the Zapret2 Auto application icon (rounded gradient tile with a white bolt)."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

OUT = Path(__file__).resolve().parent
S = 1024

def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))

# Diagonal blue-violet gradient.
img = Image.new("RGB", (S, S))
pix = img.load()
a, b, c = (89, 123, 255), (146, 104, 255), (105, 95, 255)
for y in range(S):
    for x in range(S):
        t = (x + y) / (2 * S - 2)
        if t < 0.55:
            col = lerp(a, b, t / 0.55)
        else:
            col = lerp(b, c, (t - 0.55) / 0.45)
        pix[x, y] = col

# Rounded-square mask.
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle((28, 28, S - 28, S - 28), radius=220, fill=255)

# Soft highlight across the top and a subtle drop shadow inside the lower edge.
overlay = Image.new("RGBA", (S, S), (0, 0, 0, 0))
od = ImageDraw.Draw(overlay)
od.rounded_rectangle((28, 28, S - 28, S * 0.53), radius=220, fill=(255, 255, 255, 34))
img = Image.alpha_composite(img.convert("RGBA"), overlay)

# Thin light top rim for a polished tile.
rim = Image.new("RGBA", (S, S), (0, 0, 0, 0))
rd = ImageDraw.Draw(rim)
rd.rounded_rectangle((30, 30, S - 30, S - 30), radius=218, outline=(255, 255, 255, 78), width=10)
img = Image.alpha_composite(img, rim)

# Lightning bolt (same geometry as the in-app logo).
pts = [(0.57, 0.13), (0.235, 0.555), (0.465, 0.555), (0.395, 0.87), (0.77, 0.425), (0.535, 0.425)]
poly = [(round(x * S), round(y * S)) for x, y in pts]
bolt_shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
bs = ImageDraw.Draw(bolt_shadow)
bs.polygon([(x + 10, y + 22) for x, y in poly], fill=(31, 24, 100, 110))
bolt_shadow = bolt_shadow.filter(ImageFilter.GaussianBlur(18))
img = Image.alpha_composite(img, bolt_shadow)
bolt = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(bolt).polygon(poly, fill=(255, 255, 255, 255))
img = Image.alpha_composite(img, bolt)

img.putalpha(mask)
icon = img.resize((512, 512), Image.Resampling.LANCZOS)
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
icon.save(OUT / "app.ico", format="ICO", sizes=[(s, s) for s in sizes])
icon.resize((256, 256), Image.Resampling.LANCZOS).save(OUT / "app-icon-256.png")
print("wrote", OUT / "app.ico")
