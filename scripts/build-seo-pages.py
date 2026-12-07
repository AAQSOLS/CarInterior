#!/usr/bin/env python3
"""Build everything derived from the catalogue.

Sources (edit these, never the generated files):
  data/products.json     products: frozen "id" (1001+), "status" ("active" publishes), real brands only
  data/sellers.json      shops (public fields only; phone and order contacts never live in the repo)
  data/categories.json   category slugs, names, titles, H1s and intros
  data/car-models.json   car models that get a /cars/ page and the words that match them in a product's car list
  js/config.js           delivery fee per shop and the free-delivery threshold (read only)

Writes, and only after every data check and build check has passed:
  p/, categories/, cars/, shops/  deleted and rebuilt on every run (the old fitment/ and partners/ are deleted)
  sitemap.xml                     indexable pages only, each with <lastmod> (dates kept in data/sitemap-lastmod.json)
  index.html                      only between the generated markers JSONLD, CARDS, SEOLINKS, FOOTERLINKS,
                                  CATALOG and SELLERS; the rest of the file is never touched
  404.html, policies/*/index.html only between the HEADER and FOOTER markers (the same menu and footer as every
                                  generated page); the rest of these hand-written pages is never touched
  google-apps-script/Catalog.gs   server-side price + seller table used by create_order
  data/product-slugs.json         SKU -> product URL slug, for reference

  python scripts/build-seo-pages.py           build, check, write
  python scripts/build-seo-pages.py --check   build and check in memory, write nothing
The script exits with code 1, and writes nothing, when the data or a build check fails.
"""
from __future__ import annotations

import argparse
import functools
import hashlib
import html as html_lib
import json
import os
import re
import shutil
import stat
import sys
import textwrap
from collections import Counter
from datetime import date
from pathlib import Path
from urllib.parse import quote, unquote, urljoin

ROOT = Path(__file__).resolve().parents[1]
DATA_DIR = ROOT / "data"
PRODUCTS = DATA_DIR / "products.json"
SELLERS = DATA_DIR / "sellers.json"
CATEGORIES = DATA_DIR / "categories.json"
CAR_MODELS = DATA_DIR / "car-models.json"
LASTMOD_STATE = DATA_DIR / "sitemap-lastmod.json"
SLUG_MAP = DATA_DIR / "product-slugs.json"
INDEX = ROOT / "index.html"
CONFIG_JS = ROOT / "js" / "config.js"
GAS_CATALOG = ROOT / "google-apps-script" / "Catalog.gs"
SITEMAP = ROOT / "sitemap.xml"
OPT = ROOT / "images-opt"  # built by scripts/optimize-images.py (run it first)
SITE = "https://www.carinterior.pk"
EMAIL = "info@carinterior.pk"
# Decision 7: both profiles are ours and active.
SOCIAL_PROFILES = ["https://www.instagram.com/carinterior.pk/", "https://www.facebook.com/carinterior.pk.official"]

OUTPUT_DIRS = ("p", "categories", "cars", "shops")  # rebuilt from scratch on every run
OLD_DIRS = ("fitment", "partners")                   # pre-S1 folders, replaced by cars/ and shops/
POLICY_PAGES = (("shipping", "Shipping & cash on delivery"), ("returns", "Returns"), ("privacy", "Privacy"))
# Hand-written pages that get the generated menu and footer between their HEADER and FOOTER markers.
ABOUT_PAGE = "about/index.html"  # who runs the site and how ordering works
# Hand-written buying guides: (folder under guides/, label for the footer). Add a guide here after writing its page.
GUIDE_PAGES = (
    ("led-vs-halogen-headlights", "LED vs halogen headlights"),
    ("how-to-choose-car-seat-covers-pakistan", "How to choose car seat covers"),
    ("5d-vs-7d-car-floor-mats-pakistan", "5D & TP floor mats guide"),
    ("car-seat-covers-price-pakistan", "Car seat covers price in Pakistan"),
    ("car-top-cover-price-pakistan", "Car top cover price in Pakistan"),
    ("led-headlights-price-pakistan", "LED headlight prices in Pakistan"),
)
HAND_PAGES = ("404.html", ABOUT_PAGE) + tuple(f"guides/{slug}/index.html" for slug, _label in GUIDE_PAGES) + tuple(f"policies/{slug}/index.html" for slug, _label in POLICY_PAGES)
HAND_REGIONS = ("HEADER", "FOOTER")

# Public seller fields that go into index.html. Order contacts live in the database, never in the repo.
SELLER_PUBLIC_FIELDS = ("seller_id", "name", "slug", "city", "area", "public_whatsapp")
# Product fields the home page script uses (window.CI_CATALOG). image_alt is optional (photoAlt() in index.html).
CATALOG_FIELDS = ("id", "sku", "name", "brand", "seller_id", "category", "socket", "price", "price_sedan", "tier",
                  "images", "specs", "cars", "seller", "seller_city", "seller_slug", "url", "image_alt", "car_slugs",
                  "fit")


def price_text(p: dict) -> str:
    """Price as shown to people. Poshish has two prices per set (owner, 2026-12-08): "price" is the
    hatchback (Alto) price and "price_sedan" the sedan price; both are shown, as on hasnainauto.com."""
    if p.get("price_sedan"):
        return f"{money(p['price'])} hatchback, {money(p['price_sedan'])} sedan"
    return money(p["price"])
# The home page's car finder shows a product for a chosen car when the shop's fitment note names that car
# (car_slugs) or says the item is universal. Bike items are never universal for cars.
UNIVERSAL_FIT_RE = re.compile(r"\buniversal\b|fits 98%", re.I)
# A shop's SKU ends up inside onclick="addToCart('...')" on the home page, where HTML escaping does not help (the
# browser decodes &#x27; back to ' before the script runs), so only plain letters, digits, '.', '_' and '-' are allowed.
SKU_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]{0,63}")

# Decision 12: only brands printed on the box. Every other label is "" so no brand appears in markup.
REAL_BRANDS = ("REGO Racing", "LENSO", "MOTHER", "KTM", "B Pro", "SH PRo")
FIRST_PRODUCT_ID = 1001
PRODUCT_STATUSES = ("active", "inactive")
SELLER_STATUSES = ("active", "paused", "inactive")
NOT_A_SOCKET = ("", "universal", "bike")  # "socket" values that are not a bulb socket

# Plan 3.3: when a page may be in Google. Below its rule a page stays up for visitors with noindex and is left out
# of the sitemap; with 0 products there is no page.
CATEGORY_INDEX_MIN_PRODUCTS = 1  # and an intro written or checked by a person ("intro_checked": true)
CAR_INDEX_MIN_PRODUCTS = 6
CAR_INDEX_MIN_CATEGORIES = 2
ROBOTS_INDEX = "index, follow, max-image-preview:large"
ROBOTS_NOINDEX = "noindex, follow"

# Decisions 2, 3 and 6. The markup must say what /policies/shipping/ and /policies/returns/ say.
HANDLING_DAYS = (1, 2)
TRANSIT_DAYS = (2, 5)
DISPATCH_DAYS = ("Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday")
DISPATCH_CUTOFF = "16:00:00+05:00"  # orders confirmed before 4 PM Pakistan time (no daylight saving)
RETURN_DAYS = 14
RIGHT_FIT_LINE = ("On the confirmation call, tell us your car. If the item does not fit it, "
                  "we exchange it and pay both courier legs.")
# The store-wide return policy (OnlineStore on the home page), as Google's return-policy docs define the values
# (read 27 Nov 2026): faulty items come back free (the shop pays the courier); after a change of mind the customer
# arranges and pays the courier, which is ReturnFeesCustomerResponsibility and needs no amount. (ReturnShippingFees
# would mean a return fee that we charge, and would then need customerRemorseReturnShippingFeesAmount.)
RETURN_POLICY = {
    "@type": "MerchantReturnPolicy",
    "applicableCountry": "PK",
    "returnPolicyCountry": "PK",
    "returnPolicyCategory": "https://schema.org/MerchantReturnFiniteReturnWindow",
    "merchantReturnDays": RETURN_DAYS,
    "returnMethod": "https://schema.org/ReturnByMail",
    "returnFees": "https://schema.org/ReturnFeesCustomerResponsibility",
    "itemDefectReturnFees": "https://schema.org/FreeReturn",
    "customerRemorseReturnFees": "https://schema.org/ReturnFeesCustomerResponsibility",
    "merchantReturnLink": f"{SITE}/policies/returns/",
}
# The policy on each product Offer holds only the properties Google reads there (merchant-listing docs). Google uses a
# product's own policy before the store-wide one, and a product policy has no faulty / change-of-mind split, so its
# returnFees states the change-of-mind case (the customer pays the courier). Free returns of faulty items are in the
# store-wide policy and on /policies/returns/.
OFFER_RETURN_POLICY = {k: RETURN_POLICY[k] for k in ("@type", "applicableCountry", "returnPolicyCategory",
                                                     "merchantReturnDays", "returnMethod", "returnFees")}

DAY_NAMES = ("Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday")

# Content no generated page may contain (audit C-01, C-06, S-06; plan 3.2; owner: no shop phone or Maps link yet).
# The SEO patterns are also reported (as warnings) for the hand-written part of index.html.
SEO_PATTERNS = (
    ("keyword list", re.compile(r"Search terms customers use", re.I)),
    ("keyword alt text", re.compile(r"Pakistan price CarInterior\.pk", re.I)),
    ("old /fitment/ URL", re.compile(r"/fitment/")),
    ("old /partners/ URL", re.compile(r"/partners/")),
    ("old -pakistan category slug", re.compile(r"/categories/[a-z0-9-]*-pakistan/")),
    ("meta keywords tag", re.compile(r"<meta\s+name=\"keywords\"", re.I)),
    # FAQPage and SearchAction schema are now intentionally used for rich results
)
PRIVACY_PATTERNS = (
    ("phone number", re.compile(r"(?<![\d.])(?:\+92|92|0)3\d{2}[\s-]?\d{7}(?!\d)")),
    ("Google Maps link", re.compile(r"google\.[a-z.]+/maps|maps\.google\.|goo\.gl/maps|maps\.app\.goo\.gl", re.I)),
)
FORBIDDEN = SEO_PATTERNS + PRIVACY_PATTERNS
INDEX_REGIONS = ("JSONLD", "CARDS", "SEOLINKS", "FOOTERLINKS", "CATALOG", "SELLERS")


class BuildError(Exception):
    """A problem in the data or the build. Nothing has been written when it is raised."""


# ---------------------------------------------------------------------------------------------------------------
# Small helpers

def esc(value) -> str:
    return html_lib.escape(str(value), quote=True)


def money(n: int) -> str:
    return f"Rs. {n:,}"


def price_range(items: list[dict]) -> str:
    lo, hi = min(p["price"] for p in items), max(p["price"] for p in items)
    return money(lo) if lo == hi else f"{money(lo)} – {money(hi)}"


def from_to(items: list[dict]) -> str:
    """'from Rs. 650 to Rs. 9,000', or 'for Rs. 3,500' when every price is the same."""
    lo, hi = min(p["price"] for p in items), max(p["price"] for p in items)
    return f"for {money(lo)}" if lo == hi else f"from {money(lo)} to {money(hi)}"


def plural(n: int, one: str, many: str) -> str:
    return f"{n} {one if n == 1 else many}"


def join_words(words: list[str]) -> str:
    words = list(words)
    if len(words) <= 1:
        return "".join(words)
    return ", ".join(words[:-1]) + " and " + words[-1]


def first_words(words: list[str], limit: int) -> str:
    """The first 'limit' names as a list: 'A, B and C', or 'A, B, C and more' when the list is longer."""
    words = list(words)
    if len(words) <= limit:
        return join_words(words)
    return ", ".join(words[:limit]) + " and more"


