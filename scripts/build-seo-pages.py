#!/usr/bin/env python3
"""Build everything derived from the catalog.

Single source of truth: data/products.json + data/sellers.json. This script writes:
  - the inline catalog + seller filter in index.html (between CATALOG / SELLERS markers)
  - static product, category, fitment and partner pages + sitemap.xml
  - google-apps-script/Catalog.gs (server-side price + seller table used by create_order)
"""
from __future__ import annotations

import json
import re
import sys
import html as html_lib
from pathlib import Path
from urllib.parse import quote

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "data" / "products.json"
SELLERS = ROOT / "data" / "sellers.json"
INDEX = ROOT / "index.html"
GAS_CATALOG = ROOT / "google-apps-script" / "Catalog.gs"
SITE = "https://carinterior.pk"

# Public fields only. Phone/WhatsApp/email for orders live in the Sheet "Sellers" tab, never in the repo.
SELLER_PUBLIC_FIELDS = ("seller_id", "name", "slug", "city", "area", "public_whatsapp")
POLICY_PAGES = ("shipping", "returns", "privacy")
OPT = ROOT / "images-opt"  # built by scripts/optimize-images.py (run it first)

# Match js/config.js enableOnlinePay until Safepay is live server-side.
ENABLE_ONLINE_PREPAY = False
COD_DELIVERY_FEE = 250


def opt_url(img: str, variant: str, ext: str) -> str | None:
    """'/images/x/y.jpg' -> '/images-opt/<variant>/x/y<ext>' if that file exists, else None."""
    p = img.lstrip("/")
    if not p.startswith("images/"):
        return None
    rel = Path(p[len("images/"):]).with_suffix(ext)
    if not (OPT / variant / rel).exists():
        return None
    return "/" + "/".join(["images-opt", variant, *rel.parts])


def abs_url(path: str) -> str:
    return SITE + quote(path)


def picture(img: str, variant: str, alt: str, width: int, height: int, loading: str) -> str:
    """WebP via <picture> with the original JPG as fallback."""
    tag = (f'<img src="{html_lib.escape(img)}" alt="{html_lib.escape(alt)}" width="{width}" height="{height}" '
           f'loading="{loading}" decoding="async">')
    webp = opt_url(img, variant, ".webp")
    if not webp:
        return tag
    # srcset splits on whitespace, so file names with spaces ("008 (1).webp") must be percent-encoded.
    return f'<picture><source srcset="{html_lib.escape(quote(webp))}" type="image/webp">{tag}</picture>'

CATEGORY_LABELS = {
    "headlights": "LED Headlights",
    "projectors": "Mini Projector Lenses",
    "interior_leds": "Car Interior LED Lights",
    "offroad_lights": "Off-Road LED Light Bars",
    "motorcycle_leds": "Motorcycle LED Lights",
}

CATEGORY_SLUGS = {
    "headlights": "led-headlights-pakistan",
    "projectors": "mini-projector-lens-pakistan",
    "interior_leds": "car-interior-led-lights-pakistan",
    "offroad_lights": "off-road-led-light-bar-pakistan",
    "motorcycle_leds": "motorcycle-led-lights-pakistan",
}

FITMENTS = [
    ("suzuki-alto", "Suzuki Alto", "Alto"),
    ("toyota-corolla", "Toyota Corolla", "Corolla"),
    ("honda-civic", "Honda Civic", "Civic"),
    ("honda-city", "Honda City", "City"),
    ("suzuki-swift", "Suzuki Swift", "Swift"),
    ("toyota-yaris", "Toyota Yaris", "Yaris"),
]


def slugify(name: str) -> str:
    s = name.lower()
    s = re.sub(r"[^a-z0-9]+", "-", s)
    s = re.sub(r"-+", "-", s).strip("-")
    return s[:72].rstrip("-") or "product"


def money(n: int) -> str:
    return f"Rs. {n:,}"


