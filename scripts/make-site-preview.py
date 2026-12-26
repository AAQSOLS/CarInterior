#!/usr/bin/env python3
"""Make the picture a shared link shows for the pages about the whole shop (home page, About, policies, the three
directories, a shop's profile): images-opt/og/site-preview.jpg, 1200 x 630 pixels, JPG, under 200 KB.

  python scripts/make-site-preview.py

It is built from files that are already in the repo: the logo (assets/logo.jpg), four product photos that are on the
site (PHOTOS below) and two lines the site already says. The colours are the site's own (css/seo-pages.css: ink and
lime). No price, no phone number. Run it again after changing a photo or a line, then run
python scripts/build-seo-pages.py, which reads the picture's size for og:image:width and og:image:height.
Requires Pillow (pip install pillow), like scripts/optimize-images.py.
"""
import os
import sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont, ImageOps

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "images-opt", "og", "site-preview.jpg")
SIZE = (1200, 630)
MAX_BYTES = 200 * 1024

INK, LIME, WHITE = (10, 10, 10), (198, 224, 43), (255, 255, 255)  # --ink, --lime and --white in css/seo-pages.css
NAME = "CarInterior.pk"
LINE = ("Car accessories online", "in Pakistan")  # one sentence on two rows
PILL = "Cash on delivery across Pakistan"
# Real photos of products on the site (never the seat cover pictures, which are computer-made): the picture under
# images-opt/og/ and where the middle of the square cut sits (0 = left or top, 1 = right or bottom). No photo whose
# cut shows a wattage figure that can be read: box wattage is not part of a product's name on this site.
PHOTOS = (
    ("047/liu-hjg-4-lens-fog-light-pair.jpg", (0.5, 0.5)),  # LIU HJG 4-lens fog light
    ("product 001/001.jpg", (0.5, 0.42)),                   # REGO Racing LED headlight kit
    ("008/008 (1).jpg", (0.12, 0.5)),                       # Y6 H4 mini LED projector lens (both lenses in the cut)
    ("product 002/002.jpg", (0.5, 0.5)),                    # MOTHER 6-copper LED headlight kit
)
# The site's font is Inter, then the system font (css/seo-pages.css). The first file found is used.
FONTS_BOLD = ("Inter-Bold.ttf", "segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf")
FONTS_SEMI = ("Inter-SemiBold.ttf", "seguisb.ttf", "segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf")
# The emblem inside assets/logo.jpg (1024 x 1024): its middle and the half side of the square that is cut out.
LOGO_MIDDLE, LOGO_HALF = (512, 453), 290

MARGIN = 56
TILE, GAP, RADIUS = 228, 16, 22


def font(names, size):
    for name in names:
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            continue
    sys.exit(f"make-site-preview: none of these fonts is installed: {', '.join(names)}")


def width(draw, text, f):
    left, _top, right, _bottom = draw.textbbox((0, 0), text, font=f)
    return right - left


def rounded(im, radius):
    """The picture with round corners (4x mask, so the edge is smooth)."""
    mask = Image.new("L", (im.width * 4, im.height * 4), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, mask.width - 1, mask.height - 1), radius * 4, fill=255)
    im = im.convert("RGBA")
    im.putalpha(mask.resize(im.size, Image.LANCZOS))
    return im


def emblem(side):
    """The round emblem of the logo, with a soft edge so it sits on the dark background."""
    logo = Image.open(os.path.join(ROOT, "assets", "logo.jpg")).convert("RGB")
    (cx, cy), half = LOGO_MIDDLE, LOGO_HALF
    cut = logo.crop((cx - half, cy - half, cx + half, cy + half)).resize((side, side), Image.LANCZOS)
    mask = Image.new("L", (side * 4, side * 4), 0)
    edge = side * 4 // 16
    ImageDraw.Draw(mask).ellipse((edge, edge, side * 4 - edge, side * 4 - edge), fill=255)
    mask = mask.filter(ImageFilter.GaussianBlur(edge / 2.5)).resize((side, side), Image.LANCZOS)
    cut.putalpha(mask)
    return cut


def main():
    im = Image.new("RGB", SIZE, INK)
    draw = ImageDraw.Draw(im)
    w, h = SIZE
    draw.rectangle((0, 0, w, 9), fill=LIME)  # the lime line on top of every page of the site

    # Right: four product photos in two rows.
    block = TILE * 2 + GAP
    x0, y0 = w - MARGIN - block, (h - block) // 2 + 4
    for i, (rel, middle) in enumerate(PHOTOS):
        photo = Image.open(os.path.join(ROOT, "images-opt", "og", *rel.split("/"))).convert("RGB")
        tile = rounded(ImageOps.fit(photo, (TILE, TILE), Image.LANCZOS, centering=middle), RADIUS)
        im.paste(tile, (x0 + (i % 2) * (TILE + GAP), y0 + (i // 2) * (TILE + GAP)), tile)

    # Left: emblem and name in one row, the sentence, then the lime label.
    column = x0 - MARGIN - 40
    logo_side = 112
    name_font = font(FONTS_BOLD, 62)
    while logo_side + 18 + width(draw, NAME, name_font) > column:
        name_font = font(FONTS_BOLD, name_font.size - 2)
    line_font = font(FONTS_SEMI, 50)
    while max(width(draw, row, line_font) for row in LINE) > column:
        line_font = font(FONTS_SEMI, line_font.size - 2)
    pill_font = font(FONTS_BOLD, 33)
    pad_x, pill_h = 26, 66
    while width(draw, PILL, pill_font) + 2 * pad_x > column:
        pill_font = font(FONTS_BOLD, pill_font.size - 1)
    row_h = round(line_font.size * 1.22)
    gap_1, gap_2 = 44, 40
    total = logo_side + gap_1 + row_h * len(LINE) + gap_2 + pill_h
    y = (h - total) // 2 + 4

    mark = emblem(logo_side)
    im.paste(mark, (MARGIN - 6, y), mark)
    name_x, name_y = MARGIN - 6 + logo_side + 18, y + logo_side // 2
    first = NAME[:NAME.index(".")]
    draw.text((name_x, name_y), first, font=name_font, fill=WHITE, anchor="lm")
    draw.text((name_x + draw.textlength(first, font=name_font), name_y), NAME[len(first):], font=name_font, fill=LIME,
              anchor="lm")
    y += logo_side + gap_1
    for row in LINE:
        draw.text((MARGIN, y + row_h // 2), row, font=line_font, fill=WHITE, anchor="lm")
        y += row_h
    y += gap_2
    pill_w = width(draw, PILL, pill_font) + 2 * pad_x
    draw.rounded_rectangle((MARGIN, y, MARGIN + pill_w, y + pill_h), pill_h // 2, fill=LIME)
    draw.text((MARGIN + pill_w // 2, y + pill_h // 2), PILL, font=pill_font, fill=INK, anchor="mm")

    for quality in (90, 86, 82, 78, 74, 70):
        im.save(OUT, "JPEG", quality=quality, optimize=True, progressive=True)
        if os.path.getsize(OUT) <= MAX_BYTES:
            break
    else:
        sys.exit(f"make-site-preview: {OUT} is still over {MAX_BYTES // 1024} KB")
    print(f"{os.path.relpath(OUT, ROOT)}: {w} x {h}, {os.path.getsize(OUT) / 1024:.0f} KB (JPG quality {quality})")


if __name__ == "__main__":
    main()