def capitalise(text: str) -> str:
    return text[:1].upper() + text[1:]


def in_sentence(name: str) -> str:
    """A category name for use inside a sentence: 'Projector headlights' -> 'projector headlights', while
    'LED headlights' keeps its capitals."""
    first = name.split(" ", 1)[0]
    return name if first.isupper() else name[:1].lower() + name[1:]


def slugify(name: str) -> str:
    """Lowercase English words joined by hyphens (plan 3.2). "Collector's" -> "collectors", "30,000W" -> "30000w"."""
    s = name.lower().replace("'", "").replace("’", "")
    s = re.sub(r"(?<=\d),(?=\d)", "", s)
    s = re.sub(r"[^a-z0-9]+", "-", s).strip("-")
    if len(s) > 72:  # keep URLs readable; cut at a word boundary
        s = s[:72]
        s = s[:s.rfind("-")] if "-" in s else s
    return s or "product"


def socket_of(p: dict) -> str:
    """The bulb socket, or "" when the field holds a label such as "Universal" or "Bike"."""
    return "" if p.get("socket", "").strip().lower() in NOT_A_SOCKET else p["socket"].strip()


def opt_url(img: str, variant: str, ext: str) -> str | None:
    """'images/x/y.jpg' -> '/images-opt/<variant>/x/y<ext>' if that file exists, else None."""
    p = img.lstrip("/")
    if not p.startswith("images/"):
        return None
    rel = Path(p[len("images/"):]).with_suffix(ext)
    url_path = "/".join(["images-opt", variant, *rel.parts])
    if not exact_file(url_path):
        return None
    return "/" + url_path


def image_src(img: str) -> str:
    """The ~1200px JPG (images-opt/og) for <img src> and markup, so the 2-3 MB originals are never what Google
    indexes (audit P-01). Falls back to the original when no optimised copy exists."""
    return opt_url(img, "og", ".jpg") or "/" + img.lstrip("/")


def abs_url(path: str) -> str:
    return SITE + quote(path)


@functools.lru_cache(maxsize=None)
def folder_entries(folder: Path) -> frozenset[str]:
    try:
        return frozenset(os.listdir(folder))
    except OSError:
        return frozenset()


def exact_file(rel: str) -> bool:
    """True when the repo file 'rel' ('images/x/y.jpg') exists with exactly this letter case in every folder and file
    name. Windows ignores case, but Cloudflare Pages and nginx do not, so 'Y.JPG' for 'y.jpg' would pass a plain
    exists() here and 404 on the live site."""
    folder = ROOT
    parts = [x for x in rel.replace("\\", "/").split("/") if x]
    if not parts or any(x in (".", "..") for x in parts):
        return False
    for part in parts:
        if part not in folder_entries(folder):
            return False
        folder = folder / part
    return folder.is_file()


def picture(img: str, variant: str, alt: str, width: int, height: int, loading: str = "lazy",
            priority: bool = False) -> str:
    """WebP via <picture> with the optimised JPG as fallback."""
    attrs = (f'src="{esc(quote(image_src(img)))}" alt="{esc(alt)}" width="{width}" height="{height}" '
             f'loading="{loading}" decoding="async"')
    if priority:
        attrs += ' fetchpriority="high"'
    tag = f"<img {attrs}>"
    webp = opt_url(img, variant, ".webp")
    if not webp:
        return tag
    # srcset splits on whitespace, so file names with spaces ("008 (1).webp") must be percent-encoded.
    return f'<picture><source srcset="{esc(quote(webp))}" type="image/webp">{tag}</picture>'


def photo_alt(p: dict, i: int) -> str:
    """Alt text says what the photo shows: the product name, or the per-photo note in "image_alt" when there is one."""
    notes = p.get("image_alt") or []
    if i < len(notes) and notes[i].strip():
        return notes[i].strip()
    return p["name"] if i == 0 else f"{p['name']}, photo {i + 1}"


def ld_script(obj: dict) -> str:
    """One JSON-LD block built with json.dumps (no HTML escaping inside JSON). '<' is written as \\u003c so no value
    can ever close the script tag."""
    text = json.dumps(obj, ensure_ascii=False, separators=(",", ":")).replace("<", "\\u003c")
    return f'<script type="application/ld+json">{text}</script>'


def breadcrumbs(crumbs: list[tuple[str, str]]) -> tuple[str, dict]:
    """The visible breadcrumb and its BreadcrumbList markup, from one list of (name, path). The last crumb is the
    page itself."""
    links = [f'<a href="{esc(path)}">{esc(name)}</a>' for name, path in crumbs[:-1]]
    links.append(f'<span aria-current="page">{esc(crumbs[-1][0])}</span>')
    items = []
    for i, (name, path) in enumerate(crumbs, 1):
        item = {"@type": "ListItem", "position": i, "name": name}
        if i < len(crumbs):
            item["item"] = SITE + path
        items.append(item)
    visible = f'<nav class="breadcrumb" aria-label="Breadcrumb">{" › ".join(links)}</nav>'
    return visible, {"@type": "BreadcrumbList", "itemListElement": items}


def delivery_rules() -> tuple[int, int]:
    """Delivery fee per shop and the per-shop free-delivery threshold, read from js/config.js so the pages say what
    the cart charges (contract 2: free when one shop's items total 3,000 or more, otherwise 250)."""
    text = CONFIG_JS.read_text(encoding="utf-8") if CONFIG_JS.exists() else ""

    def number(key: str, default: int) -> int:
        m = re.search(rf"\b{key}\s*:\s*(\d+)", text)
        return int(m.group(1)) if m else default

    return number("codDeliveryFee", 250), number("freeDeliveryFromPerSeller", 3000)


def whatsapp_number() -> str:
    """CarInterior.pk's public WhatsApp (whatsappE164 in js/config.js), digits only; empty when not set."""
    text = CONFIG_JS.read_text(encoding="utf-8") if CONFIG_JS.exists() else ""
    m = re.search(r'\bwhatsappE164\s*:\s*"(\d*)"', text)
    return m.group(1) if m else ""


def parse_hours(text: str) -> tuple[list[str], str, str]:
    """'Mon–Sun 10:00 AM – 8:00 PM' -> (['Monday', ... 'Sunday'], '10:00', '20:00'). Raises ValueError otherwise."""
    short = [d[:3] for d in DAY_NAMES]
    m = re.fullmatch(r"(\w{3})\s*[–-]\s*(\w{3})\s+(\d{1,2}):(\d{2})\s*(AM|PM)\s*[–-]\s*(\d{1,2}):(\d{2})\s*(AM|PM)",
                     text.strip())
    if not m or m.group(1) not in short or m.group(2) not in short:
        raise ValueError(text)
    a, b = short.index(m.group(1)), short.index(m.group(2))
    days = [DAY_NAMES[(a + k) % 7] for k in range((b - a) % 7 + 1)]

    def to24(h: str, mins: str, ampm: str) -> str:
        hour = int(h) % 12 + (12 if ampm == "PM" else 0)
        return f"{hour:02d}:{mins}"

    return days, to24(m.group(3), m.group(4), m.group(5)), to24(m.group(6), m.group(7), m.group(8))


def hours_text(days: list[str], opens: str, closes: str) -> str:
    """Readable opening hours built from the parsed values, so the page and the markup always agree."""
    def to12(t: str) -> str:
        h, mins = (int(x) for x in t.split(":"))
        return f"{(h % 12) or 12}:{mins:02d} {'PM' if h >= 12 else 'AM'}"

    span = "Every day" if len(days) == 7 else (days[0] if len(days) == 1 else f"{days[0]} to {days[-1]}")
    return f"{span}, {to12(opens)} to {to12(closes)}"


def split_address(address: str, city: str) -> tuple[str, str]:
    """'1st Floor, ..., Saddar, Rawalpindi 46000' -> ('1st Floor, ..., Saddar', '46000'). Raises ValueError when the
    address does not end with the shop's city (and an optional 5-digit postal code)."""
    m = re.fullmatch(rf"(.+?),\s*{re.escape(city)}(?:\s+(\d{{5}}))?", address.strip())
    if not m:
        raise ValueError(address)
    return m.group(1), m.group(2) or ""


# ---------------------------------------------------------------------------------------------------------------
# Loading and checking the data

def load_json(path: Path) -> list[dict]:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as e:
        raise BuildError(f"{path.relative_to(ROOT)}: {e}")
    if not isinstance(data, list):
        raise BuildError(f"{path.relative_to(ROOT)}: expected a JSON list")
    return data


SLUG_RE = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")


def check_data(products: list[dict], sellers: list[dict], categories: list[dict], cars: list[dict]) -> list[str]:
    errors: list[str] = []

    seller_ids = [s.get("seller_id") for s in sellers]
    if len(set(seller_ids)) != len(seller_ids):
        errors.append("sellers.json: duplicate seller_id")
    seller_slugs = [s.get("slug") for s in sellers]
    if len(set(seller_slugs)) != len(seller_slugs):
        errors.append("sellers.json: duplicate slug (two shops would write the same /shops/<slug>/ page)")
    for s in sellers:
        sid = s.get("seller_id", "?")
        for field in ("seller_id", "name", "slug", "city", "area", "status"):
            if not str(s.get(field, "")).strip():
                errors.append(f"sellers.json {sid}: '{field}' is missing")
        if s.get("slug") and not SLUG_RE.fullmatch(s["slug"]):
            errors.append(f"sellers.json {sid}: slug must be lowercase words joined by hyphens")
        if s.get("status") and s["status"] not in SELLER_STATUSES:
            errors.append(f"sellers.json {sid}: status must be one of {', '.join(SELLER_STATUSES)}")
        if s.get("consent_on_file"):
            # Shown on the shop page and in its markup, so they must parse (decision 10).
            try:
                split_address(s.get("address", ""), s.get("city", ""))
            except ValueError:
                errors.append(f"sellers.json {sid}: address must end with ', {s.get('city')}' and an optional "
                              "5-digit postal code")
            try:
                parse_hours(s.get("hours", ""))
            except ValueError:
                errors.append(f"sellers.json {sid}: hours must look like 'Mon–Sun 10:00 AM – 8:00 PM'")
        if not isinstance(s.get("services", []), list):
            errors.append(f"sellers.json {sid}: services must be a list")

    keys = [c.get("key") for c in categories]
    slugs = [c.get("slug") for c in categories]
    if len(set(keys)) != len(keys) or len(set(slugs)) != len(slugs):
        errors.append("categories.json: duplicate key or slug")
    for c in categories:
        ck = c.get("key", "?")
        for field in ("key", "slug", "name", "one", "many", "title", "h1"):
            if not str(c.get(field, "")).strip():
                errors.append(f"categories.json {ck}: '{field}' is missing")
        if c.get("slug") and (not SLUG_RE.fullmatch(c["slug"]) or "pakistan" in c["slug"]):
            errors.append(f"categories.json {ck}: slug must be lowercase words joined by hyphens, without 'pakistan'")
        if not isinstance(c.get("intro", []), list) or not all(isinstance(x, str) for x in c.get("intro", [])):
            errors.append(f"categories.json {ck}: intro must be a list of paragraphs")
        if not isinstance(c.get("intro_checked", False), bool):
            errors.append(f"categories.json {ck}: intro_checked must be true or false")

    car_slugs = [m.get("slug") for m in cars]
    if len(set(car_slugs)) != len(car_slugs):
        errors.append("car-models.json: duplicate slug")
    for m in cars:
        if not (m.get("slug") and SLUG_RE.fullmatch(m["slug"]) and m.get("make") and m.get("model")
                and m.get("match") and all(isinstance(t, str) and t.strip() for t in m["match"])):
            errors.append(f"car-models.json {m.get('slug', '?')}: needs slug, make, model and a non-empty 'match' list")

    by_seller = {s.get("seller_id") for s in sellers}
    by_category = set(keys)
    skus = [p.get("sku") for p in products]
    ids = [p.get("id") for p in products]
    if len(set(skus)) != len(skus):
        errors.append("products.json: duplicate sku")
    if len(set(map(str, ids))) != len(ids):
        errors.append("products.json: duplicate id")
    next_id = max([i for i in ids if isinstance(i, int)] + [FIRST_PRODUCT_ID - 1]) + 1
    for p in products:
        ref = p.get("sku", "?")
        if not isinstance(p.get("sku"), str) or not SKU_RE.fullmatch(p["sku"]):
            errors.append(f"{ref}: sku must be 1-64 letters, digits, '.', '_' or '-', starting with a letter or digit")
        if not isinstance(p.get("id"), int) or isinstance(p.get("id"), bool) or p["id"] < FIRST_PRODUCT_ID:
            errors.append(f"{ref}: needs a frozen integer 'id' of {FIRST_PRODUCT_ID} or more "
                          f"(next free: {next_id}); never change an id once published")
        if p.get("status") not in PRODUCT_STATUSES:
            errors.append(f"{ref}: status must be one of {', '.join(PRODUCT_STATUSES)}")
        if "seller" in p:
            errors.append(f"{ref}: remove 'seller' (the display name comes from sellers.json)")
        if p.get("seller_id") not in by_seller:
            errors.append(f"{ref}: unknown seller_id {p.get('seller_id')!r}")
        if p.get("category") not in by_category:
            errors.append(f"{ref}: category {p.get('category')!r} is not in categories.json")
        if not isinstance(p.get("price"), int) or isinstance(p.get("price"), bool) or p["price"] <= 0:
            errors.append(f"{ref}: price must be a positive whole number of rupees")
        if not str(p.get("name", "")).strip():
            errors.append(f"{ref}: name is missing")
        if p.get("brand", "") and p["brand"] not in REAL_BRANDS:
            errors.append(f"{ref}: brand {p['brand']!r} is not a real box brand (decision 12); use \"\" or add it "
                          "to REAL_BRANDS once the shop confirms it")
        if not p.get("images"):
            errors.append(f"{ref}: needs at least one image")
        for img in p.get("images", []):
            if not exact_file(img.lstrip("/")):
                errors.append(f"{ref}: image not found (the letter case must match too): {img}")
        if not isinstance(p.get("specs", []), list) or not isinstance(p.get("cars", ""), str):
            errors.append(f"{ref}: specs must be a list and cars a string")
        alts = p.get("image_alt", [])
        if not isinstance(alts, list) or len(alts) > len(p.get("images", [])):
            errors.append(f"{ref}: image_alt must be a list no longer than images")
    return errors