def seo_body(p: dict) -> str:
    cat = CATEGORY_LABELS.get(p["category"], p["category"])
    pay_line = (
        f"Pay online and save 10% with free shipping (launching soon). "
        if ENABLE_ONLINE_PREPAY
        else f"Checkout is <strong>cash on delivery</strong> at {money(p['price'])} plus Rs. {COD_DELIVERY_FEE:,} delivery fee. "
    )
    return f"""
<p>Buy <strong>{html_lib.escape(p['name'])}</strong> in Pakistan with nationwide delivery from CarInterior.pk.
SKU <strong>{html_lib.escape(p['sku'])}</strong> is a {html_lib.escape(p['tier'].lower())} {html_lib.escape(cat.lower())} option
for {html_lib.escape(p['socket'])} fitment. Retail price is {money(p['price'])}. {pay_line}
We confirm every COD order by phone before dispatch.</p>
<p>Popular fitment includes {html_lib.escape(p['cars'])}. CarInterior.pk stocks verified automotive LED lighting with
plug-and-play installation — no headlight opening required on most projector kits. Order support:
<a href="mailto:info@carinterior.pk">info@carinterior.pk</a> or Instagram <a href="https://www.instagram.com/carinterior.pk/">@carinterior.pk</a>.</p>
<p>Search terms customers use: {html_lib.escape(p['name'])} price in Pakistan, {html_lib.escape(p['socket'])} LED
{html_lib.escape(cat)} Karachi Lahore Islamabad, buy car LED lights online Pakistan COD.</p>
"""


def page_shell(title: str, desc: str, canonical: str, body: str, extra_schema: str = "", og_image: str = "",
               track: str = "") -> str:
    og_tags = ""
    if og_image:
        og_tags = (f'<meta property="og:image" content="{html_lib.escape(og_image)}">\n'
                   f'  <meta name="twitter:card" content="summary_large_image">\n  ')
    return f"""<!DOCTYPE html>
<html lang="en-PK">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <title>{html_lib.escape(title)}</title>
  <meta name="description" content="{html_lib.escape(desc)}">
  <meta name="robots" content="index, follow, max-image-preview:large">
  <link rel="canonical" href="{canonical}">
  <meta property="og:type" content="product">
  <meta property="og:url" content="{canonical}">
  <meta property="og:title" content="{html_lib.escape(title)}">
  <meta property="og:description" content="{html_lib.escape(desc)}">
  <meta property="og:site_name" content="CarInterior.pk">
  <meta property="og:locale" content="en_PK">
  {og_tags}<link rel="stylesheet" href="/css/seo-pages.css">
  <link rel="icon" href="/assets/favicon-64.png" type="image/png" sizes="64x64">
  <script src="/js/config.js"></script>
  <script src="/js/tracking.js"></script>{track}
  {extra_schema}
</head>
<body>
  <header class="seo-header">
    <div class="wrap">
      <a class="brand" href="/">CarInterior<span>.pk</span></a>
      <a class="btn-shop" href="/">Shop all 26 products →</a>
    </div>
  </header>
  <main class="wrap">
{body}
  </main>
  <footer class="seo-footer">
    <div class="wrap">
      <p>© 2026 CarInterior.pk · <a href="mailto:info@carinterior.pk">info@carinterior.pk</a> · LED headlights &amp; interior lights Pakistan</p>
    </div>
  </footer>
</body>
</html>
"""


