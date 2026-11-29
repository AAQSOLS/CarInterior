"""Generate high-impact vertical (9:16) promotional video reels for TikTok, Instagram Reels & YouTube Shorts.
Usage:
    python scripts/make-product-video.py --id 1034
    python scripts/make-product-video.py --id 1037
    python scripts/make-product-video.py --all-featured
"""
import os, sys, json, argparse, subprocess
from PIL import Image, ImageDraw, ImageFont, ImageFilter
import imageio_ffmpeg

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
VID_DIR = os.path.join(ROOT, "videos")
os.makedirs(VID_DIR, exist_ok=True)

WIDTH = 1080
HEIGHT = 1920
FPS = 30

# Colors (matching CarInterior.pk branding)
COLOR_BG = (12, 14, 10)
COLOR_LIME = (198, 224, 43)   # #c6e02b
COLOR_WHITE = (255, 255, 255)
COLOR_INK = (10, 10, 10)
COLOR_MUTED = (180, 185, 175)
COLOR_CARD = (22, 26, 18)

FONT_PATH_BOLD = r"C:\Windows\Fonts\segoeuib.ttf"
FONT_PATH_REG = r"C:\Windows\Fonts\segoeui.ttf"
FONT_PATH_IMPACT = r"C:\Windows\Fonts\impact.ttf"

def get_font(path, size):
    try:
        return ImageFont.truetype(path, size)
    except Exception:
        return ImageFont.load_default()