# ---------------------------------------------------------------------------------------------------------------
# The site model

class Site:
    """The catalogue with everything the templates need worked out once: live products, category, car and shop
    groupings, index flags and the delivery rule."""

    def __init__(self, products: list[dict], sellers: list[dict], categories: list[dict], cars: list[dict],
                 fee: int, free_from: int):
        self.fee = fee
        self.free_from = free_from
        self.year = date.today().year
        self.all_sellers = sellers
        self.policies = [(slug, label) for slug, label in POLICY_PAGES
                         if (ROOT / "policies" / slug / "index.html").is_file()]
        sellers_by_id = {s["seller_id"]: s for s in sellers}
        cat_by_key = {c["key"]: c for c in categories}
        cat_order = {c["key"]: i for i, c in enumerate(categories)}

        # Live = an active product from an active shop (audit A-01). Everything else gets no page.
        self.products = [p for p in products
                         if p["status"] == "active" and sellers_by_id[p["seller_id"]]["status"] == "active"]
        for p in self.products:
            shop = sellers_by_id[p["seller_id"]]
            p["seller"], p["seller_city"], p["seller_slug"] = shop["name"], shop["city"], shop["slug"]
            p["shop"] = shop
            p["cat"] = cat_by_key[p["category"]]
            p["slug"] = f"{slugify(p['name'])}-{p['id']}"
            p["url"] = f"/p/{p['slug']}/"
            p["car_slugs"] = []
        self.by_url = {p["url"]: p for p in self.products}

        def by_category_then_price(p: dict) -> tuple:
            return cat_order[p["category"]], p["price"], p["id"]

        self.categories = []
        for c in categories:
            c["items"] = sorted((p for p in self.products if p["category"] == c["key"]),
                                key=lambda p: (p["price"], p["id"]))
            c["url"] = f"/categories/{c['slug']}/"
            c["intro"] = [x.strip() for x in c.get("intro", []) if x.strip()]
            # Plan 3.3 (decision 1): an AI draft counts only after the owner has read it and set intro_checked.
            c["index"] = (len(c["items"]) >= CATEGORY_INDEX_MIN_PRODUCTS and bool(c["intro"])
                          and c.get("intro_checked") is True)
            if c["items"]:
                self.categories.append(c)

        # Car pages match the car list and the name with whole words, so "City" never matches "capacity" (G-02).
        self.cars = []
        for m in cars:
            patterns = [re.compile(rf"\b{re.escape(t.strip())}\b", re.I) for t in m["match"]]
            m["name"] = f"{m['make']} {m['model']}"
            m["url"] = f"/cars/{m['slug']}/"
            m["items"] = []
            for p in self.products:
                text = f"{p.get('cars', '')} {p['name']}"
                if any(rx.search(text) for rx in patterns):
                    m["items"].append(p)
                    p["car_slugs"].append(m["slug"])
            m["items"].sort(key=by_category_then_price)
            m["cats"] = [c for c in self.categories if any(p["category"] == c["key"] for p in m["items"])]
            m["index"] = len(m["items"]) >= CAR_INDEX_MIN_PRODUCTS and len(m["cats"]) >= CAR_INDEX_MIN_CATEGORIES
            if m["items"]:
                self.cars.append(m)
        self.car_by_slug = {m["slug"]: m for m in self.cars}
        for p in self.products:
            p["car_slugs"] = [s for s in p["car_slugs"] if s in self.car_by_slug]
            universal = bool(UNIVERSAL_FIT_RE.search(p.get("cars", ""))) and p["category"] != "motorcycle_leds"
            p["fit"] = "listed" if p["car_slugs"] else ("universal" if universal else "other")
            if p["car_slugs"] and universal:
                p["fit"] = "universal"

        # Shop pages: active shops are indexed when they have a live listing; paused shops keep a noindex page.
        self.shops = []
        for s in sellers:
            if s["status"] not in ("active", "paused"):
                continue
            s["url"] = f"/shops/{s['slug']}/"
            s["items"] = sorted((p for p in self.products if p["seller_id"] == s["seller_id"]),
                                key=by_category_then_price)
            s["cats"] = [c for c in self.categories if any(p["category"] == c["key"] for p in s["items"])]
            s["index"] = s["status"] == "active" and bool(s["items"])
            self.shops.append(s)
        self.active_sellers = [s for s in sellers if s["status"] == "active"]

    # Delivery wording and markup, all from the one rule in js/config.js.
    def is_free(self, amount: int) -> bool:
        """The cart's rule (deliveryFeeFor() in index.html, OrderService.DeliveryFeeFor in the API) for one shop's
        items: free when the fee is 0, or when the threshold is above 0 and the items reach it. A threshold of 0 means
        delivery is never free."""
        return self.fee <= 0 or (self.free_from > 0 and amount >= self.free_from)

    def fee_for(self, amount: int) -> int:
        return 0 if self.is_free(amount) else self.fee

    def delivery_long(self, price: int) -> str:
        if self.is_free(price):
            return "Free delivery"
        if self.free_from > 0:
            return (f"{money(self.fee)} delivery, free when your items from this shop total {money(self.free_from)} "
                    "or more")
        return f"{money(self.fee)} delivery per shop"

    def delivery_fee_rule(self) -> str:
        """The rule in words, as deliveryRuleText() in index.html says it."""
        if self.fee <= 0:
            return "Delivery is free."
        if self.free_from <= 0:
            return f"Delivery is {money(self.fee)} per shop."
        return (f"Delivery is free when your items from one shop total {money(self.free_from)} or more, "
                f"otherwise {money(self.fee)} per shop.")

    def delivery_rule(self) -> str:
        return f"Cash on delivery across Pakistan. {self.delivery_fee_rule()}"

    def delivery_short(self) -> str:
        """The rule for meta descriptions: 'Rs. 250 delivery per shop, free from Rs. 3,000'."""
        if self.fee <= 0:
            return "free delivery"
        if self.free_from <= 0:
            return f"{money(self.fee)} delivery per shop"
        return f"{money(self.fee)} delivery per shop, free from {money(self.free_from)}"

    def shipping_details(self, price: int) -> dict:
        """Offer.shippingDetails for one item (contract 8): free from the threshold, else the per-shop fee."""
        return {
            "@type": "OfferShippingDetails",
            "shippingRate": {"@type": "MonetaryAmount", "value": self.fee_for(price), "currency": "PKR"},
            "shippingDestination": {"@type": "DefinedRegion", "addressCountry": "PK"},
            "deliveryTime": {
                "@type": "ShippingDeliveryTime",
                "handlingTime": {"@type": "QuantitativeValue", "minValue": HANDLING_DAYS[0],
                                 "maxValue": HANDLING_DAYS[1], "unitCode": "DAY"},
                "transitTime": {"@type": "QuantitativeValue", "minValue": TRANSIT_DAYS[0],
                                "maxValue": TRANSIT_DAYS[1], "unitCode": "DAY"},
            },
        }

    def shipping_service(self) -> dict:
        """The store-wide OnlineStore.hasShippingService (Google's shipping-policy docs, read 27 Nov 2026): the same
        rule as the cart, as order-value bands. Each shop sends its own parcel, so a band is one shop's items; for one
        item, or a cart from one shop, that is the order value. Prices are whole rupees, so the paid band ends one
        rupee below the threshold."""
        def days(lo: int, hi: int) -> dict:
            return {"@type": "QuantitativeValue", "minValue": lo, "maxValue": hi, "unitCode": "DAY"}

        def band(rate: int, low: int | None = None, high: int | None = None) -> dict:
            cond = {"@type": "ShippingConditions", "shippingDestination": {"@type": "DefinedRegion",
                                                                          "addressCountry": "PK"}}
            if low is not None or high is not None:
                value = {"@type": "MonetaryAmount", "currency": "PKR"}
                value.update({k: v for k, v in (("minValue", low), ("maxValue", high)) if v is not None})
                cond["orderValue"] = value
            cond["shippingRate"] = {"@type": "MonetaryAmount", "value": rate, "currency": "PKR"}
            cond["transitTime"] = {"@type": "ServicePeriod", "duration": days(*TRANSIT_DAYS)}
            return cond

        if self.fee <= 0:
            conditions = [band(0)]
        elif self.free_from <= 0:
            conditions = [band(self.fee)]
        else:
            conditions = [band(self.fee, 0, self.free_from - 1), band(0, self.free_from)]
        return {
            "@type": "ShippingService",
            "name": "Courier delivery across Pakistan",
            "description": f"Each shop sends its own parcel. {self.delivery_fee_rule()}",
            "fulfillmentType": "https://schema.org/FulfillmentTypeDelivery",
            "handlingTime": {
                "@type": "ServicePeriod",
                "businessDays": [f"https://schema.org/{d}" for d in DISPATCH_DAYS],
                "cutoffTime": DISPATCH_CUTOFF,
                "duration": days(*HANDLING_DAYS),
            },
            "shippingConditions": conditions,
        }

    def has_policy(self, slug: str) -> bool:
        return any(s == slug for s, _ in self.policies)


# ---------------------------------------------------------------------------------------------------------------
# Page templates