def product_page(p: dict, slug: str) -> str:
    img = p["images"][0] if p["images"] else "/assets/logo.jpg"
    if not img.startswith("/"):
        img = "/" + img
    # Social/schema image: ~1200px JPG (images-opt/og), falling back to the original.
    img_abs = abs_url(opt_url(img, "og", ".jpg") or img)
    title = f"{p['name']} Price in Pakistan ({p['sku']}) | CarInterior.pk"
    desc = (
        f"{p['name']} — {money(p['price'])} in Pakistan. "
        + (
            f"Online prepay 10% off (launching soon). "
            if ENABLE_ONLINE_PREPAY
            else f"Cash on delivery nationwide (Rs. {COD_DELIVERY_FEE:,} delivery). "
        )
        + f"Fitment: {p['cars'][:120]}."
    )
    canonical = f"{SITE}/p/{slug}/"
    specs_li = "".join(f"<li>{html_lib.escape(s)}</li>" for s in p.get("specs", []))
    schema = f"""<script type="application/ld+json">
{{
  "@context": "https://schema.org",
  "@graph": [
    {{
      "@type": "BreadcrumbList",
      "itemListElement": [
        {{"@type": "ListItem", "position": 1, "name": "Home", "item": "{SITE}/"}},
        {{"@type": "ListItem", "position": 2, "name": "{html_lib.escape(CATEGORY_LABELS.get(p['category'], p['category']))}", "item": "{SITE}/categories/{CATEGORY_SLUGS.get(p['category'], 'products')}/"}},
        {{"@type": "ListItem", "position": 3, "name": "{html_lib.escape(p['name'])}", "item": "{canonical}"}}
      ]
    }},
    {{
      "@type": "Product",
      "name": {json.dumps(p['name'])},
      "sku": {json.dumps(p['sku'])},
      "image": {json.dumps(img_abs)},
      "description": {json.dumps(desc)},
      "brand": {{"@type": "Brand", "name": {json.dumps(p.get('brand', 'CarInterior.pk'))}}},
      "offers": {{
        "@type": "Offer",
        "url": "{canonical}",
        "priceCurrency": "PKR",
        "price": "{p['price']}",
        "availability": "https://schema.org/InStock",
        "seller": {{"@type": "Organization", "name": {json.dumps(p.get("seller", "CarInterior.pk"))}}}
      }}
    }}
  ]
}}
</script>"""
    body = f"""
    <nav class="breadcrumb" aria-label="Breadcrumb"><a href="/">Home</a> ›
      <a href="/categories/{CATEGORY_SLUGS.get(p['category'], 'products')}/">{html_lib.escape(CATEGORY_LABELS.get(p['category'], p['category']))}</a> ›
      <span>{html_lib.escape(p['sku'])}</span></nav>
    <article>
      <h1>{html_lib.escape(p['name'])}</h1>
      <p class="lead">{money(p['price'])} · {"Online prepay 10% off (soon)" if ENABLE_ONLINE_PREPAY else f"COD + Rs. {COD_DELIVERY_FEE:,} delivery"} · SKU {html_lib.escape(p['sku'])}</p>
      <p class="sold-by">Sold &amp; delivered by <a href="/partners/{html_lib.escape(p['seller_slug'])}/">{html_lib.escape(p['seller'])}</a>, {html_lib.escape(p['seller_city'])}</p>
      <figure class="hero-img">{picture(img, "full", f"{p['name']} Pakistan price CarInterior.pk", 800, 800, "eager")}</figure>
      <div class="cta-row">
        <a class="btn-primary" href="/?sku={html_lib.escape(p['sku'])}#catalogSection">Add to cart &amp; checkout</a>
        <a class="btn-secondary" href="mailto:info@carinterior.pk?subject=Question%20about%20{html_lib.escape(p['sku'])}">Email support</a>
      </div>
      <h2>Specifications</h2>
      <ul class="specs">{specs_li}</ul>
      <h2>Car fitment</h2>
      <p>{html_lib.escape(p['cars'])}</p>
      <h2>About this product</h2>
      {seo_body(p)}
    </article>
"""
    # Meta Pixel ViewContent (tracking.js starts the Pixel only when js/config.js has metaPixelId).
    view = json.dumps({"content_name": p["name"], "content_ids": [p["sku"]], "content_type": "product",
                       "value": p["price"], "currency": "PKR"}).replace("</", "<\\/")
    track = ("\n  <script>window.CarInteriorTracking && CarInteriorTracking.metaTrack(\"ViewContent\", "
             + view + ");</script>")
    return page_shell(title, desc, canonical, body, schema, og_image=img_abs, track=track)


