"""
Build web-sized copies of product photos and the logo (originals are left untouched).

  images/<path>.jpg  ->  images-opt/thumb/<path>.webp   (max 720 px wide, for cards / cart)
                     ->  images-opt/full/<path>.webp    (max 1400 px on the long side, for the product modal)
                     ->  images-opt/og/<path>.jpg       (max 1200 px JPG, for og:image / schema.org image)
  assets/logo.jpg    ->  assets/logo-96.webp, assets/favicon-64.png, assets/apple-touch-icon.png (180 px)

Re-run after adding photos:  python scripts/optimize-images.py
Requires Pillow (pip install pillow). Skips outputs that are newer than their source.
"""
import os
import sys
from PIL import Image, ImageOps

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "images")
OUT = os.path.join(ROOT, "images-opt")
VARIANTS = {"thumb": dict(width=720, quality=72), "full": dict(long_side=1400, quality=78)}
# Social preview (og:image / schema): JPG, because some link-preview crawlers still skip WebP.
OG = dict(long_side=1200, quality=80)


def fresh(src, dst):
    return os.path.exists(dst) and os.path.getmtime(dst) >= os.path.getmtime(src)


def load(src):
    im = Image.open(src)
    im = ImageOps.exif_transpose(im)  # respect phone rotation
    return im.convert("RGB")


def resized(im, width=None, long_side=None):
    w, h = im.size
    if width and w > width:
        return im.resize((width, round(h * width / w)), Image.LANCZOS)
    if long_side and max(w, h) > long_side:
        s = long_side / max(w, h)
        return im.resize((round(w * s), round(h * s)), Image.LANCZOS)
    return im


def main():
    before = after = count = 0
    for dirpath, _, files in os.walk(SRC):
        for name in files:
            if not name.lower().endswith((".jpg", ".jpeg", ".png")):
                continue
            src = os.path.join(dirpath, name)
            rel = os.path.splitext(os.path.relpath(src, SRC))[0] + ".webp"
            before += os.path.getsize(src)
            im = None
            for variant, opts in VARIANTS.items():
                dst = os.path.join(OUT, variant, rel)
                if not fresh(src, dst):
                    im = im or load(src)
                    os.makedirs(os.path.dirname(dst), exist_ok=True)
                    out = resized(im, opts.get("width"), opts.get("long_side"))
                    out.save(dst, "WEBP", quality=opts["quality"], method=6)
                if variant == "thumb":
                    after += os.path.getsize(dst)
            og_dst = os.path.join(OUT, "og", os.path.splitext(rel)[0] + ".jpg")
            if not fresh(src, og_dst):
                im = im or load(src)
                os.makedirs(os.path.dirname(og_dst), exist_ok=True)
                resized(im, long_side=OG["long_side"]).save(og_dst, "JPEG", quality=OG["quality"], optimize=True, progressive=True)
            count += 1

    logo_src = os.path.join(ROOT, "assets", "logo.jpg")
    logo = load(logo_src)
    side = min(logo.size)
    sq = ImageOps.fit(logo, (side, side), Image.LANCZOS)
    sq.resize((96, 96), Image.LANCZOS).save(os.path.join(ROOT, "assets", "logo-96.webp"), "WEBP", quality=85, method=6)
    sq.resize((64, 64), Image.LANCZOS).save(os.path.join(ROOT, "assets", "favicon-64.png"), "PNG", optimize=True)
    sq.resize((180, 180), Image.LANCZOS).save(os.path.join(ROOT, "assets", "apple-touch-icon.png"), "PNG", optimize=True)
    sq.resize((192, 192), Image.LANCZOS).save(os.path.join(ROOT, "assets", "icon-192.png"), "PNG", optimize=True)
    sq.resize((512, 512), Image.LANCZOS).save(os.path.join(ROOT, "assets", "icon-512.png"), "PNG", optimize=True)

    print(f"{count} photos: originals {before / 1048576:.1f} MB -> thumbnails {after / 1048576:.1f} MB")


if __name__ == "__main__":
    sys.exit(main())