def header_html() -> str:
    return """  <header class="seo-header">
    <div class="wrap">
      <a class="brand" href="/">CarInterior<span>.pk</span></a>
      <nav class="seo-nav" aria-label="Main menu">
        <a href="/">Home</a>
        <a href="/categories/">Categories</a>
        <a href="/cars/">Cars</a>
        <a href="/shops/">Shops</a>
      </nav>
    </div>
  </header>"""


def footer_html(site: Site) -> str:
    cats = " · ".join(f'<a href="{c["url"]}">{esc(c["name"])}</a>' for c in site.categories)
    cars = " · ".join(f'<a href="{m["url"]}">{esc(m["name"])}</a>' for m in site.cars)
    help_links = [f'<a href="/policies/{slug}/">{esc(label)}</a>' for slug, label in site.policies]
    if (ROOT / ABOUT_PAGE).is_file():
        help_links.insert(0, '<a href="/about/">About</a>')
    guide_links = [f'<a href="/guides/{slug}/">{esc(label)}</a>' for slug, label in GUIDE_PAGES
                   if (ROOT / "guides" / slug / "index.html").is_file()]
    guides_line = ("\n      <p><strong>Guides:</strong> " + " · ".join(guide_links) + "</p>") if guide_links else ""
    help_links.append(f'<a href="mailto:{EMAIL}">{EMAIL}</a>')
    return f"""  <footer class="seo-footer">
    <div class="wrap">
      <p><strong>Categories:</strong> {cats}</p>
      <p><strong>Cars:</strong> {cars}</p>
      <p><strong>Help:</strong> {" · ".join(help_links)}</p>{guides_line}
      <p>© {site.year} CarInterior.pk · Cash on delivery across Pakistan</p>
    </div>
  </footer>"""


def policy_line(site: Site) -> str:
    """One line of the buying promises with links to the policies (decisions 2, 3, 4 and 6)."""
    parts = []
    dispatch = f"Cash on delivery, dispatch in {HANDLING_DAYS[0]}–{HANDLING_DAYS[1]} business days"
    parts.append(f'<a href="/policies/shipping/">{dispatch}</a>' if site.has_policy("shipping") else dispatch)
    returns = f"{RETURN_DAYS}-day returns"
    parts.append(f'<a href="/policies/returns/">{returns}</a>' if site.has_policy("returns") else returns)
    parts.append("Right fit or free exchange")
    return f'<p class="policy-line">{" · ".join(parts)}</p>'


TITLE_MAX = 65  # Google shows about 60 characters of a title; longer ones are cut off with "..."
DESC_MAX = 160  # and about 155-160 characters of a meta description


def product_title(name: str) -> str:
    """The shortest-loss product title that fits TITLE_MAX: drop the site name, then the "(...)" part of the name."""
    short = re.sub(r"\s*\([^)]*\)", "", name).strip(" –-")
    for t in (f"{name} Price in Pakistan | CarInterior.pk", f"{name} Price in Pakistan",
              f"{short} Price in Pakistan | CarInterior.pk", f"{short} Price in Pakistan",
              f"{name} | CarInterior.pk", f"{short} | CarInterior.pk", name, short):
        if len(t) <= TITLE_MAX:
            return t
    return short[:TITLE_MAX].rsplit(" ", 1)[0]


def fit_title(title: str) -> str:
    """Drop the " | CarInterior.pk" ending from a title that is too long with it."""
    end = " | CarInterior.pk"
    if len(title) > TITLE_MAX and title.endswith(end):
        return title[: -len(end)]
    return title


def fit_desc(desc: str) -> str:
    """Cut a meta description to DESC_MAX: at the last full sentence if that keeps 100+ characters, else at a word."""
    if len(desc) <= DESC_MAX:
        return desc
    cut = desc[:DESC_MAX]
    end = max(cut.rfind(". "), cut.rfind(".") if cut.endswith(".") else -1)
    if end >= 100:
        return cut[: end + 1]
    return cut[: DESC_MAX - 1].rsplit(" ", 1)[0].rstrip(",;:–- ") + "…"


def page_shell(site: Site, *, path: str, kind: str, title: str, desc: str, body: str, index: bool,
               og_type: str = "website", og_image: str = "", schema: list[dict] | None = None,
               head_meta: str = "", track: str = "") -> dict:
    """The whole page. head_meta goes with the other meta tags; track runs after js/tracking.js has loaded."""
    canonical = SITE + path
    robots = ROBOTS_INDEX if index else ROBOTS_NOINDEX
    title, desc = fit_title(title), fit_desc(desc)
    if og_image:
        og = (f'\n  <meta property="og:image" content="{esc(og_image)}">'
              '\n  <meta name="twitter:card" content="summary_large_image">')
    else:
        og = '\n  <meta name="twitter:card" content="summary">'
    # All of a page's markup in one block, so a single @context covers every node.
    ld = f"\n  {ld_script({'@context': 'https://schema.org', '@graph': schema})}" if schema else ""
    html = f"""<!DOCTYPE html>
<html lang="en-PK">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <title>{esc(title)}</title>
  <meta name="description" content="{esc(desc)}">
  <meta name="robots" content="{robots}">
  <link rel="canonical" href="{canonical}">
  <meta property="og:type" content="{og_type}">
  <meta property="og:url" content="{canonical}">
  <meta property="og:title" content="{esc(title)}">
  <meta property="og:description" content="{esc(desc)}">
  <meta property="og:site_name" content="CarInterior.pk">
  <meta property="og:locale" content="en_PK">{og}{head_meta}
  <link rel="stylesheet" href="/css/seo-pages.css">
  <link rel="icon" href="/favicon.ico" sizes="any">
  <link rel="icon" href="/assets/favicon-48.png" type="image/png" sizes="48x48">
  <link rel="icon" href="/assets/favicon-96.png" type="image/png" sizes="96x96">
  <link rel="icon" href="/assets/icon-192.png" type="image/png" sizes="192x192">
  <link rel="apple-touch-icon" href="/assets/apple-touch-icon.png" sizes="180x180">
  <link rel="manifest" href="/site.webmanifest">
  <script src="/js/config.js"></script>
  <script src="/js/tracking.js"></script>{track}{ld}
</head>
<body>
{header_html()}
  <main class="wrap">
{body.strip(chr(10))}
  </main>
{footer_html(site)}
</body>
</html>
"""
    return {"path": path, "kind": kind, "html": html, "index": index, "title": title, "desc": desc}


def grid_card(p: dict, eager: bool = False) -> str:
    return f"""
      <article class="card">
        <a href="{p['url']}">{picture(p['images'][0], "thumb", photo_alt(p, 0), 320, 320, "eager" if eager else "lazy")}</a>
        <h3><a href="{p['url']}">{esc(p['name'])}</a></h3>
        <p>{money(p['price'])}</p>
      </article>"""


def link_list(links: list[tuple[str, str, str]]) -> str:
    """A row of links, each followed by a short note such as a product count: [(url, text, note), ...]."""
    items = "".join(f'<li><a href="{esc(url)}">{esc(text)}</a>{esc(note)}</li>' for url, text, note in links)
    return f'<ul class="link-list">{items}</ul>'


def related_products(site: Site, p: dict, limit: int = 4) -> list[dict]:
    """Same category first (closest price), then products for the same cars, then the rest. Always the same result
    for the same data."""
    others = [q for q in site.products if q is not p]

    def closeness(q: dict) -> tuple:
        return abs(q["price"] - p["price"]), q["id"]

    same_cat = sorted((q for q in others if q["category"] == p["category"]), key=closeness)
    same_car = sorted((q for q in others if q["category"] != p["category"] and set(q["car_slugs"]) & set(p["car_slugs"])),
                      key=closeness)
    rest = sorted((q for q in others if q not in same_cat and q not in same_car), key=closeness)
    return (same_cat + same_car + rest)[:limit]


def product_meta_description(site: Site, p: dict) -> str:
    models = [site.car_by_slug[s]["model"] for s in p["car_slugs"]]
    if models:
        fit = f" Listed for {first_words(models, 4)}."
    elif socket_of(p):
        fit = f" {socket_of(p)} socket."
    else:
        fit = ""
    if site.is_free(p["price"]):
        buy = f"{price_text(p)} with free delivery and cash on delivery across Pakistan."
    elif site.free_from > 0:
        buy = (f"{money(p['price'])}, cash on delivery across Pakistan, {money(site.fee)} delivery "
               f"(free from {money(site.free_from)} per shop).")
    else:
        buy = f"{money(p['price'])}, cash on delivery across Pakistan, {money(site.fee)} delivery per shop."
    return f"{p['name']}: {buy}{fit}"


def product_summary(p: dict) -> str:
    """Product description for markup, built only from what the page shows (name, category, socket, specs)."""
    socket = socket_of(p)
    kind = capitalise(p["cat"]["one"]) + (f" for the {socket} socket." if socket else ".")
    specs = "; ".join(s.strip() for s in p.get("specs", []) if s.strip())
    return " ".join(x for x in (f"{p['name']}.", kind, f"{specs}." if specs else "") if x)