def category_page(cat_key: str, products: list[dict]) -> str:
    label = CATEGORY_LABELS[cat_key]
    slug = CATEGORY_SLUGS[cat_key]
    items = [p for p in products if p["category"] == cat_key]
    canonical = f"{SITE}/categories/{slug}/"
    title = f"{label} Price in Pakistan | Buy Online | CarInterior.pk"
    desc = (
        f"Shop {len(items)} {label.lower()} with nationwide delivery. "
        + (
            "10% off online payment + free shipping."
            if ENABLE_ONLINE_PREPAY
            else f"Cash on delivery across Pakistan (Rs. {COD_DELIVERY_FEE:,} delivery fee)."
        )
    )
    cards = ""
    for p in items:
        ps = slugify(f"{p['sku']}-{p['name']}")
        img = p["images"][0] if p["images"] else "assets/logo.jpg"
        if not img.startswith("/"):
            img = "/" + img
        cards += f"""
        <article class="card">
          <a href="/p/{ps}/">{picture(img, "thumb", p['name'], 320, 320, "lazy")}</a>
          <h3><a href="/p/{ps}/">{html_lib.escape(p['name'])}</a></h3>
          <p>{money(p['price'])} · <a href="/?sku={html_lib.escape(p['sku'])}">Buy now</a></p>
        </article>"""
    body = f"""
    <h1>{html_lib.escape(label)} in Pakistan</h1>
    <p class="lead">Official CarInterior.pk catalog — {len(items)} products. {"Pay online for 10% off and free delivery, or COD." if ENABLE_ONLINE_PREPAY else f"Cash on delivery nationwide (Rs. {COD_DELIVERY_FEE:,} delivery fee)."}</p>
    <div class="grid">{cards}</div>
"""
    schema = f'<script type="application/ld+json">{{"@context":"https://schema.org","@type":"CollectionPage","name":{json.dumps(title)},"url":{json.dumps(canonical)}}}</script>'
    return page_shell(title, desc, canonical, body, schema)


def fitment_page(slug: str, label: str, needle: str, products: list[dict]) -> str:
    canonical = f"{SITE}/fitment/{slug}/"
    matched = [p for p in products if needle.lower() in (p.get("cars", "") + " " + p.get("name", "")).lower()]
    title = f"{label} LED Headlights &amp; Interior Lights Pakistan | CarInterior.pk"
    title_plain = f"{label} LED Headlights & Interior Lights Pakistan | CarInterior.pk"
    desc = (
        f"Best LED headlights, projector lenses and cabin lights for {label} owners in Pakistan. "
        + ("COD and online prepay." if ENABLE_ONLINE_PREPAY else f"Cash on delivery (Rs. {COD_DELIVERY_FEE:,} delivery).")
        + " CarInterior.pk fitment-matched catalog."
    )
    lis = "".join(
        f'<li><a href="/p/{slugify(p["sku"] + "-" + p["name"])}/">{html_lib.escape(p["name"])}</a> — {money(p["price"])}</li>'
        for p in matched[:15]
    )
    body = f"""
    <h1>{html_lib.escape(label)} lighting upgrades (Pakistan)</h1>
    <p class="lead">Model-matched LED headlights, Y6-style mini projectors, and white cabin LEDs for {html_lib.escape(label)}. Nationwide shipping from CarInterior.pk.</p>
    <h2>Recommended for {html_lib.escape(label)}</h2>
    <ul class="fitment-list">{lis or "<li>See full <a href=\"/\">store catalog</a>.</li>"}</ul>
    <p>Search: {html_lib.escape(label)} LED headlight price Pakistan, {html_lib.escape(label)} H4 bulb upgrade Lahore Karachi.</p>
    <a class="btn-primary" href="/?car={html_lib.escape(needle)}#catalogSection">Filter shop for {html_lib.escape(label)}</a>
"""
    return page_shell(title_plain, desc, canonical, body)