def create_product_slide(p, img_path, headline, subline, price_tag=True, is_outro=False):
    # 1. Base canvas
    canvas = Image.new("RGB", (WIDTH, HEIGHT), COLOR_BG)
    draw = ImageDraw.Draw(canvas)

    # 2. Blurred background from product image
    if os.path.exists(img_path):
        try:
            bg_im = Image.open(img_path).convert("RGB")
            bg_im = bg_im.resize((WIDTH, HEIGHT), Image.LANCZOS)
            bg_im = bg_im.filter(ImageFilter.GaussianBlur(40))
            # Darken
            overlay = Image.new("RGBA", (WIDTH, HEIGHT), (10, 12, 8, 190))
            bg_im = Image.alpha_composite(bg_im.convert("RGBA"), overlay).convert("RGB")
            canvas.paste(bg_im, (0, 0))
        except Exception:
            pass

    draw = ImageDraw.Draw(canvas)

    # 3. Top Header Bar: Logo & Badge
    # Brand Pill
    brand_w, brand_h = 420, 72
    brand_x, brand_y = (WIDTH - brand_w) // 2, 80
    draw.rounded_rectangle([brand_x, brand_y, brand_x + brand_w, brand_y + brand_h], radius=36, fill=(20, 24, 16))
    draw.rounded_rectangle([brand_x, brand_y, brand_x + brand_w, brand_y + brand_h], radius=36, outline=COLOR_LIME, width=3)
    
    font_brand = get_font(FONT_PATH_BOLD, 36)
    draw.text((brand_x + 35, brand_y + 14), "CarInterior", fill=COLOR_WHITE, font=font_brand)
    # Lime dot
    draw.text((brand_x + 235, brand_y + 14), ".pk", fill=COLOR_LIME, font=font_brand)

    # Top Tagline
    font_subhead = get_font(FONT_PATH_REG, 26)
    tag_text = "NATIONWIDE CASH ON DELIVERY"
    bbox = font_subhead.getbbox(tag_text)
    draw.text(((WIDTH - (bbox[2] - bbox[0])) // 2, 175), tag_text, fill=COLOR_MUTED, font=font_subhead)

    # 4. Center Product Image Box
    if not is_outro and os.path.exists(img_path):
        try:
            prod_im = Image.open(img_path).convert("RGB")
            # Fit inside 920 x 920
            box_size = 900
            prod_im.thumbnail((box_size, box_size), Image.LANCZOS)
            
            # Create a card background
            card_w, card_h = prod_im.width + 40, prod_im.height + 40
            card_x = (WIDTH - card_w) // 2
            card_y = 250 + (900 - card_h) // 2
            
            # Rounded white card back
            draw.rounded_rectangle([card_x, card_y, card_x + card_w, card_y + card_h], radius=28, fill=(245, 246, 241))
            canvas.paste(prod_im, (card_x + 20, card_y + 20))
        except Exception as e:
            print("Image load error:", e)

    # 5. Outro Screen Graphics
    if is_outro:
        # Central Big Box
        box_top = 380
        draw.rounded_rectangle([90, box_top, WIDTH - 90, box_top + 780], radius=32, fill=(20, 25, 17), outline=COLOR_LIME, width=4)
        
        f_big = get_font(FONT_PATH_BOLD, 54)
        f_mid = get_font(FONT_PATH_BOLD, 42)
        f_norm = get_font(FONT_PATH_REG, 34)
        
        draw.text((140, box_top + 60), "ORDER ONLINE TODAY", fill=COLOR_LIME, font=f_big)
        draw.text((140, box_top + 160), "✔ Cash on Delivery Across Pakistan", fill=COLOR_WHITE, font=f_norm)
        draw.text((140, box_top + 230), "✔ 14-Day Return Guarantee", fill=COLOR_WHITE, font=f_norm)
        draw.text((140, box_top + 300), "✔ Right Fit or Free Exchange", fill=COLOR_WHITE, font=f_norm)
        draw.text((140, box_top + 370), "✔ Delivery in 2-4 Days", fill=COLOR_WHITE, font=f_norm)
        
        # WhatsApp pill
        wa_y = box_top + 480
        draw.rounded_rectangle([130, wa_y, WIDTH - 130, wa_y + 110], radius=55, fill=(37, 211, 102))
        f_wa = get_font(FONT_PATH_BOLD, 44)
        draw.text((180, wa_y + 26), "WhatsApp: 0312 0506070", fill=(10, 20, 10), font=f_wa)
        
        # Web Link
        f_url = get_font(FONT_PATH_BOLD, 46)
        draw.text((250, box_top + 640), "www.carinterior.pk", fill=COLOR_WHITE, font=f_url)

    # 6. Bottom Information Card
    card_bottom_y = 1240
    draw.rounded_rectangle([60, card_bottom_y, WIDTH - 60, HEIGHT - 100], radius=32, fill=(18, 22, 15))
    draw.rounded_rectangle([60, card_bottom_y, WIDTH - 60, HEIGHT - 100], radius=32, outline=(50, 60, 40), width=2)

    # Price Badge
    if price_tag:
        badge_w, badge_h = 360, 80
        badge_x, badge_y = 100, card_bottom_y + 40
        draw.rounded_rectangle([badge_x, badge_y, badge_x + badge_w, badge_y + badge_h], radius=20, fill=COLOR_LIME)
        f_price = get_font(FONT_PATH_IMPACT, 48)
        draw.text((badge_x + 25, badge_y + 10), f"Rs. {p['price']:,}", fill=COLOR_INK, font=f_price)

        # Free Delivery / Shipping pill
        f_del = get_font(FONT_PATH_BOLD, 28)
        del_text = "FREE DELIVERY" if p["price"] >= 3000 else "+ Rs. 250 Delivery"
        draw.text((badge_x + badge_w + 30, badge_y + 22), del_text, fill=COLOR_LIME, font=f_del)

    # Title & Subline
    f_title = get_font(FONT_PATH_BOLD, 42)
    f_body = get_font(FONT_PATH_REG, 30)

    # Word wrap headline
    words = headline.split()
    lines = []
    cur_line = ""
    for w in words:
        test = (cur_line + " " + w).strip()
        if len(test) <= 32:
            cur_line = test
        else:
            lines.append(cur_line)
            cur_line = w
    if cur_line:
        lines.append(cur_line)

    text_y = card_bottom_y + (150 if price_tag else 50)
    for l in lines[:2]:
        draw.text((100, text_y), l, fill=COLOR_WHITE, font=f_title)
        text_y += 54

    # Subline bullet / note
    if subline:
        draw.text((100, text_y + 15), subline, fill=COLOR_MUTED, font=f_body)

    # Bottom website banner
    f_bot = get_font(FONT_PATH_BOLD, 28)
    draw.text((100, HEIGHT - 160), "ORDER ONLINE AT CARINTERIOR.PK", fill=COLOR_LIME, font=f_bot)

    return canvas

def make_video_for_product(p):
    slug = p["slug"] if "slug" in p else f"prod-{p['id']}"
    out_path = os.path.join(VID_DIR, f"{slug}.mp4")
    print(f"\n[+] Generating video for: {p['name']} -> {out_path}")

    # Gather images
    imgs = [os.path.join(ROOT, img.lstrip("/")) for img in p.get("images", [])]
    valid_imgs = [i for i in imgs if os.path.exists(i)]
    if not valid_imgs:
        print("  [-] No valid images found!")
        return None

    # Specs
    specs = p.get("specs", ["Premium quality automotive upgrade", "Direct custom fitment"])
    spec1 = specs[0] if len(specs) > 0 else "Premium heavy-duty protection"
    spec2 = specs[1] if len(specs) > 1 else "Custom-tailored for Pakistani cars"

    # Define Scenes (each lasting 2.5 - 3 seconds)
    scenes = [
        # Scene 1: Hook with main image
        {
            "img": valid_imgs[0],
            "title": p["name"],
            "subline": f"Fit: {p.get('cars', 'Universal')[:42]}...",
            "price": True,
            "duration": 3.0,
            "outro": False
        },
        # Scene 2: Feature 1
        {
            "img": valid_imgs[1] if len(valid_imgs) > 1 else valid_imgs[0],
            "title": spec1[:50],
            "subline": "Engineered for Pakistan roads & weather",
            "price": True,
            "duration": 2.5,
            "outro": False
        },
        # Scene 3: Feature 2
        {
            "img": valid_imgs[2] if len(valid_imgs) > 2 else valid_imgs[0],
            "title": spec2[:50],
            "subline": "14-Day Right Fit or Free Exchange Guarantee",
            "price": True,
            "duration": 2.5,
            "outro": False
        },
        # Scene 4: Outro Call to Action
        {
            "img": valid_imgs[0],
            "title": "Cash on Delivery Nationwide",
            "subline": "Tap the link below or WhatsApp 0312 0506070",
            "price": False,
            "duration": 3.0,
            "outro": True
        }
    ]

    # Pre-render slides
    rendered_slides = []
    for sc in scenes:
        im = create_product_slide(p, sc["img"], sc["title"], sc["subline"], sc["price"], sc["outro"])
        rendered_slides.append((im, sc["duration"]))

    # Stream frames into ffmpeg
    ffmpeg_exe = imageio_ffmpeg.get_ffmpeg_exe()
    cmd = [
        ffmpeg_exe,
        "-y",
        "-f", "rawvideo",
        "-vcodec", "rawvideo",
        "-s", f"{WIDTH}x{HEIGHT}",
        "-pix_fmt", "rgb24",
        "-r", str(FPS),
        "-i", "-",
        "-c:v", "libx264",
        "-pix_fmt", "yuv420p",
        "-preset", "fast",
        "-crf", "22",
        out_path
    ]

    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stderr=subprocess.PIPE)

    for im, duration in rendered_slides:
        frame_bytes = im.tobytes()
        num_frames = int(duration * FPS)
        for _ in range(num_frames):
            proc.stdin.write(frame_bytes)

    proc.stdin.close()
    proc.wait()

    if os.path.exists(out_path) and os.path.getsize(out_path) > 0:
        size_mb = os.path.getsize(out_path) / (1024 * 1024)
        print(f"  [✓] Video successfully created: {out_path} ({size_mb:.2f} MB)")
        return out_path
    else:
        print("  [-] Video creation failed.")
        return None

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--id", type=int, help="Product ID to generate video for")
    parser.add_argument("--all-featured", action="store_true", help="Generate for top featured products")
    args = parser.parse_args()

    with open(os.path.join(ROOT, "data", "products.json"), "r", encoding="utf-8") as f:
        products = json.load(f)

    if args.id:
        p = next((x for x in products if x["id"] == args.id), None)
        if p:
            make_video_for_product(p)
        else:
            print(f"Product ID {args.id} not found.")
    elif args.all_featured:
        # Generate videos for top 5 key products (5D mats, top cover, curtains, seat cover, projector)
        featured_ids = [1034, 1037, 1040, 1031, 1025]
        for fid in featured_ids:
            p = next((x for x in products if x["id"] == fid), None)
            if p:
                make_video_for_product(p)
    else:
        # Default: generate for 1034 (5D floor mats) as demo
        p = next(x for x in products if x["id"] == 1034)
        make_video_for_product(p)