def product_page(site: Site, p: dict) -> dict:
    cat, shop = p["cat"], p["shop"]
    canonical = SITE + p["url"]
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), (cat["name"], cat["url"]), (p["name"], p["url"])])
    title = product_title(p["name"])
    desc = product_meta_description(site, p)
    images = [abs_url(image_src(img)) for img in p["images"]]

    brand_name = p["brand"] if p.get("brand") else "CarInterior.pk"
    product = {
        "@type": "Product",
        "@id": canonical + "#product",
        "name": p["name"],
        "sku": str(p["id"]),
        "mpn": p["sku"],
        "brand": {"@type": "Brand", "name": brand_name},
        "image": images,
        "description": product_summary(p),
        "category": cat["name"],
        "offers": {
            "@type": "Offer",
            "url": canonical,
            "sku": p["sku"],
            "priceCurrency": "PKR",
            "price": p["price"],
            "availability": "https://schema.org/InStock",
            "itemCondition": "https://schema.org/NewCondition",
            "seller": {"@type": "Organization", "@id": SITE + shop["url"] + "#store", "name": shop["name"],
                       "url": SITE + shop["url"]},
            "shippingDetails": site.shipping_details(p["price"]),
            "hasMerchantReturnPolicy": OFFER_RETURN_POLICY,
        },
    }

    specs = [esc(s) for s in p.get("specs", []) if s.strip()]
    # Facts table. "spec_table" in data/products.json is optional: {"Colour temperature": "6000K", ...}, filled only
    # with figures the shop has confirmed (they are printed as given).
    rows = [("Type", cat["name"])]
    if socket_of(p):
        rows.append(("Socket", socket_of(p)))
    if p.get("brand"):
        rows.append(("Brand", p["brand"]))
    rows += [(str(k), str(v)) for k, v in (p.get("spec_table") or {}).items() if str(v).strip()]
    rows += [("Sold and delivered by", f"{shop['name']}, {shop['city']}"),
             ("Item no.", f"{p['id']} (shop code {p['sku']})")]
    spec_table = ('<table class="price-list spec-table">'
                  + "".join(f'<tr><th scope="row">{esc(k)}</th><td>{esc(v)}</td></tr>' for k, v in rows) + "</table>")

    car_links = " · ".join(f'<a href="{site.car_by_slug[s]["url"]}">{esc(site.car_by_slug[s]["name"])}</a>'
                           for s in p["car_slugs"])
    fitment = f"<p><strong>Shop's fitment note:</strong> {esc(p.get('cars', '').strip() or 'not given')}</p>"
    if car_links:
        fitment += f"\n      <p>Car pages: {car_links}</p>"
    fitment += f"\n      <p>{RIGHT_FIT_LINE}</p>"

    more_photos = ""
    if len(p["images"]) > 1:
        cards = "".join(f"""
        <div class="card">{picture(img, "thumb", photo_alt(p, i), 320, 320)}</div>"""
                        for i, img in enumerate(p["images"]) if i > 0)
        more_photos = f"""
      <h2>More photos</h2>
      <div class="grid">{cards}
      </div>"""

    related = related_products(site, p)
    related_html = ""
    if related:
        related_title = (f"More {in_sentence(cat['name'])}"
                         if all(q["category"] == p["category"] for q in related) else "Related products")
        related_html = f"""
      <h2>{esc(related_title)}</h2>
      <div class="grid">{"".join(grid_card(q) for q in related)}
      </div>"""

    add_url = f"/?add={quote(p['sku'])}"
    wa = whatsapp_number()
    if wa:
        ask = f"Assalam o Alaikum, I have a question about {p['name']} (item no. {p['id']})."
        # No number in the page (owner rule above): js/tracking.js builds the wa.me link from js/config.js on click.
        ask_link = (f'<a class="btn-secondary" href="/?sku={quote(p["sku"])}#catalogSection" '
                    f'data-wa-order data-wa-text="{esc(ask)}" data-product="{esc(p["name"])}" '
                    f'data-sku="{esc(p["sku"])}" data-price="{p["price"]}">Ask on WhatsApp</a>')
    else:
        subject = quote(f"Question about item {p['id']} ({p['sku']})")
        ask_link = f'<a class="btn-secondary" href="mailto:{EMAIL}?subject={subject}">Email support</a>'

    body = f"""
    {crumb_html}
    <article>
      <h1>{esc(p['name'])}</h1>
      <p class="lead">{price_text(p)} · Cash on delivery · {esc(site.delivery_long(p['price']))}</p>
      <p class="sold-by">Sold &amp; delivered by <a href="{shop['url']}">{esc(shop['name'])}</a>, {esc(shop['city'])}</p>
      <figure class="hero-img">{picture(p['images'][0], "full", photo_alt(p, 0), 800, 800, "eager", priority=True)}</figure>
      <div class="cta-row">
        <a class="btn-primary" href="{add_url}">Add to cart</a>
        {ask_link}
      </div>
      {policy_line(site)}
      <h2>Specifications</h2>
      <ul class="specs">{"".join(f"<li>{s}</li>" for s in specs)}</ul>
      {spec_table}
      <h2>Fitment</h2>
      {fitment}{more_photos}{related_html}
      <p>Questions about this item? Email <a href="mailto:{EMAIL}">{EMAIL}</a> and quote item no. {p['id']}.</p>
    </article>
    <div class="buy-bar">
      <span>{money(p['price'])}</span>
      <a class="btn-primary" href="{add_url}">Add to cart</a>
    </div>
"""
    # Meta Pixel ViewContent (tracking.js starts the Pixel only when js/config.js has metaPixelId).
    view = json.dumps({"content_name": p["name"], "content_ids": [p["sku"]], "content_type": "product",
                       "value": p["price"], "currency": "PKR"}, ensure_ascii=False).replace("<", "\\u003c")
    # Preload the hero WebP image to maximize LCP performance on product pages.
    hero_webp = opt_url(p["images"][0], "full", ".webp")
    preload_tag = (f'\n  <link rel="preload" as="image" href="{esc(quote(hero_webp))}" type="image/webp" fetchpriority="high">'
                   if hero_webp else "")
    head_meta = (preload_tag
                 + f'\n  <meta property="product:price:amount" content="{p["price"]}">'
                 '\n  <meta property="product:price:currency" content="PKR">')
    track = ('\n  <script>window.CarInteriorTracking && CarInteriorTracking.metaTrack("ViewContent", '
             + view + ");</script>")
    return page_shell(site, path=p["url"], kind="product", title=title, desc=desc, body=body, index=True,
                      og_type="product", og_image=images[0], schema=[crumb_ld, product], head_meta=head_meta,
                      track=track)


def collection_ld(path: str, name: str, desc: str) -> dict:
    return {"@type": "CollectionPage", "@id": SITE + path, "url": SITE + path, "name": name, "description": desc,
            "isPartOf": {"@id": f"{SITE}/#website"}}


def itemlist_ld(items: list[dict]) -> dict:
    """Build an ItemList schema node for product listings on category and car pages."""
    return {
        "@type": "ItemList",
        "numberOfItems": len(items),
        "itemListElement": [
            {"@type": "ListItem", "position": i + 1, "url": SITE + p["url"], "name": p["name"]}
            for i, p in enumerate(items)
        ],
    }


def faq_ld(faqs: list[dict]) -> dict:
    """Build a FAQPage schema node from a list of {q, a} dicts."""
    return {
        "@type": "FAQPage",
        "mainEntity": [
            {"@type": "Question", "name": item["q"],
             "acceptedAnswer": {"@type": "Answer", "text": item["a"]}}
            for item in faqs
        ],
    }


def faq_html(faqs: list[dict]) -> str:
    """Render FAQ items as HTML (details/summary accordion for accessibility)."""
    items = "".join(
        f'<details class="faq-item"><summary class="faq-q">{esc(item["q"])}</summary>'
        f'<p class="faq-a">{esc(item["a"])}</p></details>'
        for item in faqs
    )
    return f'<section class="faq-section" aria-label="Frequently asked questions">\n    <h2>Frequently Asked Questions</h2>\n    {items}\n    </section>'


def category_page(site: Site, c: dict) -> dict:
    items = c["items"]
    shops = {p["seller_id"] for p in items}
    count = plural(len(items), c["one"], c["many"])
    shop_count = plural(len(shops), "Pakistani shop", "Pakistani shops")
    title = f"{c['title']} | CarInterior.pk"
    desc = f"{count} {from_to(items)} from {shop_count}. Cash on delivery across Pakistan; {site.delivery_short()}."
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Categories", "/categories/"), (c["name"], c["url"])])
    cards = "".join(grid_card(p, eager=i < 4) for i, p in enumerate(items))

    intro = ""
    if c["intro"]:
        paras = "\n    ".join(f"<p>{esc(x)}</p>" for x in c["intro"])
        intro = f"""
    <h2>How to choose {esc(c['many'])}</h2>
    {paras}"""

    car_counts = [(m, sum(1 for p in m["items"] if p["category"] == c["key"])) for m in site.cars]
    car_links = [(m["url"], m["name"], f" ({n})") for m, n in car_counts if n]
    shop_by_car = ""
    if car_links:
        shop_by_car = f"""
    <h2>Shop by car</h2>
    {link_list(car_links)}"""
    siblings = [(o["url"], o["name"], f" ({len(o['items'])})") for o in site.categories if o is not c]

    # Optional buying guide link and FAQ section from categories.json
    guide = c.get("guide")
    guide_html = (f'\n    <p class="policy-line"><strong>Buying guide:</strong> '
                  f'<a href="{esc(guide["url"])}">{esc(guide["label"])}</a></p>'
                  if guide and (ROOT / guide["url"].lstrip("/") / "index.html").is_file() else "")
    faqs = c.get("faq", [])
    faq_section = f"\n    {faq_html(faqs)}" if faqs else ""

    body = f"""
    {crumb_html}
    <h1>{esc(c['h1'])}</h1>
    <p class="lead">{esc(capitalise(count))} {from_to(items)}, from {shop_count}. {esc(site.delivery_rule())}</p>
    <div class="grid">{cards}
    </div>{intro}{guide_html}{shop_by_car}
    <h2>Other categories</h2>
    {link_list(siblings)}
    {policy_line(site)}{faq_section}
"""
    og = abs_url(image_src(items[0]["images"][0]))
    schema_nodes = [crumb_ld, collection_ld(c["url"], c["h1"], desc), itemlist_ld(items)]
    if faqs:
        schema_nodes.append(faq_ld(faqs))
    return page_shell(site, path=c["url"], kind="category", title=title, desc=desc, body=body, index=c["index"],
                      og_image=og, schema=schema_nodes)


def car_page(site: Site, m: dict) -> dict:
    items = m["items"]
    cat_names = [in_sentence(c["name"]) for c in m["cats"]]
    count = plural(len(items), "product", "products")
    title = f"{m['name']} Accessories & LED Lights in Pakistan | CarInterior.pk"
    desc = (f"Shop {m['name']} accessories in Pakistan: seat covers, 5D & TP floor mats, LED headlights, "
            f"top covers and window curtains {from_to(items)}. Cash on delivery across Pakistan.")
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Cars", "/cars/"), (m["name"], m["url"])])
    rows = "".join(
        f'\n        <tr><td><a href="{p["url"]}">{esc(p["name"])}</a></td>'
        f'<td><a href="{p["cat"]["url"]}">{esc(p["cat"]["name"])}</a></td><td class="num">{money(p["price"])}</td></tr>'
        for p in items)
    others = [(o["url"], o["name"], f" ({len(o['items'])})") for o in site.cars if o is not m]
    body = f"""
    {crumb_html}
    <h1>{esc(m['name'])} Accessories, Seat Covers &amp; LED Lights in Pakistan</h1>
    <p class="lead">{count} listed for the {esc(m['name'])} {from_to(items)}, in {plural(len(m['cats']), 'category', 'categories')}: {esc(join_words(cat_names))}. Cash on delivery across Pakistan.</p>
    <p>Every product here names the {esc(m['model'])} in the shop's fitment note. {RIGHT_FIT_LINE}</p>
    <h2>{esc(m['name'])} accessories price list</h2>
    <table class="price-list">
      <thead><tr><th>Product</th><th>Category</th><th class="num">Price</th></tr></thead>
      <tbody>{rows}
      </tbody>
    </table>
    <h2>Other car models</h2>
    {link_list(others)}
    {policy_line(site)}
"""
    og = abs_url(image_src(items[0]["images"][0]))
    return page_shell(site, path=m["url"], kind="car", title=title, desc=desc, body=body, index=m["index"],
                      og_image=og, schema=[crumb_ld, collection_ld(m["url"], f"{m['name']} accessories", desc),
                                           itemlist_ld(items)])