def partner_page(s: dict, items: list[dict]) -> str:
    """Seller page. 'Verified' wording and store schema only once the seller's written consent is on file (CI-009)."""
    canonical = f"{SITE}/partners/{s['slug']}/"
    name = html_lib.escape(s["name"])
    consent = bool(s.get("consent_on_file"))
    title = f"{s['name']} {s['city']} | LED Stock on CarInterior.pk"
    desc = (f"{len(items)} LED headlights, projectors and interior lights on CarInterior.pk are sold and delivered by "
            f"{s['name']}, {s['area']}, {s['city']}. Nationwide cash on delivery.")
    lead = (f"<strong>Verified partner.</strong> {len(items)} products on CarInterior.pk are sold and delivered by {name}."
            if consent else
            f"{len(items)} products on CarInterior.pk are listed as sold and delivered by {name}.")
    rows = [f"<li><strong>Area:</strong> {html_lib.escape(s['area'])}, {html_lib.escape(s['city'])}</li>"]
    if s.get("address"):
        rows.append(f"<li><strong>Address:</strong> {html_lib.escape(s['address'])}</li>")
    if s.get("hours"):
        rows.append(f"<li><strong>Hours:</strong> {html_lib.escape(s['hours'])}</li>")
    if s.get("facebook_url"):
        rows.append(f'<li><strong>Facebook:</strong> <a href="{html_lib.escape(s["facebook_url"])}" rel="noopener" target="_blank">{name}</a></li>')
    lis = "".join(
        f'<li><a href="/p/{slugify(p["sku"] + "-" + p["name"])}/">{html_lib.escape(p["name"])}</a> — {money(p["price"])}</li>'
        for p in items
    )
    schema = ""
    if consent:
        schema = ('<script type="application/ld+json">' + json.dumps({
            "@context": "https://schema.org", "@type": "AutoPartsStore", "name": s["name"],
            "address": {"@type": "PostalAddress", "streetAddress": s.get("address", ""),
                        "addressLocality": s["city"], "addressCountry": "PK"},
            "parentOrganization": {"@type": "Organization", "name": "CarInterior.pk", "url": f"{SITE}/"},
        }) + "</script>")
    body = f"""
    <h1>{name}</h1>
    <p class="lead">{lead} You order on <strong>carinterior.pk</strong>; the shop confirms by phone and ships to you.</p>
    <h2>Shop location</h2>
    <ul class="specs">{"".join(rows)}</ul>
    <h2>Products from {name} ({len(items)})</h2>
    <ul class="fitment-list">{lis}</ul>
    <p><a class="btn-primary" href="/?seller={quote(s['seller_id'])}#catalogSection">Shop {name} products</a></p>
    <h2>Customer support</h2>
    <p>CarInterior.pk is your point of contact for orders, returns and complaints:
      <a href="mailto:info@carinterior.pk">info@carinterior.pk</a>.</p>
"""
    return page_shell(title, desc, canonical, body, schema)


def load_catalog() -> tuple[list[dict], list[dict]]:
    products: list[dict] = json.loads(DATA.read_text(encoding="utf-8"))
    sellers: list[dict] = json.loads(SELLERS.read_text(encoding="utf-8"))
    by_id = {s["seller_id"]: s for s in sellers}
    errors = []
    if len(by_id) != len(sellers):
        errors.append("duplicate seller_id in sellers.json")
    skus = [p["sku"] for p in products]
    if len(set(skus)) != len(skus):
        errors.append("duplicate sku in products.json")
    for p in products:
        if "seller" in p:
            errors.append(f"{p['sku']}: remove 'seller' (display name is derived from sellers.json)")
        s = by_id.get(p.get("seller_id"))
        if not s:
            errors.append(f"{p['sku']}: unknown seller_id {p.get('seller_id')!r}")
            continue
        if not isinstance(p.get("price"), int) or p["price"] <= 0:
            errors.append(f"{p['sku']}: price must be a positive integer")
        p["seller"] = s["name"]
        p["seller_city"] = s["city"]
        p["seller_slug"] = s["slug"]
    if errors:
        sys.exit("Catalog errors:\n  " + "\n  ".join(errors))
    return products, sellers


def replace_between(text: str, start: str, end: str, inner: str) -> str:
    """Replace everything between the line containing `start` and the line containing `end`."""
    i = text.index(start)
    i = text.index("\n", i) + 1
    j = text.index(end, i)
    j = text.rfind("\n", 0, j) + 1
    return text[:i] + inner + text[j:]


def write_index_catalog(products: list[dict], sellers: list[dict]) -> None:
    active = [s for s in sellers if s.get("status") == "active"]
    live = [p for p in products if any(s["seller_id"] == p["seller_id"] for s in active)]
    payload = {
        "products": live,
        "sellers": [{k: s.get(k, "") for k in SELLER_PUBLIC_FIELDS} for s in active],
    }
    js = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/")
    html = INDEX.read_text(encoding="utf-8")
    html = replace_between(html, "<!-- CATALOG:START", "<!-- CATALOG:END", f"  <script>window.CI_CATALOG = {js};</script>\n")
    options = "".join(
        f'            <option value="{html_lib.escape(s["seller_id"])}">{html_lib.escape(s["name"])} ({html_lib.escape(s["city"])})</option>\n'
        for s in active
    )
    html = replace_between(html, "<!-- SELLERS:START", "<!-- SELLERS:END", options)
    INDEX.write_text(html, encoding="utf-8")


def write_gas_catalog(products: list[dict], sellers: list[dict]) -> None:
    table = {p["sku"]: {"name": p["name"], "price": p["price"], "seller_id": p["seller_id"]} for p in products}
    names = {s["seller_id"]: s["name"] for s in sellers}
    GAS_CATALOG.write_text(
        "// GENERATED by scripts/build-seo-pages.py from data/products.json + data/sellers.json. Do not edit.\n"
        "// Paste into the Apps Script project as Catalog.gs whenever prices or sellers change.\n"
        f"var CATALOG = {json.dumps(table, ensure_ascii=False, indent=2)};\n\n"
        f"var SELLER_NAMES = {json.dumps(names, ensure_ascii=False, indent=2)};\n",
        encoding="utf-8",
    )


def main() -> None:
    products, sellers = load_catalog()
    p_dir = ROOT / "p"
    c_dir = ROOT / "categories"
    f_dir = ROOT / "fitment"
    for d in (p_dir, c_dir, f_dir):
        d.mkdir(parents=True, exist_ok=True)

    urls: list[str] = [f"{SITE}/"]
    for s in sellers:
        if s.get("status") != "active":
            continue
        out = ROOT / "partners" / s["slug"] / "index.html"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(partner_page(s, [p for p in products if p["seller_id"] == s["seller_id"]]), encoding="utf-8")
        urls.append(f"{SITE}/partners/{s['slug']}/")
    urls += [f"{SITE}/policies/{name}/" for name in POLICY_PAGES if (ROOT / "policies" / name / "index.html").exists()]
    slug_map: dict[str, str] = {}

    for p in products:
        slug = slugify(f"{p['sku']}-{p['name']}")
        slug_map[p["sku"]] = slug
        out_dir = p_dir / slug
        out_dir.mkdir(exist_ok=True)
        (out_dir / "index.html").write_text(product_page(p, slug), encoding="utf-8")
        urls.append(f"{SITE}/p/{slug}/")

    for cat_key in CATEGORY_SLUGS:
        slug = CATEGORY_SLUGS[cat_key]
        out = c_dir / slug / "index.html"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(category_page(cat_key, products), encoding="utf-8")
        urls.append(f"{SITE}/categories/{slug}/")

    for slug, label, needle in FITMENTS:
        out = f_dir / slug / "index.html"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(fitment_page(slug, label, needle, products), encoding="utf-8")
        urls.append(f"{SITE}/fitment/{slug}/")

    sitemap = ['<?xml version="1.0" encoding="UTF-8"?>',
               '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">']
    for u in urls:
        sitemap.append(f"  <url><loc>{u}</loc><changefreq>weekly</changefreq><priority>{'1.0' if u.endswith('.pk/') else '0.8'}</priority></url>")
    sitemap.append("</urlset>")
    (ROOT / "sitemap.xml").write_text("\n".join(sitemap) + "\n", encoding="utf-8")

    (ROOT / "data" / "product-slugs.json").write_text(json.dumps(slug_map, indent=2), encoding="utf-8")
    write_index_catalog(products, sellers)
    write_gas_catalog(products, sellers)
    print(f"Generated {len(products)} product pages, {len(CATEGORY_SLUGS)} categories, {len(FITMENTS)} fitment pages.")
    print(f"Sellers: {len(sellers)} · index.html catalog + google-apps-script/Catalog.gs updated")
    print(f"Sitemap URLs: {len(urls)}")


if __name__ == "__main__":
    main()