def shop_page(site: Site, s: dict) -> dict:
    items = s["items"]
    name = s["name"]
    consent = bool(s.get("consent_on_file"))
    locality = s["area"].split(",")[-1].strip()  # "Azhar Shaheed Auto Market, Saddar" -> "Saddar"
    title = f"{name} – {locality}, {s['city']} | CarInterior.pk"
    services = [x.strip() for x in s.get("services", []) if x.strip()]
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Shops", "/shops/"), (name, s["url"])])

    if items:
        desc = (f"{name}: Premier auto decoration shop in {locality}, {s['city']}. Offering {plural(len(items), 'car accessory', 'car accessories')} on "
                f"CarInterior.pk {from_to(items)} with walk-in fitting and nationwide COD."
                + (f" Services: {join_words([in_sentence(x) for x in services])}." if services else ""))
        lead = (f"Looking for auto decoration shops in Saddar Rawalpindi? {plural(len(items), 'product', 'products')} on CarInterior.pk {'is' if len(items) == 1 else 'are'} "
                f"sold and delivered by {esc(name)}, {esc(s['city'])}. Visit our shop in Azhar Shaheed Auto Market, Saddar Rawalpindi for walk-in installation, or order online for cash on delivery across Pakistan.")
    else:
        desc = f"{name} in {locality}, {s['city']} is not taking orders on CarInterior.pk at the moment."
        lead = f"{esc(name)} is not taking orders on CarInterior.pk at the moment."

    visit = [f"<li><strong>Area:</strong> {esc(s['area'])}, {esc(s['city'])}</li>"]
    schema: list[dict] = [crumb_ld]
    if consent:
        # Decision 10: the shop agreed in writing to show its address and hours. Phone and Maps link wait for the
        # owner's confirmation, so neither is shown nor marked up; no sameAs and no parentOrganization either.
        street, postal = split_address(s["address"], s["city"])
        days, opens, closes = parse_hours(s["hours"])
        visit = [f"<li><strong>Address:</strong> {esc(s['address'])}</li>",
                 f"<li><strong>Opening hours:</strong> {esc(hours_text(days, opens, closes))}</li>"]
        if s.get("facebook_url"):
            visit.append(f'<li><strong>Facebook:</strong> <a href="{esc(s["facebook_url"])}" rel="noopener" '
                         f'target="_blank">{esc(name)}</a></li>')
        address = {"@type": "PostalAddress", "streetAddress": street, "addressLocality": s["city"],
                   "addressRegion": s.get("region", ""), "postalCode": postal, "addressCountry": "PK"}
        store = {
            "@type": "AutoPartsStore",
            "@id": SITE + s["url"] + "#store",
            "name": name,
            "url": SITE + s["url"],
            "address": {k: v for k, v in address.items() if v},
            "openingHoursSpecification": [{"@type": "OpeningHoursSpecification", "dayOfWeek": days,
                                           "opens": opens, "closes": closes}],
            "areaServed": [
                {"@type": "Country", "name": "Pakistan"},
                {"@type": "City", "name": s["city"]},
                {"@type": "City", "name": "Islamabad"},
                {"@type": "City", "name": "Lahore"},
                {"@type": "City", "name": "Karachi"},
                {"@type": "City", "name": "Faisalabad"},
                {"@type": "City", "name": "Multan"},
                {"@type": "City", "name": "Peshawar"},
            ],
        }
        schema.append(store)

    services_html = ""
    if services:
        services_html = f"""
    <h2>Services at the shop</h2>
    <ul class="specs">{"".join(f"<li>{esc(x)}</li>" for x in services)}</ul>"""
    cats_html = ""
    if s["cats"]:
        links = [(c["url"], c["name"], f" ({sum(1 for p in items if p['category'] == c['key'])})") for c in s["cats"]]
        cats_html = f"""
    <h2>Categories</h2>
    {link_list(links)}"""
    products_html = ""
    if items:
        products_html = f"""
    <h2>Products from {esc(name)} ({len(items)})</h2>
    <div class="grid">{"".join(grid_card(p) for p in items)}
    </div>"""

    body = f"""
    {crumb_html}
    <h1>{esc(name)} – Auto Decoration Shop in {esc(locality)}, {esc(s['city'])}</h1>
    <p class="lead">{lead}</p>
    <h2>Visit the shop</h2>
    <ul class="specs">{"".join(visit)}</ul>{services_html}{cats_html}{products_html}
    <h2>Customer support</h2>
    <p>CarInterior.pk is your point of contact for orders, returns and complaints: <a href="mailto:{EMAIL}">{EMAIL}</a>.</p>
    {policy_line(site)}
"""
    og = abs_url(image_src(items[0]["images"][0])) if items else ""
    return page_shell(site, path=s["url"], kind="shop", title=title, desc=desc, body=body, index=s["index"],
                      og_image=og, schema=schema)


def categories_directory(site: Site) -> dict:
    path = "/categories/"
    n = len(site.products)
    title = "Car Accessories Categories – Prices in Pakistan | CarInterior.pk"
    names = [in_sentence(c["name"]) for c in site.categories]
    desc = (f"{capitalise(join_words(names))}: {plural(n, 'product', 'products')} {from_to(site.products)} "
            "with cash on delivery across Pakistan.")
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Categories", path)])
    rows = "".join(
        f'\n        <tr><td><a href="{c["url"]}">{esc(c["name"])}</a></td><td>{len(c["items"])}</td>'
        f'<td class="num">{price_range(c["items"])}</td></tr>' for c in site.categories)
    body = f"""
    {crumb_html}
    <h1>All categories</h1>
    <p class="lead">{plural(n, 'product', 'products')} in {plural(len(site.categories), 'category', 'categories')}, {from_to(site.products)}. {esc(site.delivery_rule())}</p>
    <table class="price-list">
      <thead><tr><th>Category</th><th>Products</th><th class="num">Prices</th></tr></thead>
      <tbody>{rows}
      </tbody>
    </table>
    {policy_line(site)}
"""
    og = abs_url(image_src(site.products[0]["images"][0]))
    return page_shell(site, path=path, kind="directory", title=title, desc=desc, body=body, index=True,
                      og_image=og, schema=[crumb_ld, collection_ld(path, "All categories", desc)])


def cars_directory(site: Site) -> dict:
    path = "/cars/"
    title = "Car Accessories by Car Model – Price Lists in Pakistan | CarInterior.pk"
    names = [m["name"] for m in site.cars]
    desc = (f"Accessories for the {first_words(names, 5)}, "
            "with a price list for each car. Cash on delivery across Pakistan.")
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Cars", path)])
    rows = "".join(
        f'\n        <tr><td><a href="{m["url"]}">{esc(m["name"])}</a></td>'
        f'<td>{len(m["items"])} ({esc(", ".join(in_sentence(c["name"]) for c in m["cats"]))})</td>'
        f'<td class="num">{price_range(m["items"])}</td></tr>' for m in site.cars)
    body = f"""
    {crumb_html}
    <h1>Shop by car</h1>
    <p class="lead">Accessories for {plural(len(site.cars), 'car model', 'car models')}, each with its own price list. A product appears under a car when its shop names that car in the fitment note.</p>
    <table class="price-list">
      <thead><tr><th>Car</th><th>Products</th><th class="num">Prices</th></tr></thead>
      <tbody>{rows}
      </tbody>
    </table>
    <p>{RIGHT_FIT_LINE}</p>
    {policy_line(site)}
"""
    og = abs_url(image_src(site.products[0]["images"][0]))
    return page_shell(site, path=path, kind="directory", title=title, desc=desc, body=body, index=True,
                      og_image=og, schema=[crumb_ld, collection_ld(path, "Shop by car", desc)])


def shops_directory(site: Site) -> dict:
    path = "/shops/"
    title = "Partner Shops – Car Accessories Sellers in Pakistan | CarInterior.pk"
    listed = [s for s in site.shops if s["items"]]
    desc = (f"{plural(len(listed), 'car accessories shop sells', 'car accessories shops sell')} on CarInterior.pk: "
            f"{join_words([s['name'] + ', ' + s['city'] for s in listed])}. Cash on delivery across Pakistan.")
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Shops", path)])
    blocks = ""
    for s in site.shops:
        facts = [f"{esc(s['area'])}, {esc(s['city'])}",
                 plural(len(s["items"]), "product", "products") if s["items"] else "not taking orders"]
        if s["cats"]:
            facts.append(esc(capitalise(", ".join(in_sentence(c["name"]) for c in s["cats"]))))
        services = [x.strip() for x in s.get("services", []) if x.strip()]
        if services:
            facts.append("Services: " + esc(", ".join(in_sentence(x) for x in services)))
        blocks += f"""
    <h2><a href="{s['url']}">{esc(s['name'])}</a></h2>
    <p>{" · ".join(facts)}</p>"""
    body = f"""
    {crumb_html}
    <h1>Shops on CarInterior.pk</h1>
    <p class="lead">Every product on CarInterior.pk is sold and delivered by an independent shop. You order here and pay cash on delivery; returns and complaints go through CarInterior.pk.</p>{blocks}
    {policy_line(site)}
"""
    og = abs_url(image_src(site.products[0]["images"][0]))
    return page_shell(site, path=path, kind="directory", title=title, desc=desc, body=body, index=True,
                      og_image=og, schema=[crumb_ld, collection_ld(path, "Shops on CarInterior.pk", desc)])


def build_pages(site: Site) -> list[dict]:
    pages = [product_page(site, p) for p in sorted(site.products, key=lambda p: p["id"])]
    if site.categories:
        pages.append(categories_directory(site))
    pages += [category_page(site, c) for c in site.categories]
    if site.cars:
        pages.append(cars_directory(site))
    pages += [car_page(site, m) for m in site.cars]
    if site.shops:
        pages.append(shops_directory(site))
    pages += [shop_page(site, s) for s in site.shops]
    return pages


# ---------------------------------------------------------------------------------------------------------------
# index.html generated regions

def replace_region(text: str, name: str, inner: str, label: str = "index.html") -> str:
    """Replace the lines between <!-- NAME:START ... --> and <!-- NAME:END --> (the markers stay). The new lines are
    indented like the START marker."""
    start, end = f"<!-- {name}:START", f"<!-- {name}:END"
    if text.count(start) != 1 or text.count(end) != 1:
        raise BuildError(f"{label} must contain exactly one '{start} ... -->' and one '{end} -->' line")
    i = text.index(start)
    indent = text[text.rfind("\n", 0, i) + 1:i]
    if indent.strip():
        raise BuildError(f"{label}: '{start}' must be on its own line")
    i = text.index("\n", i) + 1
    j = text.index(end, i)
    j = text.rfind("\n", 0, j) + 1
    lines = inner.strip("\n").split("\n") if inner.strip() else []
    body = "".join((indent + line if line.strip() else "") + "\n" for line in lines)
    return text[:i] + body + text[j:]


def region_text(text: str, name: str) -> str:
    i = text.index(f"<!-- {name}:START")
    j = text.index(f"<!-- {name}:END", i)
    return text[i:j]


def home_jsonld(site: Site) -> str:
    names = [in_sentence(c["name"]) for c in site.categories]
    graph = {
        "@context": "https://schema.org",
        "@graph": [
            {
                "@type": "OnlineStore",
                "@id": f"{SITE}/#store",
                "name": "CarInterior.pk",
                "alternateName": ["Car Interior", "CarInterior", "Car Interior Pakistan"],
                "url": f"{SITE}/",
                "logo": f"{SITE}/assets/logo.jpg",
                "description": f"Car accessories from Pakistani shops: {join_words(names)}. "
                               "Cash on delivery across Pakistan.",
                "email": EMAIL,
                "sameAs": SOCIAL_PROFILES,
                # Decision 4: cash on delivery only. acceptedPaymentMethod is the Organization property for this
                # (paymentAccepted, currenciesAccepted and priceRange belong to LocalBusiness; OnlineStore is not one).
                "acceptedPaymentMethod": {"@type": "PaymentMethod", "name": "Cash on delivery",
                                          "paymentMethodType": "https://schema.org/COD"},
                "areaServed": [
                    {"@type": "Country", "name": "Pakistan"},
                    {"@type": "City", "name": "Rawalpindi"},
                    {"@type": "City", "name": "Islamabad"},
                    {"@type": "City", "name": "Lahore"},
                    {"@type": "City", "name": "Karachi"},
                    {"@type": "City", "name": "Faisalabad"},
                    {"@type": "City", "name": "Multan"},
                    {"@type": "City", "name": "Peshawar"},
                ],
                "hasMerchantReturnPolicy": RETURN_POLICY,
                "hasShippingService": site.shipping_service(),
            },
            {
                "@type": "WebSite",
                "@id": f"{SITE}/#website",
                "url": f"{SITE}/",
                "name": "CarInterior.pk",
                "alternateName": ["Car Interior", "CarInterior", "Car Interior Pakistan"],
                "inLanguage": "en-PK",
                "publisher": {"@id": f"{SITE}/#store"},
                "potentialAction": {
                    "@type": "SearchAction",
                    "target": {"@type": "EntryPoint", "urlTemplate": f"{SITE}/?q={{search_term_string}}"},
                    "query-input": "required name=search_term_string",
                },
            },
        ],
    }
    text = json.dumps(graph, ensure_ascii=False, indent=2).replace("<", "\\u003c")
    return f'<script type="application/ld+json">\n{text}\n</script>'


def home_card(site: Site, p: dict) -> str:
    """One pre-rendered card. Same classes and layout as the card template in renderProducts() in index.html, with
    real links so crawlers find every product without running JavaScript (audit T-03)."""
    img = esc(quote(opt_url(p["images"][0], "thumb", ".webp") or image_src(p["images"][0])))
    fit = ", ".join(x.strip() for x in p.get("cars", "").split(",")[:2])
    # Word for word what renderProducts() writes (formatRs() there groups digits like money() here).
    note = "Free delivery" if site.is_free(p["price"]) else f"+ {money(site.fee)} COD delivery"
    sold = f"Sold &amp; delivered by {esc(p['seller'])}, {esc(p['seller_city'])}"
    # No tier label (Premium / Ultra / ...) on cards: those words were not product facts (homepage pass, 2026-12-07).
    return f"""<div class="product-card">
  <div class="card-img-wrap">
    <a href="{p['url']}"><img src="{img}" alt="{esc(photo_alt(p, 0))}" loading="lazy" decoding="async"></a>
    <span class="card-socket">{esc(p.get('socket', ''))}</span>
  </div>
  <div class="card-body">
    <div class="seller-badge" title="{sold}">
      <svg viewBox="0 0 24 24"><path d="M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z"/></svg>
      <span>{sold}</span>
    </div>
    <div class="card-brand">{esc(p.get('brand', ''))}</div>
    <h3 class="card-title"><a href="{p['url']}">{esc(p['name'])}</a></h3>
    <div class="card-fitment"><span>{esc(fit)}...</span></div>
    <div class="card-footer">
      <div class="card-price">
        Rs. {p['price']:,}{' <small class="price-note-tag">hatchback</small>' if p.get('price_sedan') else ''}
        {f'<small class="price-note-size">Sedan Rs. {p["price_sedan"]:,}</small>' if p.get('price_sedan') else ''}
        <small class="price-note-online">{esc(note)}</small>
      </div>
      <div class="card-actions">
        <a class="btn-view" href="{p['url']}">View</a>
        <button class="btn-add" onclick="addToCart('{esc(p['sku'])}')">Add</button>
      </div>
    </div>
  </div>
</div>"""


def home_links(site: Site) -> list[tuple[str, str]]:
    """Indexable categories, car pages and shops, plus the two directories (SEOLINKS and FOOTERLINKS)."""
    links = [(c["url"], c["name"]) for c in site.categories if c["index"]]
    links += [(m["url"], f"{m['name']} accessories") for m in site.cars if m["index"]]
    links += [(s["url"], f"{s['name']}, {s['city']}") for s in site.shops if s["index"]]
    links += [("/categories/", "All categories"), ("/cars/", "All car models")]
    return links


def build_index_html(site: Site) -> str:
    text = INDEX.read_text(encoding="utf-8")
    text = replace_region(text, "JSONLD", home_jsonld(site))
    text = replace_region(text, "CARDS", "\n".join(home_card(site, p) for p in site.products))
    text = replace_region(text, "SEOLINKS", "\n".join(
        f'<a href="{url}">{esc(label)}</a>' for url, label in home_links(site)))
    text = replace_region(text, "FOOTERLINKS", "\n".join(
        f'<li><a href="{url}">{esc(label)}</a></li>' for url, label in home_links(site)))
    payload = {
        "products": [{k: p[k] for k in CATALOG_FIELDS if k in p} for p in site.products],
        "sellers": [{k: s.get(k, "") for k in SELLER_PUBLIC_FIELDS} for s in site.active_sellers],
        "cars": [{"slug": m["slug"], "make": m["make"], "model": m["model"]} for m in site.cars],
    }
    js = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/")
    text = replace_region(text, "CATALOG", f"<script>window.CI_CATALOG = {js};</script>")
    text = replace_region(text, "SELLERS", "\n".join(
        f'<option value="{esc(s["seller_id"])}">{esc(s["name"])} ({esc(s["city"])})</option>'
        for s in site.active_sellers))
    return text


def build_hand_pages(site: Site) -> dict[str, str]:
    """404.html and the policy pages with the generated menu and footer, so every page outside the home page shares
    one header and footer: {path below the repo root: full new text}. Pages that do not exist are skipped."""
    pages = {}
    for rel in HAND_PAGES:
        path = ROOT / rel
        if not path.is_file():
            continue
        text = path.read_text(encoding="utf-8")
        text = replace_region(text, "HEADER", textwrap.dedent(header_html()), rel)
        text = replace_region(text, "FOOTER", textwrap.dedent(footer_html(site)), rel)
        pages[rel] = text
    return pages


# ---------------------------------------------------------------------------------------------------------------
# Sitemap and lastmod

def page_fingerprint(html: str) -> str:
    """Hash of what counts as a page's content for <lastmod>: title, description, robots, JSON-LD and <main>. The
    shared menu and footer are left out, so a new footer link does not move every page's date."""
    parts: list[str] = []
    for pattern in (r"<title>.*?</title>", r"<meta name=\"description\"[^>]*>", r"<meta name=\"robots\"[^>]*>",
                    r"<script type=\"application/ld\+json\">.*?</script>", r"<main\b.*?</main>"):
        parts += re.findall(pattern, html, re.S)
    return hashlib.sha256("\n".join(parts).encode("utf-8")).hexdigest()


def file_fingerprint(text: str) -> str:
    return hashlib.sha256(text.replace("\r\n", "\n").encode("utf-8")).hexdigest()


def is_noindex(html: str) -> bool:
    m = re.search(r"<meta\s+name=\"robots\"\s+content=\"([^\"]*)\"", html, re.I)
    return bool(m and "noindex" in m.group(1).lower())


def lastmod_dates(fingerprints: dict[str, str], today: str) -> dict[str, dict]:
    """Keep each URL's previous date while its content hash is unchanged; use today's date when it changed or is new."""
    try:
        old = json.loads(LASTMOD_STATE.read_text(encoding="utf-8")) if LASTMOD_STATE.exists() else {}
    except ValueError:
        old = {}
    state = {}
    for url, digest in fingerprints.items():
        prev = old.get(url) or {}
        state[url] = {"sha256": digest,
                      "lastmod": prev["lastmod"] if prev.get("sha256") == digest and prev.get("lastmod") else today}
    return state


def sitemap_xml(urls: list[str], state: dict[str, dict]) -> str:
    lines = ['<?xml version="1.0" encoding="UTF-8"?>', '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">']
    for url in urls:
        lines.append(f"  <url><loc>{esc(url)}</loc><lastmod>{state[url]['lastmod']}</lastmod></url>")
    lines.append("</urlset>")
    return "\n".join(lines) + "\n"


def image_sitemap_xml(site: "Site") -> str:
    """Generate an image sitemap for all indexed product pages."""
    lines = [
        '<?xml version="1.0" encoding="UTF-8"?>',
        '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"',
        '        xmlns:image="http://www.google.com/schemas/sitemap-image/1.1">',
    ]
    for p in site.products:
        if p.get("status") != "active":
            continue
        page_url = esc(SITE + p["url"])
        lines.append(f"  <url>")
        lines.append(f"    <loc>{page_url}</loc>")
        for img in p.get("images", [])[:4]:
            img_url = esc(abs_url(image_src(img)))
            img_title = esc(p["name"])
            lines.append(f"    <image:image>")
            lines.append(f"      <image:loc>{img_url}</image:loc>")
            lines.append(f"      <image:title>{img_title}</image:title>")
            lines.append(f"      <image:caption>{img_title} \u2013 available at CarInterior.pk with cash on delivery across Pakistan</image:caption>")
            lines.append(f"    </image:image>")
        lines.append(f"  </url>")
    lines.append("</urlset>")
    return "\n".join(lines) + "\n"


def merchant_feed_xml(site: "Site") -> str:
    """Generate official Google Merchant Center Product Feed in RSS 2.0 / XML format."""
    lines = [
        '<?xml version="1.0" encoding="UTF-8"?>',
        '<rss xmlns:g="http://base.google.com/ns/1.0" version="2.0">',
        '  <channel>',
        '    <title>CarInterior.pk Products</title>',
        '    <link>https://www.carinterior.pk</link>',
        '    <description>Car interior accessories, custom seat covers, floor mats, sunshades and LED headlights in Pakistan</description>',
    ]
    for p in site.products:
        if p.get("status") != "active":
            continue
        brand_name = p.get("brand") or "CarInterior.pk"
        specs = "; ".join(p.get("specs", [])[:3])
        desc = p["cat"]["name"] + (f". {specs}." if specs else ".")
        img_url = abs_url(image_src(p["images"][0]))
        fee = 0 if site.is_free(p["price"]) else site.fee
        lines.append('    <item>')
        lines.append(f'      <g:id>{esc(p["sku"])}</g:id>')
        lines.append(f'      <g:title>{esc(p["name"])}</g:title>')
        lines.append(f'      <g:description>{esc(desc)}</g:description>')
        lines.append(f'      <g:link>{esc(SITE + p["url"])}</g:link>')
        lines.append(f'      <g:image_link>{esc(img_url)}</g:image_link>')
        lines.append('      <g:condition>new</g:condition>')
        lines.append('      <g:availability>in_stock</g:availability>')
        lines.append(f'      <g:price>{p["price"]} PKR</g:price>')
        lines.append(f'      <g:brand>{esc(brand_name)}</g:brand>')
        lines.append(f'      <g:mpn>{esc(p["sku"])}</g:mpn>')
        lines.append('      <g:google_product_category>Vehicles &amp; Parts &gt; Vehicle Parts &amp; Accessories</g:google_product_category>')
        lines.append('      <g:shipping>')
        lines.append('        <g:country>PK</g:country>')
        lines.append('        <g:service>Standard Express COD</g:service>')
        lines.append(f'        <g:price>{fee} PKR</g:price>')
        lines.append('      </g:shipping>')
        lines.append('    </item>')
    lines.append('  </channel>')
    lines.append('</rss>')
    return '\n'.join(lines) + '\n'


# ---------------------------------------------------------------------------------------------------------------
# Build checks

LINK_RE = re.compile(r"\b(href|src|srcset)=\"([^\"]*)\"")
LD_RE = re.compile(r"<script type=\"application/ld\+json\">(.*?)</script>", re.S)


def site_path(href: str, base: str, keep_query: bool) -> str | None:
    """An href as a site path ('/p/x/'), or None for external, mailto, tel and in-page links."""
    href = href.strip().split()[0] if href.strip() else ""
    if not href or href.startswith(("#", "mailto:", "tel:", "javascript:", "data:")):
        return None
    if href.startswith(SITE):
        href = href[len(SITE):] or "/"
    elif re.match(r"^[a-z]+:|^//", href, re.I):
        return None
    path = urljoin(base, href).split("#", 1)[0]
    if not keep_query:
        path = path.split("?", 1)[0]
    return unquote(path)


def ld_nodes(html: str, label: str, errors: list[str]) -> list[dict]:
    """Every JSON-LD node in a page (the blocks themselves, or the items of their @graph). Blocks that do not parse
    or have no schema.org @context are reported."""
    nodes: list[dict] = []
    for raw in LD_RE.findall(html):
        try:
            block = json.loads(raw)
        except ValueError as e:
            errors.append(f"{label}: invalid JSON-LD ({e})")
            continue
        if block.get("@context") != "https://schema.org":
            errors.append(f"{label}: JSON-LD block without \"@context\": \"https://schema.org\"")
        nodes += block.get("@graph", [block])
    return nodes


def target_exists(path: str, generated: set[str]) -> bool:
    if path in generated:
        return True
    rel = path.lstrip("/")
    if rel.split("/", 1)[0] in OUTPUT_DIRS + OLD_DIRS:
        return False  # only this build's pages count there, never leftovers from an older build
    if not rel or path.endswith("/"):
        rel += "index.html"
    return exact_file(rel)


def hand_page_url(rel: str) -> str:
    """'policies/returns/index.html' -> '/policies/returns/'; '404.html' -> '/404.html'."""
    return "/" + (rel[:-len("index.html")] if rel.endswith("/index.html") else rel)


def check_build(site: Site, pages: list[dict], index_html: str, sitemap_urls: list[str],
                hand_pages: dict[str, str]) -> list[str]:
    errors: list[str] = []
    generated = {pg["path"] for pg in pages}
    twice = sorted(path for path, n in Counter(pg["path"] for pg in pages).items() if n > 1)
    if twice:
        errors.append(f"two pages would be written to the same path: {', '.join(twice)}")
    regions = {f"index.html {name}": ("/", region_text(index_html, name)) for name in INDEX_REGIONS}
    for rel, text in hand_pages.items():
        regions.update({f"{rel} {name}": (hand_page_url(rel), region_text(text, name)) for name in HAND_REGIONS})

    # 1. Content that must never appear (keyword lists, old URLs, phone numbers, Maps links, retired markup).
    for label, text in [(pg["path"], pg["html"]) for pg in pages] + [(n, t) for n, (_b, t) in regions.items()]:
        for what, rx in FORBIDDEN:
            if rx.search(text):
                errors.append(f"{label}: contains {what}")

    # 2. Every internal link and image in generated pages and regions points at a page or file that exists.
    for label, base, text in ([(pg["path"], pg["path"], pg["html"]) for pg in pages]
                              + [(n, b, t) for n, (b, t) in regions.items()]):
        for attr, value in LINK_RE.findall(text):
            path = site_path(value, base, keep_query=False)
            if path is not None and not target_exists(path, generated):
                errors.append(f"{label}: broken {attr} {value}")

    # 3. Page basics: one H1, self canonical, the right robots value, valid JSON-LD with a breadcrumb.
    for pg in pages:
        html, path = pg["html"], pg["path"]
        if len(re.findall(r"<h1[\s>]", html)) != 1:
            errors.append(f"{path}: needs exactly one <h1>")
        if f'<link rel="canonical" href="{SITE}{path}">' not in html:
            errors.append(f"{path}: canonical is not the page's own URL")
        if is_noindex(html) == pg["index"]:
            errors.append(f"{path}: robots meta does not match its index rule")
        nodes = ld_nodes(html, path, errors)
        if "BreadcrumbList" not in [n.get("@type") for n in nodes]:
            errors.append(f"{path}: no BreadcrumbList markup")
        if pg["kind"] == "product":
            p = site.by_url[path]
            offers = [n.get("offers") or {} for n in nodes if n.get("@type") == "Product"]
            if len(offers) != 1 or offers[0].get("@type") != "Offer" or offers[0].get("price") != p["price"]:
                errors.append(f"{path}: Product markup needs one Offer with the page's price")
    home_types = [n.get("@type") for n in ld_nodes(regions["index.html JSONLD"][1], "index.html JSONLD", errors)]
    if home_types != ["OnlineStore", "WebSite"]:
        errors.append(f"index.html JSONLD: expected OnlineStore + WebSite, found {home_types}")

    # 4. Titles and descriptions are unique.
    for field in ("title", "desc"):
        seen: dict[str, str] = {}
        for pg in pages:
            if pg[field] in seen:
                errors.append(f"{pg['path']}: same {field} as {seen[pg[field]]}")
            seen.setdefault(pg[field], pg["path"])

    # 5. The sitemap lists exactly the indexable pages.
    in_sitemap = {u[len(SITE):] for u in sitemap_urls}
    for pg in pages:
        if pg["index"] and pg["path"] not in in_sitemap:
            errors.append(f"{pg['path']}: indexable but missing from the sitemap")
        if not pg["index"] and pg["path"] in in_sitemap:
            errors.append(f"{pg['path']}: noindex but listed in the sitemap")

    # 6. Every sitemap URL is linked from at least one other page: a generated page, index.html or a policy page, not
    #    404.html (audit T-04).
    inbound: dict[str, set[str]] = {}
    sources = [(pg["path"], pg["html"]) for pg in pages] + [("/", index_html)]
    sources += [(hand_page_url(rel), text) for rel, text in hand_pages.items() if rel != "404.html"]
    for src, text in sources:
        for attr, value in LINK_RE.findall(text):
            if attr != "href":
                continue
            path = site_path(value, src, keep_query=True)
            if path is not None and path != src:
                inbound.setdefault(path, set()).add(src)
    for url in sitemap_urls:
        if not inbound.get(url[len(SITE):]):
            errors.append(f"{url}: in the sitemap but no other page links to it")

    # 7. The home page HTML links to every product (S1 "done when").
    home_links_found = {site_path(v, "/", keep_query=False)
                        for a, v in LINK_RE.findall(regions["index.html CARDS"][1]) if a == "href"}
    for p in site.products:
        if p["url"] not in home_links_found:
            errors.append(f"index.html CARDS: no link to {p['url']}")
    return errors


def index_html_warnings(index_html: str) -> list[str]:
    """Problems in the hand-written part of index.html. Not ours to fix, so they are reported, not failed."""
    text = index_html
    for name in INDEX_REGIONS:
        i = text.index(f"<!-- {name}:START")
        j = text.index(f"<!-- {name}:END", i)
        text = text[:i] + text[j:]
    warnings = []
    for what, rx in SEO_PATTERNS:
        hits = sorted(set(m.group(0) for m in rx.finditer(text)))
        if hits:
            warnings.append(f"index.html (outside the generated regions) still has {what}: {', '.join(hits)}")
    return warnings


# ---------------------------------------------------------------------------------------------------------------
# Writing

def remove_dir(path: Path) -> None:
    """Delete one generated folder. Refuses anything that is not a direct child of the repo named in OUTPUT_DIRS or
    OLD_DIRS."""
    if path.parent != ROOT or path.name not in OUTPUT_DIRS + OLD_DIRS:
        raise BuildError(f"refusing to delete {path}")
    if not path.exists():
        return

    def make_writable(func, p, _exc):  # read-only files on Windows
        os.chmod(p, stat.S_IWRITE)
        func(p)

    if sys.version_info >= (3, 12):
        shutil.rmtree(path, onexc=make_writable)
    else:
        shutil.rmtree(path, onerror=make_writable)


def gas_catalog(site: Site) -> str:
    table = {p["sku"]: {"name": p["name"], "price": p["price"], "seller_id": p["seller_id"]} for p in site.products}
    names = {s["seller_id"]: s["name"] for s in site.all_sellers}
    return ("// GENERATED by scripts/build-seo-pages.py from data/products.json + data/sellers.json. Do not edit.\n"
            "// Paste into the Apps Script project as Catalog.gs whenever prices or sellers change.\n"
            f"var CATALOG = {json.dumps(table, ensure_ascii=False, indent=2)};\n\n"
            f"var SELLER_NAMES = {json.dumps(names, ensure_ascii=False, indent=2)};\n")


def main() -> int:
    parser = argparse.ArgumentParser(description="Build the static SEO pages, sitemap and index.html regions.")
    parser.add_argument("--check", action="store_true", help="build and check in memory; write nothing")
    args = parser.parse_args()

    try:
        products, sellers = load_json(PRODUCTS), load_json(SELLERS)
        categories, cars = load_json(CATEGORIES), load_json(CAR_MODELS)
        errors = check_data(products, sellers, categories, cars)
        if errors:
            raise BuildError("Catalogue errors:\n  " + "\n  ".join(errors))
        fee, free_from = delivery_rules()
        site = Site(products, sellers, categories, cars, fee, free_from)
        if not site.products:
            raise BuildError("no live products: nothing to build")
        pages = build_pages(site)
        index_html = build_index_html(site)
        hand_pages = build_hand_pages(site)

        # lastmod: one content hash per URL (generated pages, home page, policy pages). Policy pages are hashed like
        # generated pages (title, description, robots, markup and <main>), so a new footer link does not move them.
        today = date.today().isoformat()
        fingerprints = {SITE + pg["path"]: page_fingerprint(pg["html"]) for pg in pages}
        fingerprints[SITE + "/"] = file_fingerprint(index_html)
        policy_urls = []
        for slug, _label in site.policies:
            text = hand_pages[f"policies/{slug}/index.html"]
            fingerprints[f"{SITE}/policies/{slug}/"] = page_fingerprint(text)
            if not is_noindex(text):
                policy_urls.append(f"{SITE}/policies/{slug}/")
        for slug, _label in GUIDE_PAGES:
            rel = f"guides/{slug}/index.html"
            if rel in hand_pages:
                fingerprints[f"{SITE}/guides/{slug}/"] = page_fingerprint(hand_pages[rel])
                if not is_noindex(hand_pages[rel]):
                    policy_urls.append(f"{SITE}/guides/{slug}/")
        if ABOUT_PAGE in hand_pages:
            fingerprints[f"{SITE}/about/"] = page_fingerprint(hand_pages[ABOUT_PAGE])
            if not is_noindex(hand_pages[ABOUT_PAGE]):
                policy_urls.append(f"{SITE}/about/")
        state = lastmod_dates(fingerprints, today)
        sitemap_urls = [SITE + "/"] + [SITE + pg["path"] for pg in pages if pg["index"]] + policy_urls

        errors = check_build(site, pages, index_html, sitemap_urls, hand_pages)
        if errors:
            raise BuildError("Build checks failed (nothing written):\n  " + "\n  ".join(errors))
    except BuildError as e:
        print(e, file=sys.stderr)
        return 1

    warnings = [f"{c['slug']}: intro is a draft not yet checked by the owner, so the page stays noindex; read it, "
                "then set intro_checked to true in data/categories.json"
                for c in site.categories if c["intro"] and not c.get("intro_checked")]
    warnings += index_html_warnings(index_html)

    if not args.check:
        for d in OUTPUT_DIRS + OLD_DIRS:
            remove_dir(ROOT / d)
        for pg in pages:
            out = ROOT / pg["path"].strip("/") / "index.html"
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_text(pg["html"], encoding="utf-8")
        INDEX.write_text(index_html, encoding="utf-8")
        for rel, text in hand_pages.items():
            if (ROOT / rel).read_text(encoding="utf-8") != text:
                (ROOT / rel).write_text(text, encoding="utf-8")
        SITEMAP.write_text(sitemap_xml(sitemap_urls, state), encoding="utf-8")
        # Write the image sitemap for Google Image Search and Shopping
        image_sitemap_path = ROOT / "sitemap-images.xml"
        image_sitemap_path.write_text(image_sitemap_xml(site), encoding="utf-8")
        merchant_feed_path = ROOT / "google-merchant-feed.xml"
        merchant_feed_path.write_text(merchant_feed_xml(site), encoding="utf-8")
        LASTMOD_STATE.write_text(json.dumps(state, indent=2, sort_keys=True) + "\n", encoding="utf-8")
        SLUG_MAP.write_text(json.dumps({p["sku"]: p["slug"] for p in site.products}, indent=2) + "\n",
                            encoding="utf-8")
        GAS_CATALOG.write_text(gas_catalog(site), encoding="utf-8")

    def summary(kind: str) -> str:
        group = [pg for pg in pages if pg["kind"] == kind]
        return f"{len(group)} ({sum(pg['index'] for pg in group)} index, {sum(not pg['index'] for pg in group)} noindex)"

    print(("Checked (nothing written): " if args.check else "Built: ")
          + f"products {summary('product')}, categories {summary('category')}, car pages {summary('car')}, "
          f"shops {summary('shop')}, directories {summary('directory')}")
    print(f"Delivery rule from js/config.js: {site.delivery_fee_rule()}")
    print(f"Sitemap: {len(sitemap_urls)} URLs (home, {len(policy_urls)} policy pages, "
          f"{len(sitemap_urls) - 1 - len(policy_urls)} generated pages)")
    noindex = [pg["path"] for pg in pages if not pg["index"]]
    print("noindex (visible, not in the sitemap): " + (", ".join(noindex) if noindex else "none"))
    for w in warnings:
        print(f"WARNING: {w}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
