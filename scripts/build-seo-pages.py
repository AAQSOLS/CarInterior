#!/usr/bin/env python3
"""Build everything derived from the catalogue.

Sources (edit these, never the generated files):
  data/products.json     products: frozen "id" (1001+), "status" ("active" publishes), real brands only.
                         Optional "url_name": the name the page address is made from, when it must differ from
                         "name" (a product renamed after Google knew its page keeps the old name here, so the
                         address stays). It is used only for the address and is never printed or embedded.
                         Optional "fits_by_socket": true, for a bulb kit that is sold as a separate kit for each
                         of two or more sockets: the home page then shows it for every car a visitor picks, and its
                         card names its sockets. The owner decides this per product (KTM kit, 25 Dec 2026).
                         Optional "faq": [{"q", "a"}], questions shown on the product page; a price in them is a
                         token ({price:1053}), as in data/categories.json.
                         Optional "meta": the page's meta description, written by hand with the words people search
                         (prices as tokens). Without it the description is built from the name, price and fit.
                         Optional "summary": one plain sentence that says what the item is, taken from its
                         description; the lowest-price list of a guide (BUDGET region) prints it.
                         Optional "video": {file, poster, heading, name, text, date, seconds}, a product video and its
                         cover picture in assets/videos/ (browsers keep them 7 days: a changed video needs a new name).
  data/sellers.json      shops (public fields only; phone and order contacts never live in the repo)
  data/categories.json   category slugs, names, titles, H1s, meta descriptions, intros, FAQs, fitment_mode and guides;
                         prices in that text are tokens ({price:1001}, {range:headlights}, ...), never typed (CI-01)
  data/car-models.json   car models that get a /cars/ page and the words that match them in a product's car list
  data/hjg-price-list.json  the LIU HJG range with its public selling prices (see HJG PRICE LIST below); the one
                         place such a price is typed. A model that has a product page takes its price from
                         data/products.json instead ("product_id")
  js/config.js           delivery fee per shop and the free-delivery threshold (read only)

Two kinds of lines are added by this script from one rule each, never typed per product (see CATEGORY LINES
below): the seller's warranty on LED lights, and the made-to-order terms of seat covers.

Writes, and only after every data check and build check has passed:
  p/, categories/, cars/, shops/  deleted and rebuilt on every run (the old fitment/ and partners/ are deleted)
  sitemap.xml                     indexable pages only, each with <lastmod> (dates kept in data/sitemap-lastmod.json)
  index.html                      only between the generated markers JSONLD, CARDS, SEOLINKS, FOOTERLINKS,
                                  CATALOG and SELLERS; the rest of the file is never touched
  404.html, policies/*/index.html only between the HEADER and FOOTER markers (the same menu and footer as every
                                  generated page); the rest of these hand-written pages is never touched
  guides/*/index.html             the same, plus the generated prices, links, tables and FAQ markup described at
                                  GUIDE_SPAN_RE below
  google-apps-script/Catalog.gs   server-side price + seller table used by create_order
  data/product-slugs.json         SKU -> product URL slug, for reference
  llms.txt                        a short fact sheet for AI assistants, built from the same data as the pages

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
HJG_PRICES = DATA_DIR / "hjg-price-list.json"
LASTMOD_STATE = DATA_DIR / "sitemap-lastmod.json"
SLUG_MAP = DATA_DIR / "product-slugs.json"
INDEX = ROOT / "index.html"
CONFIG_JS = ROOT / "js" / "config.js"
GAS_CATALOG = ROOT / "google-apps-script" / "Catalog.gs"
SITEMAP = ROOT / "sitemap.xml"
OPT = ROOT / "images-opt"  # built by scripts/optimize-images.py (run it first)
SITE = "https://www.carinterior.pk"
EMAIL = "info@carinterior.pk"
# Decision 7: these profiles are ours and active. TikTok was added on 25 Dec 2026 (owner: link the website to all the
# social media accounts). The home page footer in index.html lists the same profiles by hand, and check_build makes
# sure it does: change both together.
SOCIAL_PROFILES = ["https://www.instagram.com/carinterior.pk/", "https://www.facebook.com/carinterior.pk.official",
                   "https://www.tiktok.com/@carinterior.pk"]
# The word a visitor reads for each profile in the "Follow us" row of the footer (every page except the home page,
# 26 Dec 2026). A profile whose site is not named here stops the build.
SOCIAL_NAMES = {"instagram.com": "Instagram", "facebook.com": "Facebook", "tiktok.com": "TikTok"}
# The picture a shared link shows for the pages that are about the whole shop (home page, About, policies, the three
# directories, a shop's profile): 1200 x 630, made by scripts/make-site-preview.py. The home page, About and the
# policy pages name it by hand in their <head>; check_build makes sure they do.
SITE_PREVIEW = "/images-opt/og/site-preview.jpg"
SITE_PREVIEW_ALT = "CarInterior.pk: car accessories online in Pakistan, cash on delivery across Pakistan"

OUTPUT_DIRS = ("p", "categories", "cars", "shops")  # rebuilt from scratch on every run
OLD_DIRS = ("fitment", "partners")                   # pre-S1 folders, replaced by cars/ and shops/
POLICY_PAGES = (("shipping", "Shipping & cash on delivery"), ("returns", "Returns"), ("privacy", "Privacy"))
# Hand-written pages that get the generated menu and footer between their HEADER and FOOTER markers.
ABOUT_PAGE = "about/index.html"  # who runs the site and how ordering works
# Hand-written buying guides: (folder under guides/, label for the footer). Add a guide here after writing its page.
# The three old "... price in Pakistan" guides keep their URLs but answer how-to questions now (audit CI-07,
# keywords.md finding D): "price in Pakistan" belongs to the category pages.
GUIDE_PAGES = (
    ("led-vs-halogen-headlights", "LED vs halogen headlights"),
    ("led-headlights-price-pakistan", "Headlight bulb size guide (H4, H11)"),
    ("cheap-led-headlights-pakistan", "Cheap LED headlights: low price kits"),
    ("liu-hjg-fog-lights-price-pakistan", "HJG fog light price list (all LIU HJG models)"),
    ("how-to-choose-car-seat-covers-pakistan", "How to choose car seat covers"),
    ("car-seat-covers-price-pakistan", "Seat cover materials (poshish)"),
    ("5d-vs-7d-car-floor-mats-pakistan", "5D & TPE floor mats guide"),
    ("car-top-cover-price-pakistan", "Car cover types (parachute, waterproof)"),
)
HAND_PAGES = ("404.html", ABOUT_PAGE) + tuple(f"guides/{slug}/index.html" for slug, _label in GUIDE_PAGES) + tuple(f"policies/{slug}/index.html" for slug, _label in POLICY_PAGES)
HAND_REGIONS = ("HEADER", "FOOTER")
# Guides may also carry generated parts, all filled from data/products.json on every build (audit CI-01), so a price
# in a guide is never typed by hand:
#   <span data-price="1001">...</span>   the product's price as on its page (both prices for poshish)
#   <span data-range="headlights">...</span>, <span data-count="headlights">...</span>   a category's live prices / count
#   <a data-product="1001" href="...">   the product's current URL
#   <!-- TABLE-<category key>:START --> ... <!-- TABLE-<category key>:END -->   the category's price list
#   <!-- SOCKETS:START --> ... <!-- SOCKETS:END -->   bulb socket by car, from the shop's fitment notes (on hold, see
#                                                     SOCKET_FINDER_CONFIRMED)
#   <!-- FAQLD:START --> ... <!-- FAQLD:END -->   FAQPage markup built from the visible FAQ on the same page
# Added 28 Dec 2026 (owner: pages for the HJG, M8 Pro and low-price LED searches):
#   <span data-hjg="H-P115">...</span>   the price of one LIU HJG model from data/hjg-price-list.json; also
#                                        data-hjg="from", "to", "count" and "as_of" (lowest and highest price, number
#                                        of models, the date of the rate list)
#   <!-- HJGTABLE:START --> ... <!-- HJGTABLE:END -->   the LIU HJG price list with its order buttons
#   <!-- HJGLD:START --> ... <!-- HJGLD:END -->         the ItemList markup of that list (names only, no Offer)
#   <!-- BUDGET-<category key>:START --> ...   the BUDGET_COUNT lowest-priced items of a category, cheapest first, each
#                                              with its price, sockets, one sentence and its warranty line
#   <!-- BUDGETLD-<category key>:START --> ... the ItemList markup of that list
#   <!-- TITLE: ... --> and <!-- DESCRIPTION: ... -->   in the <head>: the page's title and meta description as a
#                                              template with tokens ({from:headlights}, {hjg:count}, ...). The build
#                                              fills them into <title>, og:title, the description and og:description,
#                                              so a price in a guide's title is never typed either
# The build fails when one of these names a product that is not live, or when a guide has a rupee amount outside them.
GUIDE_SPAN_RE = re.compile(r'(<span data-(price|range|count|hjg)="([^"]+)">)([^<]*)(</span>)')
GUIDE_LINK_RE = re.compile(r'(<a data-product=")(\d+)(" href=")([^"]*)(")')
GUIDE_REGION_RE = re.compile(r"<!-- (TABLE-[a-z_]+|SOCKETS|FAQLD|HJGTABLE|HJGLD|BUDGET-[a-z_]+|BUDGETLD-[a-z_]+):START")
GUIDE_HEAD_RE = re.compile(r"<!-- (TITLE|DESCRIPTION): (.*?) -->")
# The head tags a TITLE or DESCRIPTION template fills: (template, pattern with the content as group 2).
GUIDE_HEAD_TAGS = (
    ("TITLE", re.compile(r"(<title>)(.*?)(</title>)", re.S)),
    ("TITLE", re.compile(r'(<meta property="og:title" content=")([^"]*)(")')),
    ("DESCRIPTION", re.compile(r'(<meta name="description" content=")([^"]*)(")')),
    ("DESCRIPTION", re.compile(r'(<meta property="og:description" content=")([^"]*)(")')),
)
# How many of a category's lowest-priced items a BUDGET region lists.
BUDGET_COUNT = 5

# HJG PRICE LIST (owner, 28 Dec 2026: every HJG search should find a page of ours). data/hjg-price-list.json holds
# the LIU HJG range as the shop's public rate list has it: {"as_of": "YYYY-MM-DD", "models": [...]}. Each model has a
# "code", a "type" (what the rate list calls it), a "unit" ("pair" or "piece") and either a "price" (the public
# selling price in whole rupees) or a "product_id" (a live product: the price and the link then come from
# data/products.json, so the two can never differ). No other field is allowed, so a purchase price or a supplier can
# never be put in this public file by mistake. Nothing else is known about the models without a product page: the
# pages must not state a wattage, colour, rating, warranty or fitting place for them.
HJG_BRAND = "LIU HJG"
HJG_GUIDE = "guides/liu-hjg-fog-lights-price-pakistan/index.html"
HJG_MODEL_FIELDS = ("code", "type", "unit", "price", "product_id")
HJG_UNITS = {"pair": "a pair", "piece": "1 piece"}
HJG_CODE_RE = re.compile(r"[A-Z0-9]+(?:-[A-Z0-9]+)*")
# A guide that says in its own words which kit is the lowest-priced one of a category: (guide, category key, product
# id). The build fails when that product is no longer the single lowest-priced live item, so the sentence is rewritten
# before it can be wrong. The product's own description and the category text say the same thing. The last field names
# every product of the category that the guide names as not having the 1-year warranty (28 Dec 2026: M8 Pro has none,
# Blaze 2000 has 6 months).
LOWEST_PRICE_CLAIMS = (("guides/cheap-led-headlights-pakistan/index.html", "headlights", 1053, (1053, 1055)),)
# The socket-by-car table (SOCKETS region) is built from the product fitment notes, which were copied across products
# and are not checked per model. keywords.md: socket facts for each model must be checked with the shop before a
# finder is published. Set this to True only after the shop has confirmed the socket for each car in the table.
SOCKET_FINDER_CONFIRMED = False

# Public seller fields that go into index.html. Order contacts live in the database, never in the repo.
SELLER_PUBLIC_FIELDS = ("seller_id", "name", "slug", "city", "area", "public_whatsapp")
# Product fields the home page script uses (window.CI_CATALOG). image_alt is optional (photoAlt() in index.html).
CATALOG_FIELDS = ("id", "sku", "name", "brand", "seller_id", "category", "socket", "price", "price_sedan", "tier",
                  "images", "specs", "cars", "seller", "seller_city", "seller_slug", "url", "image_alt", "car_slugs",
                  "fit", "notes")


def price_text(p: dict, sep: str = ", ") -> str:
    """Price as shown to people. Poshish has two prices per set (owner, 2026-12-08): "price" is the
    hatchback (Alto) price and "price_sedan" the sedan price; both are shown wherever a price is shown (car pages
    too, so a sedan owner never sees only the hatchback price, audit CI-06)."""
    if p.get("price_sedan"):
        return f"{money(p['price'])} hatchback{sep}{money(p['price_sedan'])} sedan"
    return money(p["price"])


def top_price(p: dict) -> int:
    """The highest price of an item: the sedan price when there is one."""
    return max(p["price"], p.get("price_sedan") or 0)


def display_name(p: dict) -> str:
    """The name in the H1 and title. "headline" (optional, data/products.json) gives CarInterior.pk its own wording for
    items whose catalogue name is the same as on the shop's own site (overlap finding 2). The catalogue "name" stays,
    because the product URL is built from it (or from "url_name", see url_source)."""
    return (p.get("headline") or "").strip() or p["name"]


def url_source(p: dict) -> str:
    """The text the page address is made from: "url_name" when the product has one, else "name". A product that is
    renamed after its page is in Google keeps its old name in "url_name", so the address does not move (owner,
    25 Dec 2026: box wattage out of three names, addresses kept)."""
    return (p.get("url_name") or "").strip() or p["name"]
# "fit" in window.CI_CATALOG says how a product relates to the car models: "listed" (the shop's fitment note names
# at least one of the cars, car_slugs), "universal" (the note says so; bike items are never universal for cars),
# "socket" (below) or "other".
UNIVERSAL_FIT_RE = re.compile(r"\buniversal\b|fits 98%", re.I)
# "fits_by_socket": true in data/products.json marks a bulb kit that is sold as a separate kit for each of its
# sockets. It gets fit "socket": the home page shows it for EVERY car a visitor picks and its card names the sockets
# (owner, 25 Dec 2026: the KTM kit is listed for every car). It is a field, not a word in the note, so that a
# reworded note can never change where the kit is shown. Such a kit is never called universal: the car still needs
# one of the kit's sockets, which is why check_data asks for two or more sockets.
# WHO READS "fit" (checked 25 Dec 2026): visitors pick a car with the car buttons, the "Shop By Car" list or a ?car=
# link, which match the picked word against the note and, since this date, also show a "socket" kit
# (shownForPickedCar in index.html). The make / model finder, which reads car_slugs and the classes "universal" and
# "socket", has had no form in the page since 30 Nov 2026, so universal items are NOT shown for a picked car today.
FIT_CLASSES = ("listed", "universal", "socket", "other")
# A shop's SKU ends up inside onclick="addToCart('...')" on the home page, where HTML escaping does not help (the
# browser decodes &#x27; back to ' before the script runs), so only plain letters, digits, '.', '_' and '-' are allowed.
SKU_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]{0,63}")

# Decision 12: only brands printed on the box. Every other label is "" so no brand appears in markup.
REAL_BRANDS = ("REGO Racing", "LENSO", "MOTHER", "KTM", "B Pro", "SH PRo", "LIU HJG", "M8 Pro", "Blaze")
FIRST_PRODUCT_ID = 1001
PRODUCT_STATUSES = ("active", "inactive")
SELLER_STATUSES = ("active", "paused", "inactive")
NOT_A_SOCKET = ("", "universal", "bike")  # "socket" values that are not a bulb socket
# Plan 3.2: how a category fits a car. Only "part-size" items (bulbs) have a socket; for "model" items (seat covers,
# mats, covers) the "socket" field holds a type such as "5D Custom Molded" (audit CI-09).
FITMENT_MODES = ("part-size", "model", "universal")

# Plan 3.3 (decision 1): when a page may be in Google. Below its rule a page stays up for visitors with noindex and is
# left out of the sitemap; with 0 products there is no page.
CATEGORY_INDEX_MIN_PRODUCTS = 1  # (kept at 1 on 8 Dec: 2-product categories bring Google visitors today) and an intro written or checked by a person ("intro_checked": true)
CAR_INDEX_MIN_PRODUCTS = 6       # counted without the items for most cars (plan 3.7), in 2+ categories
CAR_INDEX_MIN_CATEGORIES = 2
# An item the shop lists for more than this share of the car models, or whose fitment note says "any car" or
# "universal", is shown on a car page in a separate "for most cars" block and does not count toward the car page's
# rule (audit CI-02: the same 10 items on all 17 car pages made them near-duplicates).
CAR_SPECIFIC_MAX_SHARE = 0.5
ANY_CAR_RE = re.compile(r"\bany car\b|\buniversal\b|fits 98%|fits 95%", re.I)
CAR_BODIES = ("hatchback", "sedan", "suv", "pickup")  # data/car-models.json "body": decides the poshish price note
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

# CATEGORY LINES (owner, 25 Dec 2026). Each rule lives here once, so a new product in the category gets it by itself.
# 1. Every LED light carries the seller's warranty. The line is added to the product's specs, which the product
#    page and the quick view on the home page print. It is never typed in data/products.json: check_data refuses
#    a typed warranty spec on an LED product, so two different warranties cannot appear on one page.
LED_WARRANTY_CATEGORIES = ("headlights", "interior_leds", "projectors", "fog_lights", "offroad_lights", "motorcycle_leds")
LED_WARRANTY_LINE = "1-year replacement warranty from the seller"
#    Exception (owner, 28 Dec 2026: "m8 pro no warranty"): "no_warranty": true in data/products.json gives an LED
#    product NO_WARRANTY_LINE instead. policies/returns/index.html names the exception by hand.
NO_WARRANTY_LINE = "No warranty on this kit"
#    A shorter warranty (owner, 28 Dec 2026: Blaze 2000, 6 months): "warranty_months": 6 gives SHORT_WARRANTY_LINE.
SHORT_WARRANTY_LINE = "{months}-month warranty from the seller"
VIDEO_MAX_MB = 20  # a product video; the deploy build refuses any file over 25 MB
# 2. Seat covers (poshish) are made to order: ready in 3 to 5 days, no change-of-mind returns, and a wrong fit or a
#    fault is fixed or remade free. These products get their own handling time and return policy in the markup, and
#    the two sentences below replace the general dispatch / returns / exchange lines on their pages. The same two
#    sentences are in "notes" in window.CI_CATALOG, which the quick view prints under the specs.
MADE_TO_ORDER_CATEGORIES = ("seat_covers",)
MADE_TO_ORDER_DAYS = (3, 5)
MADE_TO_ORDER_LINE = (f"Made to order: ready to send in {MADE_TO_ORDER_DAYS[0]} to {MADE_TO_ORDER_DAYS[1]} days "
                      "after your order.")
MADE_TO_ORDER_RETURNS = ("Seat covers are made to order for your car, so they cannot be returned for a change of "
                         "mind. If the fit is wrong or there is a fault, the seller fixes it or remakes it free of "
                         "charge.")
MADE_TO_ORDER_FIT_LINE = ("On the confirmation call, tell us your car. If the fit is wrong or there is a fault, "
                          "the seller fixes it or remakes it free of charge.")
# A page that lists seat covers NEXT TO other products (a car page, the shop page, the three directories) keeps the
# general promises, which are true for everything else on it, and these two lines state the exception. The first
# goes under the general policy line, the second after the general right-fit sentence. Only the owner's facts.
MADE_TO_ORDER_EXCEPTION = (f"Seat covers are made to order: ready to send in {MADE_TO_ORDER_DAYS[0]} to "
                           f"{MADE_TO_ORDER_DAYS[1]} days, with no change-of-mind returns. A wrong fit or a fault is "
                           "fixed or remade free of charge.")
MADE_TO_ORDER_FIT_EXCEPTION = ("Seat covers are made to order: if the fit is wrong or there is a fault, the seller "
                               "fixes it or remakes it free of charge.")


def made_to_order(p: dict) -> bool:
    return p.get("category") in MADE_TO_ORDER_CATEGORIES


def right_fit_line(items: list[dict]) -> str:
    """The right-fit promise for a page that lists several products. Seat covers follow their own rule, so a page
    that lists one says so right after the general sentence."""
    return RIGHT_FIT_LINE + (f" {MADE_TO_ORDER_FIT_EXCEPTION}" if any(made_to_order(p) for p in items) else "")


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
# Made-to-order items cannot be returned for a change of mind, so their Offer says "not permitted" and carries no
# day count, return method or fees (a wrong fit or a fault is fixed or remade, which is not a return).
NO_RETURN_POLICY = {"@type": "MerchantReturnPolicy", "applicableCountry": "PK",
                    "returnPolicyCategory": "https://schema.org/MerchantReturnNotPermitted"}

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
    # Crawlable links to home-page parameter URLs (audit CI-14): Add to cart is a form button, "Ask" a button.
    ("link to /?add= or /?sku=", re.compile(r"href=\"[^\"]*\?(?:[^\"]*&)?(?:add|sku)=", re.I)),
    # SearchAction is not used: Google retired the sitelinks search box (21 Nov 2024) and its urlTemplate showed up in
    # Search Console as the URL /?q={search_term_string} (data.md). FAQPage markup is used only for visible FAQs.
    ("SearchAction markup", re.compile(r"\"SearchAction\"")),
)
# The cut-off bug (keywords.md finding F): a description must never end on "Rs." or "Rs".
RS_END_RE = re.compile(r"\bRs\.?…?$")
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
    lo, hi = min(p["price"] for p in items), max(top_price(p) for p in items)
    return money(lo) if lo == hi else f"{money(lo)} – {money(hi)}"


def from_to(items: list[dict]) -> str:
    """'from Rs. 650 to Rs. 9,000', or 'for Rs. 3,500' when every price is the same. The top is the highest price
    shown, so a sedan poshish price counts."""
    lo, hi = min(p["price"] for p in items), max(top_price(p) for p in items)
    return f"for {money(lo)}" if lo == hi else f"from {money(lo)} to {money(hi)}"


def range_text(items: list[dict]) -> str:
    """'Rs. 650 to Rs. 9,000', or 'Rs. 3,500' when every price is the same (for use inside a sentence)."""
    lo, hi = min(p["price"] for p in items), max(top_price(p) for p in items)
    return money(lo) if lo == hi else f"{money(lo)} to {money(hi)}"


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
    """The bulb socket, or "" when the field holds a label such as "Universal" or "Bike", or when the item is not a
    bulb at all (seat covers, mats and covers keep a type such as "Custom Fit" in that field, audit CI-09)."""
    if (p.get("cat") or {}).get("fitment_mode", "part-size") != "part-size":
        return ""
    return "" if p.get("socket", "").strip().lower() in NOT_A_SOCKET else p["socket"].strip()


def socket_parts(p: dict) -> list[str]:
    """The sockets a kit is sold in, from its "socket" field: "H4 / H11 / 9005 / 9006" -> four items."""
    return [s.strip() for s in str(p.get("socket", "")).split("/") if s.strip()]


def card_fit_note(p: dict) -> str:
    """The fit line of a home page card, word for word what cardFitNote() in index.html writes when no car is
    picked, and what noteFor in scripts/test-storefront.js expects: change all three together. A kit sold per socket
    names every socket it is sold in, so nobody reads the start of its note ("H4, H11...") as the whole list; every
    other card shows the start of the shop's fitment note."""
    if p.get("fits_by_socket") is True:
        parts = socket_parts(p)
        sockets = ", ".join(parts[:-1]) + " or " + parts[-1] if len(parts) > 1 else "".join(parts)
        return f"Sold in {sockets} only: check your bulb socket"
    return ", ".join(x.strip() for x in p.get("cars", "").split(",")[:2]) + "..."


def type_of(p: dict) -> str:
    """For items that are not bulbs: the type label kept in the "socket" field ("5D Custom Molded"), or ""."""
    if socket_of(p) or (p.get("cat") or {}).get("fitment_mode", "part-size") == "part-size":
        return ""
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


@functools.lru_cache(maxsize=None)
def image_size(rel: str) -> tuple[int, int]:
    """Width and height in pixels of the repo picture 'rel' (JPG, PNG or WebP), read from the file's own header, for
    og:image:width and og:image:height. No picture library is needed for this."""
    data = (ROOT / rel).read_bytes()
    if data[:8] == b"\x89PNG\r\n\x1a\n":
        return int.from_bytes(data[16:20], "big"), int.from_bytes(data[20:24], "big")
    if data[:4] == b"RIFF" and data[8:12] == b"WEBP":
        kind = data[12:16]
        if kind == b"VP8X":
            return int.from_bytes(data[24:27], "little") + 1, int.from_bytes(data[27:30], "little") + 1
        if kind == b"VP8L":
            bits = int.from_bytes(data[21:25], "little")
            return (bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1
        if kind == b"VP8 ":
            return int.from_bytes(data[26:28], "little") & 0x3FFF, int.from_bytes(data[28:30], "little") & 0x3FFF
    if data[:2] == b"\xff\xd8":
        i = 2
        while i + 9 < len(data) and data[i] == 0xFF:
            marker = data[i + 1]
            if marker == 0xFF:  # a fill byte before the marker
                i += 1
                continue
            # A start-of-frame block holds the size (not C4, C8 and CC, which are tables).
            if 0xC0 <= marker <= 0xCF and marker not in (0xC4, 0xC8, 0xCC):
                return int.from_bytes(data[i + 7:i + 9], "big"), int.from_bytes(data[i + 5:i + 7], "big")
            i += 2 + int.from_bytes(data[i + 2:i + 4], "big")
    raise BuildError(f"{rel}: cannot read the picture's width and height (JPG, PNG or WebP expected)")


def og_image_tags(url: str, alt: str) -> str:
    """The og:image lines of a page, with the picture's real size and a text for it. 'url' is a picture of this site,
    as abs_url() gives it."""
    rel = unquote(url[len(SITE):]).lstrip("/")
    if not url.startswith(SITE + "/") or not exact_file(rel):
        raise BuildError(f"og:image {url}: not a picture file of this site")
    width, height = image_size(rel)
    return (f'\n  <meta property="og:image" content="{esc(url)}">'
            f'\n  <meta property="og:image:width" content="{width}">'
            f'\n  <meta property="og:image:height" content="{height}">'
            f'\n  <meta property="og:image:alt" content="{esc(alt)}">'
            '\n  <meta name="twitter:card" content="summary_large_image">'
            f'\n  <meta name="twitter:image" content="{esc(url)}">')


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


def preview_alt(p: dict) -> str:
    """The words for a product's first photo in og:image:alt, which only Google, Facebook, WhatsApp and screen readers
    read: the photo's own note in "image_alt" when there is one, else the heading name (display_name), never the
    catalogue name. On the product's own page and on a category or car page that shows this photo."""
    return (p.get("image_alt") or [""])[0].strip() or display_name(p)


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


def load_hjg() -> dict:
    """data/hjg-price-list.json as it is (an object, not a list). A missing file is an empty list of models."""
    if not HJG_PRICES.exists():
        return {"as_of": "", "models": []}
    try:
        data = json.loads(HJG_PRICES.read_text(encoding="utf-8"))
    except (OSError, ValueError) as e:
        raise BuildError(f"{HJG_PRICES.relative_to(ROOT)}: {e}")
    if not isinstance(data, dict) or not isinstance(data.get("models"), list):
        raise BuildError(f"{HJG_PRICES.relative_to(ROOT)}: expected {{\"as_of\": ..., \"models\": [...]}}")
    return data


def check_hjg(hjg: dict, products: list[dict]) -> list[str]:
    """The rules of HJG PRICE LIST above."""
    name = HJG_PRICES.name
    errors = [f"{name}: unknown field {k!r} (only as_of and models)" for k in hjg if k not in ("as_of", "models")]
    if not hjg["models"]:
        return errors
    if not re.fullmatch(r"\d{4}-\d{2}-\d{2}", str(hjg.get("as_of", ""))):
        errors.append(f"{name}: as_of must be the date of the rate list (YYYY-MM-DD)")
    else:
        try:
            date.fromisoformat(hjg["as_of"])
        except ValueError:
            errors.append(f"{name}: as_of is not a real date")
    by_id = {p.get("id"): p for p in products}
    codes = [m.get("code") if isinstance(m, dict) else None for m in hjg["models"]]
    if len(set(codes)) != len(codes):
        errors.append(f"{name}: a model code is listed twice")
    for m in hjg["models"]:
        if not isinstance(m, dict):
            errors.append(f"{name}: every model must be an object")
            continue
        ref = f"{name} {m.get('code', '?')}"
        for k in m:
            if k not in HJG_MODEL_FIELDS:
                errors.append(f"{ref}: unknown field {k!r}; this file is public and holds only "
                              f"{', '.join(HJG_MODEL_FIELDS)}")
        if not isinstance(m.get("code"), str) or not HJG_CODE_RE.fullmatch(m["code"]):
            errors.append(f"{ref}: code must be capital letters and digits joined by hyphens, as on the rate list")
        if not isinstance(m.get("type"), str) or not m["type"].strip() or re.search(r"\bRs\.?\s*\d", m["type"], re.I):
            errors.append(f"{ref}: type must say what the rate list calls the light, without a price")
        if m.get("unit") not in HJG_UNITS:
            errors.append(f"{ref}: unit must be one of {', '.join(HJG_UNITS)}")
        has_price, has_product = "price" in m, "product_id" in m
        if has_price == has_product:
            errors.append(f"{ref}: needs either price or product_id, never both (a model with a product page takes "
                          "its price from data/products.json)")
        elif has_price and (not isinstance(m["price"], int) or isinstance(m["price"], bool) or m["price"] <= 0):
            errors.append(f"{ref}: price must be a positive whole number of rupees")
        elif has_product:
            p = by_id.get(m["product_id"])
            if p is None or p.get("brand") != HJG_BRAND or p.get("price_sedan"):
                errors.append(f"{ref}: product_id must be a {HJG_BRAND} product in data/products.json with one price")
    return errors


SLUG_RE = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")


def text_errors(paragraphs, label: str) -> list[str]:
    """Written paragraphs (product "description", car "notes") are plain text and never carry a typed price: prices
    change in data/products.json and would go stale here (audit CI-01)."""
    if not isinstance(paragraphs, list) or not all(isinstance(x, str) and x.strip() for x in paragraphs):
        return [f"{label} must be a list of non-empty paragraphs"]
    return [f"{label} has a typed price; leave prices out of written text"
            for x in paragraphs if re.search(r"\bRs\.?\s*\d", x, re.I)]


def paragraphs_html(paragraphs: list[str]) -> str:
    return "".join(f'\n      <p class="written">{esc(x)}</p>' for x in paragraphs)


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
        if c.get("fitment_mode", "part-size") not in FITMENT_MODES:
            errors.append(f"categories.json {ck}: fitment_mode must be one of {', '.join(FITMENT_MODES)}")
        for g in category_guides(c):
            if not (isinstance(g, dict) and str(g.get("url", "")).startswith("/guides/") and g.get("label")):
                errors.append(f"categories.json {ck}: each guide needs a /guides/ url and a label")
        for item in c.get("faq", []):
            if not (isinstance(item, dict) and str(item.get("q", "")).strip() and str(item.get("a", "")).strip()):
                errors.append(f"categories.json {ck}: each faq item needs q and a")

    car_slugs = [m.get("slug") for m in cars]
    if len(set(car_slugs)) != len(car_slugs):
        errors.append("car-models.json: duplicate slug")
    for m in cars:
        if not (m.get("slug") and SLUG_RE.fullmatch(m["slug"]) and m.get("make") and m.get("model")
                and m.get("match") and all(isinstance(t, str) and t.strip() for t in m["match"])):
            errors.append(f"car-models.json {m.get('slug', '?')}: needs slug, make, model and a non-empty 'match' list")
        if m.get("body") not in CAR_BODIES:
            errors.append(f"car-models.json {m.get('slug', '?')}: body must be one of {', '.join(CAR_BODIES)}")
        errors += text_errors(m.get("notes", []), f"car-models.json {m.get('slug', '?')}: notes")

    by_seller = {s.get("seller_id") for s in sellers}
    by_category = set(keys)
    fitment_modes = {c.get("key"): c.get("fitment_mode", "part-size") for c in categories}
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
        errors += text_errors(p.get("description", []), f"{ref}: description")
        for item in p.get("faq") or []:
            if not (isinstance(item, dict) and str(item.get("q", "")).strip() and str(item.get("a", "")).strip()):
                errors.append(f"{ref}: each faq item needs q and a")
            else:
                errors += text_errors([item["a"]], f"{ref}: faq")
        for field in ("meta", "summary"):
            if field in p:
                if not (isinstance(p[field], str) and p[field].strip()):
                    errors.append(f"{ref}: {field} must be a non-empty string (or leave it out)")
                else:
                    errors += text_errors([p[field]], f"{ref}: {field}")
        v = p.get("video")
        if v is not None:
            if not (isinstance(v, dict) and all(isinstance(v.get(k), str) and v[k].strip()
                                                for k in ("file", "poster", "heading", "name", "text"))
                    and re.fullmatch(r"\d{4}-\d{2}-\d{2}", str(v.get("date", "")))
                    and isinstance(v.get("seconds"), int) and v["seconds"] > 0):
                errors.append(f"{ref}: video needs file, poster, heading, name, text, date (YYYY-MM-DD) and seconds")
            else:
                errors += text_errors([v["text"]], f"{ref}: video text")
                for k in ("file", "poster"):
                    if not (v[k].startswith("assets/videos/") and exact_file(v[k])):
                        errors.append(f"{ref}: video {k} must be a file in assets/videos/: {v[k]}")
                if exact_file(v["file"]) and (ROOT / v["file"]).stat().st_size > VIDEO_MAX_MB * 1024 * 1024:
                    errors.append(f"{ref}: the video is over {VIDEO_MAX_MB} MB, too heavy for phones")
        if p.get("status") == "active" and not p.get("description"):
            errors.append(f"{ref}: needs a written 'description' (a list of paragraphs, SEO audit 16 Dec 2026)")
        if "headline" in p and not (isinstance(p["headline"], str) and p["headline"].strip()):
            errors.append(f"{ref}: headline must be a non-empty string (or leave it out)")
        if "url_name" in p and not (isinstance(p["url_name"], str) and p["url_name"].strip()):
            errors.append(f"{ref}: url_name must be a non-empty string (or leave it out)")
        if "fits_by_socket" in p:
            if p["fits_by_socket"] is not True:
                errors.append(f"{ref}: fits_by_socket must be true (or leave it out)")
            elif (fitment_modes.get(p.get("category")) != "part-size"
                  or len({s.lower() for s in socket_parts(p)}) < 2
                  or any(s.lower() in NOT_A_SOCKET for s in socket_parts(p))):
                errors.append(f"{ref}: fits_by_socket is only for a bulb kit sold in two or more different sockets, written "
                              "in its 'socket' field as 'H4 / H11' (a category whose fitment_mode is part-size). A "
                              "kit that exists in one socket must not be shown for every car")
        if "no_warranty" in p and (p["no_warranty"] is not True or p.get("category") not in LED_WARRANTY_CATEGORIES):
            errors.append(f"{ref}: no_warranty must be true and is only for an LED light (or leave it out)")
        if "warranty_months" in p and (type(p["warranty_months"]) is not int or not 1 <= p["warranty_months"] <= 11
                                       or p.get("no_warranty") or p.get("category") not in LED_WARRANTY_CATEGORIES):
            errors.append(f"{ref}: warranty_months must be 1 to 11, only for an LED light without no_warranty (or leave "
                          "it out for the 1-year warranty)")
        if p.get("category") in LED_WARRANTY_CATEGORIES and isinstance(p.get("specs", []), list):
            for line in p.get("specs", []):
                if isinstance(line, str) and re.search(r"warrant", line, re.I):
                    errors.append(f"{ref}: remove the typed warranty spec {line!r}; the build adds "
                                  f"{LED_WARRANTY_LINE!r} to every LED light")
        if p.get("price_sedan") is not None and (not isinstance(p["price_sedan"], int) or isinstance(p["price_sedan"], bool)
                                                 or p["price_sedan"] <= p.get("price", 0)):
            errors.append(f"{ref}: price_sedan must be a whole number above price")
    return errors


def category_guides(c: dict) -> list[dict]:
    """The guides a category links to: "guides" (a list), or the older single "guide"."""
    guides = c.get("guides")
    if guides is None:
        guides = [c["guide"]] if c.get("guide") else []
    return guides if isinstance(guides, list) else [guides]


# ---------------------------------------------------------------------------------------------------------------
# The site model

class Site:
    """The catalogue with everything the templates need worked out once: live products, category, car and shop
    groupings, index flags and the delivery rule."""

    def __init__(self, products: list[dict], sellers: list[dict], categories: list[dict], cars: list[dict],
                 fee: int, free_from: int, hjg: dict | None = None):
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
            p["slug"] = f"{slugify(url_source(p))}-{p['id']}"
            p["url"] = f"/p/{p['slug']}/"
            p["car_slugs"] = []
            # CATEGORY LINES: the LED warranty is the last spec line; made-to-order terms are "notes".
            if p["category"] in LED_WARRANTY_CATEGORIES:
                p["specs"] = [s for s in p.get("specs", []) if s.strip()] + [warranty_line(p)]
            if made_to_order(p):
                p["notes"] = [MADE_TO_ORDER_LINE, MADE_TO_ORDER_RETURNS]
        self.by_url = {p["url"]: p for p in self.products}

        def by_category_then_price(p: dict) -> tuple:
            return cat_order[p["category"]], p["price"], p["id"]

        self.categories = []
        self.cat_by_key = cat_by_key
        for c in categories:
            c["items"] = sorted((p for p in self.products if p["category"] == c["key"]),
                                key=lambda p: (p["price"], p["id"]))
            c["url"] = f"/categories/{c['slug']}/"
            c["fitment_mode"] = c.get("fitment_mode", "part-size")
            if c["items"]:
                self.categories.append(c)
        self.live_by_id = {p["id"]: p for p in self.products}
        self.retired_names = [p["name"] for p in products if p["id"] not in self.live_by_id]
        # HJG PRICE LIST: each model with its price and, when it has a product page, that product. A model whose
        # product is not live is left out (its price is not typed in the list, and there is no page to send people to).
        hjg = hjg or {"as_of": "", "models": []}
        self.hjg_as_of = hjg.get("as_of", "")
        self.hjg = []
        for m in hjg["models"]:
            product = self.live_by_id.get(m["product_id"]) if "product_id" in m else None
            if "product_id" in m and product is None:
                continue
            self.hjg.append({"code": m["code"], "type": m["type"].strip(), "unit": m["unit"], "product": product,
                             "price": product["price"] if product else m["price"],
                             "name": f"{HJG_BRAND} {m['code']} {m['type'].strip()}"})
        self.hjg_by_code = {m["code"]: m for m in self.hjg}
        # Product FAQs and hand-written meta descriptions may carry price tokens, like the category texts.
        for p in self.products:
            where = f"data/products.json {p['sku']}"
            if p.get("faq"):
                p["faq"] = [{"q": self.fill(f["q"].strip(), where), "a": self.fill(f["a"].strip(), where)}
                            for f in p["faq"]]
            if p.get("meta"):
                p["meta"] = self.fill(p["meta"].strip(), where)
        for c in categories:
            # Prices in intros and FAQs (visible and in the FAQPage markup) come from the catalogue (audit CI-01).
            where = f"data/categories.json {c['key']}"
            c["intro"] = [self.fill(x.strip(), where) for x in c.get("intro", []) if x.strip()]
            c["faq"] = [{"q": self.fill(f["q"].strip(), where), "a": self.fill(f["a"].strip(), where)}
                        for f in c.get("faq", [])]
            # Plan 3.3 (decision 1): an AI draft counts only after the owner has read it and set intro_checked.
            c["index"] = (len(c["items"]) >= CATEGORY_INDEX_MIN_PRODUCTS and bool(c["intro"])
                          and c.get("intro_checked") is True)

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
            if m["items"]:
                self.cars.append(m)
        self.car_by_slug = {m["slug"]: m for m in self.cars}
        # Plan 3.3 and 3.7: a car page counts only the items listed for a few car models. Items for most cars (any car,
        # universal, or listed for more than half of the car pages) go in a separate block and do not count.
        for p in self.products:
            listed = len([s for s in p["car_slugs"] if s in self.car_by_slug])
            p["for_most_cars"] = bool(ANY_CAR_RE.search(p.get("cars", ""))
                                      or (self.cars and listed > CAR_SPECIFIC_MAX_SHARE * len(self.cars)))
        for m in self.cars:
            m["specific"] = [p for p in m["items"] if not p["for_most_cars"]]
            m["broad"] = [p for p in m["items"] if p["for_most_cars"]]
            m["cats"] = [c for c in self.categories if any(p["category"] == c["key"] for p in m["items"])]
            m["specific_cats"] = [c for c in self.categories if any(p["category"] == c["key"] for p in m["specific"])]
            # 8 Dec: index as before (all listed items count, incl. the "for most cars" block) so car pages that already
            # bring Google visitors stay in Google; switch to m["specific"] once car x category pages exist (plan 3.7).
            m["index"] = (len(m["items"]) >= CAR_INDEX_MIN_PRODUCTS
                          and len(m["cats"]) >= CAR_INDEX_MIN_CATEGORIES)
        for p in self.products:
            p["car_slugs"] = [s for s in p["car_slugs"] if s in self.car_by_slug]
            universal = bool(UNIVERSAL_FIT_RE.search(p.get("cars", ""))) and p["category"] != "motorcycle_leds"
            p["fit"] = "listed" if p["car_slugs"] else ("universal" if universal else "other")
            if p["car_slugs"] and universal:
                p["fit"] = "universal"
            if p.get("fits_by_socket") is True:  # sold per socket: the home page shows it for every car a visitor picks
                p["fit"] = "socket"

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

    # Prices written into hand-written text (categories.json intros and FAQs) come from the catalogue.
    TOKEN_RE = re.compile(r"\{(price|name|url|range|from|count|delivery_rule|hjg)(?::([A-Za-z0-9_]+))?\}")
    TYPED_PRICE_RE = re.compile(r"\bRs\.?\s*\d", re.I)

    def live_product(self, ref: str, where: str) -> dict:
        p = self.live_by_id.get(int(ref)) if ref.isdigit() else None
        if p is None:
            raise BuildError(f"{where}: product {ref} is not a live product (inactive, paused shop or unknown id); "
                             "remove it from the text")
        return p

    def live_category(self, key: str, where: str) -> dict:
        c = self.cat_by_key.get(key)
        if c is None or not c.get("items"):
            raise BuildError(f"{where}: category {key!r} has no live products")
        return c

    def hjg_value(self, ref: str, where: str) -> str:
        """A fact of the LIU HJG price list: "from" and "to" (its lowest and highest price), "count" (how many models),
        "as_of" (the date of the rate list, in words) or a model code (that model's price)."""
        if not self.hjg:
            raise BuildError(f"{where}: uses the LIU HJG price list, but {HJG_PRICES.name} has no models")
        if ref in ("from", "to"):
            return money((min if ref == "from" else max)(m["price"] for m in self.hjg))
        if ref == "count":
            return str(len(self.hjg))
        if ref == "as_of":
            d = date.fromisoformat(self.hjg_as_of)
            return f"{d.day} {d.strftime('%B')} {d.year}"
        if ref not in self.hjg_by_code:
            raise BuildError(f"{where}: {ref!r} is not a model in {HJG_PRICES.name}")
        return money(self.hjg_by_code[ref]["price"])

    def fill(self, text: str, where: str) -> str:
        """Replace {price:1001}, {name:1001}, {url:1001}, {range:headlights}, {count:headlights}, {delivery_rule} and
        {hjg:from}, {hjg:to}, {hjg:count} with today's values. Typed rupee amounts are refused, so a price can never
        go stale again."""
        if self.TYPED_PRICE_RE.search(text):
            raise BuildError(f"{where}: typed price in {text[:70]!r}...; write {{price:<id>}} or {{range:<category>}} "
                             "so the build fills it from data/products.json")
        for name in self.retired_names:
            if name.lower() in text.lower():
                raise BuildError(f"{where}: names the product {name!r}, which is not live")

        def value(m: re.Match) -> str:
            kind, ref = m.group(1), m.group(2) or ""
            if kind == "delivery_rule":
                return self.delivery_fee_rule()
            if kind == "hjg":
                return self.hjg_value(ref, where)
            if kind in ("price", "name", "url"):
                p = self.live_product(ref, where)
                return {"price": price_text(p), "name": p["name"], "url": p["url"]}[kind]
            c = self.live_category(ref, where)
            if kind == "from":  # the lowest price in the category
                return money(min(p["price"] for p in c["items"]))
            return range_text(c["items"]) if kind == "range" else str(len(c["items"]))

        out = self.TOKEN_RE.sub(value, text)
        if "{" in out or "}" in out:
            raise BuildError(f"{where}: unknown {{...}} token in {text[:70]!r}...")
        return out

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

    def shipping_details(self, price: int, handling: tuple[int, int] = HANDLING_DAYS) -> dict:
        """Offer.shippingDetails for one item (contract 8): free from the threshold, else the per-shop fee. A
        made-to-order item passes its own handling time (the days until it is ready to send)."""
        return {
            "@type": "OfferShippingDetails",
            "shippingRate": {"@type": "MonetaryAmount", "value": self.fee_for(price), "currency": "PKR"},
            "shippingDestination": {"@type": "DefinedRegion", "addressCountry": "PK"},
            "deliveryTime": {
                "@type": "ShippingDeliveryTime",
                "handlingTime": {"@type": "QuantitativeValue", "minValue": handling[0],
                                 "maxValue": handling[1], "unitCode": "DAY"},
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


def social_links() -> list[tuple[str, str]]:
    """(name, address) of every profile in SOCIAL_PROFILES, for the "Follow us" row."""
    links = []
    for url in SOCIAL_PROFILES:
        host = url.split("/")[2].removeprefix("www.")
        if host not in SOCIAL_NAMES:
            raise BuildError(f"SOCIAL_PROFILES: {url} has no name in SOCIAL_NAMES")
        links.append((SOCIAL_NAMES[host], url))
    return links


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
    follow = " · ".join(f'<a href="{url}" target="_blank" rel="noopener">{name}</a>' for name, url in social_links())
    return f"""  <footer class="seo-footer">
    <div class="wrap">
      <p><strong>Categories:</strong> {cats}</p>
      <p><strong>Cars:</strong> {cars}</p>
      <p><strong>Help:</strong> {" · ".join(help_links)}</p>{guides_line}
      <p><strong>Follow us:</strong> {follow}</p>
      <p>© {site.year} CarInterior.pk · Cash on delivery across Pakistan</p>
    </div>
  </footer>"""


def policy_line(site: Site, items: list[dict] | None = None) -> str:
    """One line of the buying promises with links to the policies (decisions 2, 3, 4 and 6). A page whose items are
    all made to order (a seat cover page, the seat covers category) gets the made-to-order terms in its place. A page
    that lists made-to-order items next to others keeps the general line and gets the exception under it."""
    if items and all(made_to_order(p) for p in items):
        ready = (f'<a href="/policies/shipping/">{esc(MADE_TO_ORDER_LINE)}</a>' if site.has_policy("shipping")
                 else esc(MADE_TO_ORDER_LINE))
        link = ' <a href="/policies/returns/">Returns policy</a>' if site.has_policy("returns") else ""
        return (f'<p class="policy-line">Cash on delivery · {ready}</p>'
                f'<p class="policy-line">{esc(MADE_TO_ORDER_RETURNS)}{link}</p>')
    parts = []
    dispatch = f"Cash on delivery, dispatch in {HANDLING_DAYS[0]}–{HANDLING_DAYS[1]} business days"
    parts.append(f'<a href="/policies/shipping/">{dispatch}</a>' if site.has_policy("shipping") else dispatch)
    returns = f"{RETURN_DAYS}-day returns"
    parts.append(f'<a href="/policies/returns/">{returns}</a>' if site.has_policy("returns") else returns)
    parts.append("Right fit or free exchange")
    line = f'<p class="policy-line">{" · ".join(parts)}</p>'
    if items and any(made_to_order(p) for p in items):
        line += f'\n    <p class="policy-line">{esc(MADE_TO_ORDER_EXCEPTION)}</p>'
    return line


TITLE_MAX = 60  # Google shows about 60 characters of a title; longer ones are cut off with "..."
DESC_MAX = 155  # and about 155 characters of a meta description
DESC_MIN = 120  # shorter descriptions waste the snippet; the build fails below this
# A full stop that ends a sentence: not the one in "Rs." or "No." (keywords.md finding F: descriptions were cut at
# "...free from Rs.").
SENTENCE_END_RE = re.compile(r"(?<!\bRs)(?<!\bNo)\.(?=\s|$)")
# Marketing words a product title may lose so that "Price in Pakistan" still fits (the H1 keeps the full name).
TITLE_FILLER_RE = re.compile(r"\s+(?:High[- ]Power|High[- ]Performance|Super Bright|Ultra Bright|Luxury)\b", re.I)


def product_title(name: str) -> str:
    """The shortest-loss product title that fits TITLE_MAX: drop the site name, then the "(...)" part of the name,
    then marketing words such as "High Power", then what follows "with", "in", "for", "–" or "&" (so
    "... Price in Pakistan" stays when it can)."""
    short = re.sub(r"\s*\([^)]*\)", "", name).strip(" –-,")
    lean, lean_short = TITLE_FILLER_RE.sub("", name).strip(), TITLE_FILLER_RE.sub("", short).strip(" –-,")
    head = short
    for m in reversed(list(re.finditer(r" (?:with|in|for|–|&) ", short))):
        if len(short[:m.start()].split()) >= 3 and len(f"{short[:m.start()]} Price in Pakistan") <= TITLE_MAX:
            head = short[:m.start()]
            break
    for t in (f"{name} Price in Pakistan | CarInterior.pk", f"{name} Price in Pakistan",
              f"{short} Price in Pakistan | CarInterior.pk", f"{short} Price in Pakistan",
              f"{lean} Price in Pakistan", f"{lean_short} Price in Pakistan",
              f"{head} Price in Pakistan",
              f"{name} | CarInterior.pk", f"{short} | CarInterior.pk", name, short):
        if len(t) <= TITLE_MAX:
            return t
    return short[:TITLE_MAX].rsplit(" ", 1)[0].rstrip(",;:–- ")


def fit_title(title: str) -> str:
    """Drop the " | CarInterior.pk" ending from a title that is too long with it."""
    end = " | CarInterior.pk"
    if len(title) > TITLE_MAX and title.endswith(end):
        return title[: -len(end)]
    return title


def fit_desc(desc: str) -> str:
    """Cut a meta description to DESC_MAX: at the last full sentence if that keeps DESC_MIN+ characters, else at a
    word. "Rs." is not a sentence end, the cut never leaves "Rs." or "Rs" as the last word, and it never ends inside
    a bracket ("... (free from Rs. 3,000 per…"): then it drops the clause that opens the bracket."""
    if len(desc) <= DESC_MAX:
        return desc
    cut = desc[:DESC_MAX]
    ends = [m.end() for m in SENTENCE_END_RE.finditer(cut)]
    if ends and ends[-1] >= DESC_MIN:
        return cut[: ends[-1]]
    cut = cut[: DESC_MAX - 1]
    if cut.count("(") > cut.count(")"):
        start = cut.rfind("(")
        clause = max(cut.rfind(", ", 0, start), cut.rfind(": ", 0, start))
        cut = cut[: clause if clause >= DESC_MIN else start] + " "
    words = cut.rsplit(" ", 1)[0].split(" ")
    while words and re.fullmatch(r"(?:from|to|for|and|Rs\.?|[\d,]+)", words[-1].rstrip(",;:–-")):
        words.pop()  # never end on "from Rs." or a bare number
    return " ".join(words).rstrip(",;:–- ") + "…"


def page_shell(site: Site, *, path: str, kind: str, title: str, desc: str, body: str, index: bool,
               og_type: str = "website", og_image: str = "", og_alt: str = "", schema: list[dict] | None = None,
               head_meta: str = "", track: str = "") -> dict:
    """The whole page. head_meta goes with the other meta tags; track runs after js/tracking.js has loaded. og_image
    is the picture a shared link shows and og_alt the words for it."""
    canonical = SITE + path
    robots = ROBOTS_INDEX if index else ROBOTS_NOINDEX
    title, desc = fit_title(title), fit_desc(desc)
    if og_image:
        og = og_image_tags(og_image, og_alt)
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
        <p>{price_text(p)}</p>
      </article>"""


def price_table(items: list[dict], caption_col: str = "Type") -> str:
    """A price list built from the catalogue: product (linked), socket or type, and the price (both prices for
    poshish). Used on category pages and in the guides' TABLE regions. No "which cars" column: the fitment notes are
    not checked per model yet (keywords.md), so a table never pairs a socket with a car."""
    def kind(p: dict) -> str:
        return socket_of(p) or type_of(p) or "–"

    head = (f'<tr><th scope="col">Product</th><th scope="col">{esc(caption_col)}</th>'
            '<th scope="col" class="num">Price</th></tr>')
    rows = "".join(
        f'\n        <tr><td><a href="{p["url"]}">{esc(p["name"])}</a></td><td>{esc(kind(p))}</td>'
        f'<td class="num">{price_text(p, "<br>")}</td></tr>'
        for p in items)
    return f"""<table class="price-list">
      <thead>{head}</thead>
      <tbody>{rows}
      </tbody>
    </table>"""


def guides_for(categories: list[dict]) -> list[tuple[str, str]]:
    """(url, label) of the guides these categories link to, without repeats, only guides that exist."""
    seen, out = set(), []
    for c in categories:
        for g in category_guides(c):
            if g["url"] not in seen and (ROOT / g["url"].lstrip("/") / "index.html").is_file():
                seen.add(g["url"])
                out.append((g["url"], g["label"]))
    return out


def guides_line(guides: list[tuple[str, str]], label: str = "Buying guide") -> str:
    if not guides:
        return ""
    links = " · ".join(f'<a href="{esc(url)}">{esc(text)}</a>' for url, text in guides)
    return f'\n    <p class="policy-line"><strong>{esc(label if len(guides) == 1 else label + "s")}:</strong> {links}</p>'


def link_list(links: list[tuple[str, str, str]]) -> str:
    """A row of links, each followed by a short note such as a product count: [(url, text, note), ...]."""
    items = "".join(f'<li><a href="{esc(url)}">{esc(text)}</a>{esc(note)}</li>' for url, text, note in links)
    return f'<ul class="link-list">{items}</ul>'


# Only used by the product page: the video keeps its 9:16 shape and a phone-size width on every screen.
VIDEO_CSS = ('\n  <style>.product-video video{display:block;width:100%;max-width:360px;height:auto;aspect-ratio:9/16;'
             'border-radius:18px;background:#0a0a0a;margin:0.75rem 0 1.25rem}</style>')


def video_block(p: dict, canonical: str) -> tuple[str, dict | None]:
    """The product video (HTML and its VideoObject), or ("", None). preload="none": until a visitor presses play the
    page loads only the cover picture."""
    v = p.get("video")
    if not v:
        return "", None
    poster, file = "/" + quote(v["poster"]), "/" + quote(v["file"])
    html_block = f"""
      <h2>{esc(v['heading'])}</h2>
      <p class="written">{esc(v['text'])}</p>
      <div class="product-video"><video controls playsinline preload="none" width="720" height="1280" poster="{esc(poster)}" aria-label="{esc(v['name'])}"><source src="{esc(file)}" type="video/mp4"></video></div>"""
    minutes, seconds = divmod(v["seconds"], 60)
    return html_block, {
        "@type": "VideoObject",
        "@id": canonical + "#video",
        "name": v["name"],
        "description": v["text"],
        "thumbnailUrl": [SITE + poster],
        "contentUrl": SITE + file,
        "uploadDate": f"{v['date']}T00:00:00+05:00",
        "duration": f"PT{minutes}M{seconds}S",
        "inLanguage": "ur",
    }


# Categories a buyer looks at together. They come after the product's own category in "Related products" (26 Dec 2026:
# the only fog light showed seat covers and headlight kits, picked by price).
SISTER_CATEGORIES = {
    "fog_lights": ("offroad_lights", "projectors"),
    "offroad_lights": ("fog_lights",),
    "projectors": ("fog_lights",),
    "motorcycle_leds": ("offroad_lights",),
}


def related_products(site: Site, p: dict, limit: int = 4) -> list[dict]:
    """Same category first (closest price), then its sister categories, then products for the same cars, then the
    rest. Always the same result for the same data."""
    others = [q for q in site.products if q is not p]

    def closeness(q: dict) -> tuple:
        return abs(q["price"] - p["price"]), q["id"]

    same_cat = sorted((q for q in others if q["category"] == p["category"]), key=closeness)
    sisters = sorted((q for q in others if q["category"] in SISTER_CATEGORIES.get(p["category"], ())), key=closeness)
    same_car = sorted((q for q in others if q["category"] != p["category"] and q not in sisters
                       and set(q["car_slugs"]) & set(p["car_slugs"])), key=closeness)
    rest = sorted((q for q in others if q not in same_cat and q not in sisters and q not in same_car), key=closeness)
    return (same_cat + sisters + same_car + rest)[:limit]


def pad_desc(desc: str, extras: list[str]) -> str:
    """Add short sentences from 'extras' until the description reaches DESC_MIN characters, skipping any that would
    push it past DESC_MAX."""
    for extra in extras:
        if len(desc) >= DESC_MIN:
            break
        extra = extra.strip().rstrip(".")
        if extra and len(desc) + len(extra) + 2 <= DESC_MAX:
            desc = f"{desc} {capitalise(extra)}."
    return desc


def product_meta_description(site: Site, p: dict) -> str:
    """Name, price and delivery, then the fit: the car models the shop names (as many as fit in DESC_MAX), "most car
    models" for items listed for most cars, or the socket. A product with a hand-written "meta" uses that."""
    if p.get("meta"):
        return pad_desc(p["meta"], [site.delivery_short()])
    if site.is_free(p["price"]):
        buy = f"{price_text(p)} with free delivery and cash on delivery across Pakistan."
    elif site.free_from > 0:
        buy = (f"{money(p['price'])}, cash on delivery across Pakistan, {money(site.fee)} delivery "
               f"(free from {money(site.free_from)} per shop).")
    else:
        buy = f"{money(p['price'])}, cash on delivery across Pakistan, {money(site.fee)} delivery per shop."
    lead = f"{display_name(p)}: {buy}"
    if len(lead) > DESC_MAX:  # keep the whole price and delivery sentence: shorten the name, not the delivery terms
        short = re.sub(r"\s*\([^)]*\)", "", display_name(p)).split(" – ")[0].strip(" –-,")
        lead = f"{short}: {buy}"
    models = [site.car_by_slug[s]["model"] for s in p["car_slugs"]]
    if models and not p.get("for_most_cars"):
        fit = ""
        for k in (4, 3, 2, 1):
            fit = f" Listed for {first_words(models, k)}."
            if len(lead + fit) <= DESC_MAX:
                break
    elif models:
        fit = " Listed for most car models."
    elif socket_of(p):
        fit = f" {socket_of(p)} socket."
    else:
        fit = ""
    return pad_desc(lead + fit, p.get("specs", []))


def product_summary(p: dict) -> str:
    """Product description for markup, built only from what the page shows (name, category, socket or type, specs).
    Only bulbs have a socket (audit CI-09). A written description, shown on the page, is used as it is."""
    if p.get("description"):
        return " ".join(p["description"])
    socket, kind_label = socket_of(p), type_of(p)
    kind = capitalise(p["cat"]["one"]) + (f" for the {socket} socket." if socket else
                                          (f", {kind_label}." if kind_label else "."))
    specs = "; ".join(s.strip() for s in p.get("specs", []) if s.strip())
    return " ".join(x for x in (f"{display_name(p)}.", kind, f"{specs}." if specs else "") if x)


def product_offer(site: Site, p: dict, canonical: str) -> dict:
    """One Offer, or for poshish (a hatchback and a sedan price) an AggregateOffer from the hatchback to the sedan
    price (audit CI-15). AggregateOffer is a kind of Offer, so seller, shipping and returns stay on it."""
    shop = p["shop"]
    offer = {
        "@type": "Offer",
        "url": canonical,
        "sku": p["sku"],
        "priceCurrency": "PKR",
        "price": p["price"],
        "availability": "https://schema.org/InStock",
        "itemCondition": "https://schema.org/NewCondition",
        "seller": {"@type": "Organization", "@id": SITE + shop["url"] + "#store", "name": shop["name"],
                   "url": SITE + shop["url"]},
        "shippingDetails": site.shipping_details(p["price"],
                                                 MADE_TO_ORDER_DAYS if made_to_order(p) else HANDLING_DAYS),
        "hasMerchantReturnPolicy": NO_RETURN_POLICY if made_to_order(p) else OFFER_RETURN_POLICY,
    }
    if p.get("price_sedan"):
        offer["@type"] = "AggregateOffer"
        del offer["price"]
        offer = {**{k: offer[k] for k in ("@type", "url", "sku", "priceCurrency")},
                 "lowPrice": p["price"], "highPrice": p["price_sedan"], "offerCount": 2,
                 **{k: v for k, v in offer.items() if k not in ("@type", "url", "sku", "priceCurrency")}}
    return offer


# Product pages carry form buttons, not links (audit CI-14); the home stylesheet is not loaded there, so the buttons
# get the font and border the .btn-* link styles assume.
BUTTON_CSS = ('\n  <style>button.btn-primary,button.btn-secondary{font:inherit;cursor:pointer}'
              'button.btn-primary{border:0}form.add-form{display:inline-flex;margin:0}</style>')


def add_to_cart_form(p: dict) -> str:
    """Add to cart without a crawlable /?add= link (audit CI-14): a GET form to the home page, which adds the item from
    its ?add= parameter as before. It works without JavaScript, and robots.txt keeps /?add= out of Google."""
    return (f'<form class="add-form" action="/" method="get"><input type="hidden" name="add" value="{esc(p["sku"])}">'
            f'<button class="btn-primary" type="submit">Add to cart</button></form>')


# The share row under the buttons of a product page (26 Dec 2026): one quiet line that wraps on a phone. The button
# has a fixed least width (room for its longest text, "Could not copy") and .share-status is hidden from the eye, so
# nothing on the page moves when the button's words change.
SHARE_CSS = ('\n  <style>.share-row{color:var(--muted);font-size:0.92rem;margin:-0.5rem 0 1.25rem}'
             '.share-row button{font:inherit;color:var(--ink);background:none;border:0;padding:0;cursor:pointer;'
             'min-width:7.5em;text-align:left;white-space:nowrap;'
             'text-decoration:underline;text-decoration-color:var(--lime);text-decoration-thickness:3px;'
             'text-underline-offset:3px}.share-row button:hover{background:var(--lime)}'
             '.share-row button:focus-visible{outline:2px solid var(--ink);outline-offset:2px}'
             '.share-status{position:absolute;width:1px;height:1px;margin:-1px;padding:0;overflow:hidden;'
             'clip:rect(0,0,0,0);white-space:nowrap;border:0}</style>')
# "Copy link" needs a script, so it is hidden until the script has run; the WhatsApp link works without one. The
# script sends nothing anywhere. Inline scripts are allowed by the site's Content-Security-Policy (vercel.json).
# After a press the button's own words say what happened for 2 seconds ("Link copied" or "Could not copy"), then
# "Copy link" again. The same words go to .share-status (aria-live), which only a screen reader reads.
SHARE_JS = """<script>(function () {
        var part = document.querySelector("[data-copy-part]"), button = part && part.querySelector("button");
        var status = document.querySelector(".share-status"), timer;
        if (!button || !status) return;
        var label = button.textContent;
        part.hidden = false;
        function say(text) {
          button.textContent = text;
          status.textContent = text;
          clearTimeout(timer);
          timer = setTimeout(function () { button.textContent = label; status.textContent = ""; }, 2000);
        }
        function oldCopy(text) {
          var box = document.createElement("textarea"), ok = false;
          box.value = text;
          box.setAttribute("readonly", "");
          box.style.position = "fixed";
          box.style.opacity = "0";
          document.body.appendChild(box);
          box.select();
          try { ok = document.execCommand("copy"); } catch (e) {}
          document.body.removeChild(box);
          return ok;
        }
        button.addEventListener("click", function () {
          var link = button.getAttribute("data-copy-link");
          function fallback() { say(oldCopy(link) ? "Link copied" : "Could not copy"); }
          if (navigator.clipboard && navigator.clipboard.writeText) {
            navigator.clipboard.writeText(link).then(function () { say("Link copied"); }, fallback);
          } else fallback();
        });
      })();</script>"""


def share_row(p: dict, heading: str, canonical: str) -> str:
    """"Share on WhatsApp" and "Copy link" for a product page. The WhatsApp link carries no phone number, so it opens
    the visitor's own chat list with the product's name, price and address as the message. data-wa-wired keeps
    js/tracking.js from counting a press as a "Contact" (it skips links that carry it): neither control sends a
    tracking event."""
    price = ("from " if p.get("price_sedan") else "") + money(p["price"])
    text = quote(f"{heading}, {price}: {canonical}", safe="")
    return f"""<p class="share-row"><a href="https://wa.me/?text={text}" target="_blank" rel="noopener" data-wa-wired="1">Share on WhatsApp</a><span data-copy-part hidden> · <button type="button" data-copy-link="{esc(canonical)}">Copy link</button></span><span class="share-status" role="status" aria-live="polite"></span></p>
      {SHARE_JS}"""


def product_page(site: Site, p: dict) -> dict:
    cat, shop = p["cat"], p["shop"]
    canonical = SITE + p["url"]
    # One name for Google (26 Dec 2026): the H1, the title, the breadcrumb, the Product markup, the product feed,
    # the ItemList entries of category and car pages, the picture sitemap and og:image:alt (preview_alt) all carry
    # display_name(p). The catalogue "name" stays on cards, in lists, in the cart and in orders.
    heading = display_name(p)
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), (cat["name"], cat["url"]), (heading, p["url"])])
    title = product_title(heading)
    desc = product_meta_description(site, p)
    images = [abs_url(image_src(img)) for img in p["images"]]

    product = {
        "@type": "Product",
        "@id": canonical + "#product",
        "name": heading,
        "sku": str(p["id"]),
    }
    # Decision 12 (audit CI-08): a brand only when it is printed on the box. No mpn: the shop's code is not a
    # manufacturer part number (it is already Offer.sku).
    if p.get("brand"):
        product["brand"] = {"@type": "Brand", "name": p["brand"]}
    product.update({
        "image": images,
        "description": product_summary(p),
        "category": cat["name"],
        "offers": product_offer(site, p, canonical),
    })

    specs = [esc(s) for s in p.get("specs", []) if s.strip()]
    # Facts table. "spec_table" in data/products.json is optional: {"Colour temperature": "6000K", ...}, filled only
    # with figures the shop has confirmed (they are printed as given). A socket row only for bulbs (audit CI-09).
    rows = [("Category", cat["name"])]
    if socket_of(p):
        rows.append(("Socket", socket_of(p)))
    elif type_of(p):
        rows.append(("Type", type_of(p)))
    if p.get("brand"):
        rows.append(("Brand", p["brand"]))
    if p.get("price_sedan"):
        rows += [("Hatchback price", money(p["price"])), ("Sedan price", money(p["price_sedan"]))]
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
    fitment += f"\n      <p>{MADE_TO_ORDER_FIT_LINE if made_to_order(p) else RIGHT_FIT_LINE}</p>"

    about_html = f"\n      <h2>About this item</h2>{paragraphs_html(p['description'])}" if p.get("description") else ""

    video_html, video_ld = video_block(p, canonical)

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

    # "faq" in data/products.json is optional: [{"q": ..., "a": ...}], shown on the page and in its FAQPage markup.
    faqs = p.get("faq") or []
    faq_section = f"\n      {faq_html(faqs)}" if faqs else ""

    # Guides for this category (audit CI-07: product pages linked to no guide).
    guide_links = guides_for([cat])
    guide_html = ""
    if guide_links:
        guide_html = f"""
      <h2>Buying {'guide' if len(guide_links) == 1 else 'guides'}</h2>
      {link_list([(url, label, "") for url, label in guide_links])}"""

    wa = whatsapp_number()
    if wa:
        ask = f"Assalam o Alaikum, I have a question about {p['name']} (item no. {p['id']})."
        # No number in the page (owner rule above): js/tracking.js builds the wa.me link from js/config.js on click.
        # A button, not a link: the old href to /?sku= was a crawlable home-page parameter URL (audit CI-14).
        ask_link = (f'<button class="btn-secondary" type="button" '
                    f'data-wa-order data-wa-text="{esc(ask)}" data-product="{esc(p["name"])}" '
                    f'data-sku="{esc(p["sku"])}" data-price="{p["price"]}">Ask on WhatsApp</button>')
    else:
        subject = quote(f"Question about item {p['id']} ({p['sku']})")
        ask_link = f'<a class="btn-secondary" href="mailto:{EMAIL}?subject={subject}">Email support</a>'

    bar_price = f"From {money(p['price'])}" if p.get("price_sedan") else money(p["price"])
    body = f"""
    {crumb_html}
    <article>
      <h1>{esc(heading)}</h1>
      <p class="lead">{price_text(p)} · Cash on delivery · {esc(site.delivery_long(p['price']))}</p>
      <p class="sold-by">Sold &amp; delivered by <a href="{shop['url']}">{esc(shop['name'])}</a>, {esc(shop['city'])}</p>
      <figure class="hero-img">{picture(p['images'][0], "full", photo_alt(p, 0), 800, 800, "eager", priority=True)}</figure>
      <div class="cta-row">
        {add_to_cart_form(p)}
        {ask_link}
      </div>
      {share_row(p, heading, canonical)}
      {policy_line(site, [p])}{about_html}{video_html}
      <h2>Specifications</h2>
      <ul class="specs">{"".join(f"<li>{s}</li>" for s in specs)}</ul>
      {spec_table}
      <h2>Fitment</h2>
      {fitment}{faq_section}{guide_html}{more_photos}{related_html}
      <p>Questions about this item? Email <a href="mailto:{EMAIL}">{EMAIL}</a> and quote item no. {p['id']}.</p>
    </article>
    <div class="buy-bar">
      <span>{bar_price}</span>
      {add_to_cart_form(p)}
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
                 '\n  <meta property="product:price:currency" content="PKR">' + BUTTON_CSS + SHARE_CSS
                 + (VIDEO_CSS if video_ld else ""))
    track = ('\n  <script>window.CarInteriorTracking && CarInteriorTracking.metaTrack("ViewContent", '
             + view + ");</script>")
    return page_shell(site, path=p["url"], kind="product", title=title, desc=desc, body=body, index=True,
                      og_type="product", og_image=images[0],
                      og_alt=preview_alt(p), head_meta=head_meta,
                      schema=[crumb_ld, product] + ([video_ld] if video_ld else [])
                      + ([faq_ld(faqs)] if faqs else []),
                      track=track)


def collection_ld(path: str, name: str, desc: str) -> dict:
    return {"@type": "CollectionPage", "@id": SITE + path, "url": SITE + path, "name": name, "description": desc,
            "isPartOf": {"@id": f"{SITE}/#website"}}


def itemlist_ld(items: list[dict]) -> dict:
    """Build an ItemList schema node for product listings on category and car pages. Each entry carries the heading
    name of its product page (one name for Google); the cards and tables a visitor sees keep the catalogue name."""
    return {
        "@type": "ItemList",
        "numberOfItems": len(items),
        "itemListElement": [
            {"@type": "ListItem", "position": i + 1, "url": SITE + p["url"], "name": display_name(p)}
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
    where = f"data/categories.json {c['key']}"
    title = f"{site.fill(c['title'], where)} | CarInterior.pk"
    if c.get("meta"):
        # Hand-written with the words people search (audit CI-05); prices through {range:...} tokens.
        desc = pad_desc(site.fill(c["meta"].strip(), where), [site.delivery_short()])
    else:
        desc = pad_desc(f"{count} {from_to(items)} from {shop_count}. Cash on delivery across Pakistan; "
                        f"{site.delivery_short()}.", [])
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Categories", "/categories/"), (c["name"], c["url"])])
    cards = "".join(grid_card(p, eager=i < 4) for i, p in enumerate(items))

    intro = ""
    if c["intro"]:
        paras = "\n    ".join(f"<p>{esc(x)}</p>" for x in c["intro"])
        intro = f"""
    <h2>How to choose {esc(c['many'])}</h2>
    {paras}"""

    # The price list as a table, from the catalogue (audit CI-05: a price band on every category page).
    kind_col = "Socket" if c["fitment_mode"] == "part-size" else "Type"
    prices = f"""
    <h2>{esc(c.get('price_heading') or capitalise(in_sentence(c['name'])) + ' price list')}</h2>
    {price_table(items, kind_col)}"""

    # Optional hand-written parts (16 Dec 2026): "answer", one short paragraph above the products, and "sections"
    # after the price list, each with an "h2" and any of "text" (paragraphs), "list" (bullets), "links" ([url, label]).
    answer = f"\n    <p class=\"answer\">{esc(site.fill(c['answer'], where))}</p>" if c.get("answer") else ""
    sections = ""
    for s in c.get("sections", []):
        sections += f"\n    <h2>{esc(site.fill(s['h2'], where))}</h2>"
        sections += "".join(f'\n    <p class="written">{esc(site.fill(x, where))}</p>' for x in s.get("text", []))
        if s.get("list"):
            sections += '\n    <ul class="specs">' + "".join(f"<li>{esc(site.fill(x, where))}</li>" for x in s["list"]) + "</ul>"
        if s.get("links"):
            sections += "\n    " + link_list([(site.fill(u, where), label, "") for u, label in s["links"]])

    car_counts = [(m, sum(1 for p in m["items"] if p["category"] == c["key"])) for m in site.cars]
    car_links = [(m["url"], m["name"], f" ({n})") for m, n in car_counts if n]
    shop_by_car = ""
    if car_links:
        shop_by_car = f"""
    <h2>Shop by car</h2>
    {link_list(car_links)}"""
    siblings = [(o["url"], o["name"], f" ({len(o['items'])})") for o in site.categories if o is not c]

    # Buying guides (one or more, categories.json "guides") and the FAQ section.
    guide_html = guides_line(guides_for([c]))
    faqs = c["faq"]
    faq_section = f"\n    {faq_html(faqs)}" if faqs else ""

    body = f"""
    {crumb_html}
    <h1>{esc(c['h1'])}</h1>
    <p class="lead">{esc(capitalise(count))} {from_to(items)}, from {shop_count}. {esc(site.delivery_rule())}</p>{answer}
    <div class="grid">{cards}
    </div>{prices}{sections}{intro}{guide_html}{shop_by_car}
    <h2>Other categories</h2>
    {link_list(siblings)}
    {policy_line(site, items)}{faq_section}
"""
    og = abs_url(image_src(items[0]["images"][0]))
    schema_nodes = [crumb_ld, collection_ld(c["url"], c["h1"], desc), itemlist_ld(items)]
    if faqs:
        schema_nodes.append(faq_ld(faqs))
    return page_shell(site, path=c["url"], kind="category", title=title, desc=desc, body=body, index=c["index"],
                      og_image=og, og_alt=preview_alt(items[0]), schema=schema_nodes)


def car_page(site: Site, m: dict) -> dict:
    """A car's price list. Title, H1 and description name only the categories the page lists (audit CI-06); items the
    shop lists for most cars sit in their own block and do not count toward the page's index rule (plan 3.7)."""
    items, specific, broad = m["items"], m["specific"], m["broad"]
    main_cats = m["specific_cats"] or m["cats"]
    cat_names = [in_sentence(c["name"]) for c in m["cats"]]
    top_names = [in_sentence(c["name"]) for c in main_cats]
    count = plural(len(items), "product", "products")
    title = f"{m['name']} Accessories Price List in Pakistan | CarInterior.pk"
    # The price range is the one of the categories named, so a hatchback page never quotes a range set by an item
    # that only the general block shows.
    named = [p for p in items if p["category"] in {c["key"] for c in main_cats[:3]}]
    desc = pad_desc(f"{m['name']} accessories price list: {first_words(top_names, 3)} {from_to(named or items)}, "
                    f"{plural(len(items), 'item', 'items')} in all.",
                    ["Cash on delivery across Pakistan", site.delivery_short(), "Right fit or free exchange"])
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Cars", "/cars/"), (m["name"], m["url"])])

    def rows(group: list[dict]) -> str:
        return "".join(
            f'\n        <tr><td><a href="{p["url"]}">{esc(p["name"])}</a></td>'
            f'<td><a href="{p["cat"]["url"]}">{esc(p["cat"]["name"])}</a></td>'
            f'<td class="num">{price_text(p, "<br>")}</td></tr>'
            for p in group)

    def table(group: list[dict]) -> str:
        return f"""<table class="price-list">
      <thead><tr><th>Product</th><th>Category</th><th class="num">Price</th></tr></thead>
      <tbody>{rows(group)}
      </tbody>
    </table>"""

    blocks = ""
    if specific:
        blocks += f"""
    <h2>{esc(m['name'])} accessories price list</h2>
    <p>The shop names the {esc(m['model'])} in the fitment note of each of these.</p>
    {table(specific)}"""
    if broad:
        two_prices = ""
        if any(p.get("price_sedan") for p in broad):
            two_prices = (" Poshish has a hatchback and a sedan price; tell us your car and year on the confirmation call."
                          if m["body"] in ("hatchback", "sedan") else
                          f" The two poshish prices are for hatchbacks and sedans; the shop confirms the {esc(m['model'])} "
                          "price on the call.")
        blocks += f"""
    <h2>{'Also for' if specific else 'Items for'} the {esc(m['model'])} and most other cars</h2>
    <p>The shop lists these for most car models, or for any car, including the {esc(m['model'])}.{two_prices}</p>
    {table(broad)}"""
    notes = ""
    if m.get("notes"):
        notes = f"\n    <h2>Before you order for a {esc(m['name'])}</h2>{paragraphs_html(m['notes'])}"
    others = [(o["url"], o["name"], f" ({len(o['items'])})") for o in site.cars if o is not m]
    body = f"""
    {crumb_html}
    <h1>{esc(m['name'])} accessories price list in Pakistan</h1>
    <p class="lead">{count} listed for the {esc(m['name'])} {from_to(items)}, in {plural(len(m['cats']), 'category', 'categories')}: {esc(join_words(cat_names))}. Cash on delivery across Pakistan.</p>
    <p>{right_fit_line(items)}</p>{notes}{blocks}{guides_line(guides_for(m['cats']))}
    <h2>Other car models</h2>
    {link_list(others)}
    {policy_line(site, items)}
"""
    og = abs_url(image_src(items[0]["images"][0]))
    return page_shell(site, path=m["url"], kind="car", title=title, desc=desc, body=body, index=m["index"],
                      og_image=og, og_alt=preview_alt(items[0]),
                      schema=[crumb_ld, collection_ld(m["url"], f"{m['name']} accessories", desc),
                              itemlist_ld(items)])


def shop_page(site: Site, s: dict) -> dict:
    """A seller profile in CarInterior.pk's voice (overlap finding 2, keywords.md finding B): what the shop sells here,
    its listed facts (address, hours, services) and who to contact. It does not speak as the shop ("visit our shop")
    and does not target the shop's local or brand searches, which belong to the shop's own website."""
    items = s["items"]
    name = s["name"]
    consent = bool(s.get("consent_on_file"))
    title = f"{name} – Seller Profile | CarInterior.pk"
    services = [x.strip() for x in s.get("services", []) if x.strip()]
    crumb_html, crumb_ld = breadcrumbs([("Home", "/"), ("Shops", "/shops/"), (name, s["url"])])

    if items:
        cat_names = [in_sentence(c["name"]) for c in s["cats"]]
        desc = pad_desc(f"{name} sells {plural(len(items), 'car accessory', 'car accessories')} on CarInterior.pk "
                        f"{from_to(items)}: {first_words(cat_names, 2)}. Cash on delivery across Pakistan.",
                        [site.delivery_short()])
        lead = (f"{esc(name)} is a seller on CarInterior.pk. {plural(len(items), 'product', 'products')} here "
                f"{'is' if len(items) == 1 else 'are'} sold and delivered by this shop, {from_to(items)}. You order on "
                "CarInterior.pk and pay cash on delivery across Pakistan; CarInterior.pk handles orders, returns and "
                "complaints.")
    else:
        desc = pad_desc(f"{name} is not taking orders on CarInterior.pk at the moment.",
                        [f"Shops on CarInterior.pk deliver across Pakistan with cash on delivery"])
        lead = f"{esc(name)} is not taking orders on CarInterior.pk at the moment."

    facts = [f"<li><strong>Area:</strong> {esc(s['area'])}, {esc(s['city'])}</li>"]
    schema: list[dict] = [crumb_ld]
    if consent:
        # Decision 10: the shop agreed in writing to show its address and hours. Phone and Maps link wait for the
        # owner's confirmation, so neither is shown nor marked up; no sameAs and no parentOrganization either.
        street, postal = split_address(s["address"], s["city"])
        days, opens, closes = parse_hours(s["hours"])
        facts = [f"<li><strong>Address:</strong> {esc(s['address'])}</li>",
                 f"<li><strong>Opening hours:</strong> {esc(hours_text(days, opens, closes))}</li>"]
        if s.get("facebook_url"):
            facts.append(f'<li><strong>Facebook:</strong> <a href="{esc(s["facebook_url"])}" rel="noopener" '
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
            # Orders on CarInterior.pk go across Pakistan; no list of cities (plan 3.4, overlap finding 2).
            "areaServed": [{"@type": "Country", "name": "Pakistan"}],
        }
        schema.append(store)

    services_html = ""
    if services:
        services_html = f"""
    <h2>Services the shop lists</h2>
    <ul class="specs">{"".join(f"<li>{esc(x)}</li>" for x in services)}</ul>"""
    cats_html = ""
    if s["cats"]:
        links = [(c["url"], c["name"], f" ({sum(1 for p in items if p['category'] == c['key'])})") for c in s["cats"]]
        cats_html = f"""
    <h2>What {esc(name)} sells on CarInterior.pk</h2>
    {link_list(links)}"""
    products_html = ""
    if items:
        products_html = f"""
    <h2>Products from {esc(name)} ({len(items)})</h2>
    <div class="grid">{"".join(grid_card(p) for p in items)}
    </div>"""

    body = f"""
    {crumb_html}
    <h1>{esc(name)} on CarInterior.pk</h1>
    <p class="lead">{lead}</p>{cats_html}
    <h2>Shop details</h2>
    <ul class="specs">{"".join(facts)}</ul>{services_html}{products_html}
    <h2>Customer support</h2>
    <p>CarInterior.pk is your point of contact for orders, returns and complaints: <a href="mailto:{EMAIL}">{EMAIL}</a>.</p>
    {policy_line(site, items)}
"""
    return page_shell(site, path=s["url"], kind="shop", title=title, desc=desc, body=body, index=s["index"],
                      og_image=abs_url(SITE_PREVIEW), og_alt=SITE_PREVIEW_ALT, schema=schema)


def categories_directory(site: Site) -> dict:
    path = "/categories/"
    n = len(site.products)
    title = "Car Accessories Categories – Prices in Pakistan | CarInterior.pk"
    names = [in_sentence(c["name"]) for c in site.categories]
    desc = pad_desc(f"{plural(n, 'car accessory', 'car accessories')} in {plural(len(names), 'category', 'categories')} "
                    f"{from_to(site.products)}: {first_words(names, 4)}. Cash on delivery across Pakistan.", [])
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
    {policy_line(site, site.products)}
"""
    return page_shell(site, path=path, kind="directory", title=title, desc=desc, body=body, index=True,
                      og_image=abs_url(SITE_PREVIEW), og_alt=SITE_PREVIEW_ALT,
                      schema=[crumb_ld, collection_ld(path, "All categories", desc)])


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
    <p>{right_fit_line(site.products)}</p>
    {policy_line(site, site.products)}
"""
    return page_shell(site, path=path, kind="directory", title=title, desc=desc, body=body, index=True,
                      og_image=abs_url(SITE_PREVIEW), og_alt=SITE_PREVIEW_ALT,
                      schema=[crumb_ld, collection_ld(path, "Shop by car", desc)])


def shops_directory(site: Site) -> dict:
    path = "/shops/"
    title = "Partner Shops – Car Accessories Sellers in Pakistan | CarInterior.pk"
    listed = [s for s in site.shops if s["items"]]
    desc = pad_desc(f"{plural(len(listed), 'car accessories shop sells', 'car accessories shops sell')} on CarInterior.pk: "
                    f"{join_words([s['name'] + ', ' + s['city'] for s in listed])}. Cash on delivery across Pakistan.",
                    ["Returns go through CarInterior.pk", "Orders are confirmed on a call"])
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
    {policy_line(site, site.products)}
"""
    return page_shell(site, path=path, kind="directory", title=title, desc=desc, body=body, index=True,
                      og_image=abs_url(SITE_PREVIEW), og_alt=SITE_PREVIEW_ALT,
                      schema=[crumb_ld, collection_ld(path, "Shops on CarInterior.pk", desc)])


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
                # No SearchAction: the sitelinks search box it fed was retired on 21 Nov 2024, and its urlTemplate
                # was picked up as the URL /?q={search_term_string} (Search Console, 4 Dec; audit CI-14).
            },
        ],
    }
    text = json.dumps(graph, ensure_ascii=False, indent=2).replace("<", "\\u003c")
    return f'<script type="application/ld+json">\n{text}\n</script>'


def home_card(site: Site, p: dict) -> str:
    """One pre-rendered card. Same classes and layout as the card template in renderProducts() in index.html, with
    real links so crawlers find every product without running JavaScript (audit T-03)."""
    img = esc(quote(opt_url(p["images"][0], "thumb", ".webp") or image_src(p["images"][0])))
    fit = card_fit_note(p)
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
    <div class="card-fitment"><span>{esc(fit)}</span></div>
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
    # The buying guides (audit CI-07: the home page linked to 1 of 6).
    links += [(f"/guides/{slug}/", label) for slug, label in GUIDE_PAGES
              if (ROOT / "guides" / slug / "index.html").is_file()]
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


def sockets_table(site: Site) -> str:
    """Bulb socket by car, from the shops' fitment notes: for each car page, the bulbs (part-size items) listed for that
    car by name, grouped by socket. Items for most cars are left out: they name no car."""
    rows = ""
    for m in site.cars:
        by_socket: dict[str, list[dict]] = {}
        for p in m["specific"]:
            if socket_of(p):
                by_socket.setdefault(socket_of(p), []).append(p)
        if not by_socket:
            continue
        sockets = sorted(by_socket, key=lambda s: (-len(by_socket[s]), s))
        items = "; ".join(f"{esc(s)}: " + ", ".join(f'<a href="{p["url"]}">{esc(p["name"])}</a>' for p in by_socket[s])
                          for s in sockets)
        rows += (f'\n        <tr><td><a href="{m["url"]}">{esc(m["name"])}</a></td><td>{esc(", ".join(sockets))}</td>'
                 f"<td>{items}</td></tr>")
    return f"""<table class="price-list">
  <thead><tr><th scope="col">Car</th><th scope="col">Socket in the shop's notes</th><th scope="col">Items listed for it</th></tr></thead>
  <tbody>{rows}
  </tbody>
</table>"""


FAQ_VISIBLE_RE = re.compile(r'<summary class="faq-q">(.*?)</summary>\s*<p class="faq-a">(.*?)</p>', re.S)


def plain_text(fragment: str) -> str:
    return re.sub(r"\s+", " ", html_lib.unescape(re.sub(r"<[^>]+>", "", fragment))).strip()


def guide_faq_ld(text: str, where: str) -> str:
    """FAQPage markup built from the FAQ the page shows, so the markup always says what the page says."""
    main = re.search(r"<main\b.*?</main>", text, re.S)
    faqs = [{"q": plain_text(q), "a": plain_text(a)} for q, a in FAQ_VISIBLE_RE.findall(main.group(0) if main else "")]
    if not faqs:
        raise BuildError(f"{where}: has a FAQLD region but no visible FAQ (<summary class=\"faq-q\"> ... "
                         "<p class=\"faq-a\">)")
    return ld_script({"@context": "https://schema.org", **faq_ld(faqs)})


def hjg_order_text(m: dict) -> str:
    """The WhatsApp message of a model's order button: the model by name, how it is sold and the listed price."""
    return (f"Assalam o Alaikum, I want to order the {m['name']} ({HJG_UNITS[m['unit']]}), listed at "
            f"{money(m['price'])} on CarInterior.pk.")


def hjg_table(site: Site, where: str) -> str:
    """The LIU HJG price list: one row for each model in data/hjg-price-list.json, in the file's order. A model with
    a product page links to it and shows that page's price. Every other model has an "Order on WhatsApp" button: like
    "Ask on WhatsApp" on a product page it carries no number (js/tracking.js builds the wa.me link from js/config.js
    on click), so the page must load both scripts (check_build 14). Without a WhatsApp number the button is an e-mail
    link."""
    if not site.hjg:
        raise BuildError(f"{where}: has a HJGTABLE region, but {HJG_PRICES.name} has no models")
    wa = whatsapp_number()
    rows = ""
    for m in site.hjg:
        label = f"{HJG_BRAND} {m['code']}"
        p = m["product"]
        if p:
            model = f'<a href="{p["url"]}">{esc(label)}</a>'
            order = f'<a class="btn-secondary" href="{p["url"]}">Photos and order</a>'
        else:
            model = esc(label)
            if wa:
                order = (f'<button class="btn-secondary" type="button" data-wa-order '
                         f'data-wa-text="{esc(hjg_order_text(m))}" data-product="{esc(m["name"])}">'
                         "Order on WhatsApp</button>")
            else:
                subject = quote(f"Order: {m['name']}")
                order = f'<a class="btn-secondary" href="mailto:{EMAIL}?subject={subject}">Order by email</a>'
        rows += (f'\n    <tr id="{esc(m["code"].lower())}"><td><strong>{model}</strong><br>{esc(capitalise(m["type"]))}</td>'
                 f'<td class="num">{money(m["price"])}<br><span class="unit">{esc(HJG_UNITS[m["unit"]])}</span></td>'
                 f"<td>{order}</td></tr>")
    return f"""<table class="price-list hjg-prices">
  <thead><tr><th scope="col">Model</th><th scope="col" class="num">Price</th><th scope="col">Order</th></tr></thead>
  <tbody>{rows}
  </tbody>
</table>"""


def hjg_itemlist_ld(site: Site, where: str) -> dict:
    """The price list as a plain ItemList: the names of the models, and the address of the one that has a product
    page (under the H1 name of that page). No Product or Offer markup: a model without a page has no photo, no
    seller and no delivery terms to state."""
    if not site.hjg:
        raise BuildError(f"{where}: has a HJGLD region, but {HJG_PRICES.name} has no models")
    entries = []
    for i, m in enumerate(site.hjg, 1):
        p = m["product"]
        entry = {"@type": "ListItem", "position": i, "name": display_name(p) if p else m["name"]}
        if p:
            entry["url"] = SITE + p["url"]
        entries.append(entry)
    return {"@type": "ItemList", "name": f"{HJG_BRAND} lights price list", "numberOfItems": len(entries),
            "itemListElement": entries}


def product_line(p: dict) -> str:
    """One plain sentence that says what the item is: its "summary", else the first sentence of its description."""
    if p.get("summary"):
        return p["summary"].strip()
    first = (p.get("description") or [""])[0]
    ends = [m.end() for m in SENTENCE_END_RE.finditer(first)]
    return first[: ends[0]] if ends else first


def warranty_line(p: dict) -> str:
    """The warranty line of an LED light as its page prints it (CATEGORY LINES), or "" for other products."""
    if p["category"] not in LED_WARRANTY_CATEGORIES:
        return ""
    if p.get("warranty_months"):
        return SHORT_WARRANTY_LINE.format(months=p["warranty_months"])
    return NO_WARRANTY_LINE if p.get("no_warranty") else LED_WARRANTY_LINE


def budget_items(site: Site, key: str, where: str) -> list[dict]:
    """The BUDGET_COUNT lowest-priced live items of a category, cheapest first (the category's own order)."""
    return site.live_category(key, where)["items"][:BUDGET_COUNT]


def budget_list(site: Site, items: list[dict]) -> str:
    """The lowest-price list of a guide. Everything in it comes from the catalogue: which items, their order, the
    prices, the sockets, the sentence and the warranty line, and which item is the lowest-priced with and without a
    warranty. So the list stays true when a price changes or a cheaper item is added."""
    c = items[0]["cat"]
    total = len(c["items"])
    lowest = [p for p in items if p["price"] == items[0]["price"]]
    names = join_words([f'<a href="{p["url"]}">{esc(p["name"])}</a>' for p in lowest])
    intro = (f"The lowest-priced {esc(c['one'])} on CarInterior.pk is the {names} at {money(lowest[0]['price'])}."
             if len(lowest) == 1 else
             f"The lowest-priced {esc(c['many'])} on CarInterior.pk are the {names} at {money(lowest[0]['price'])} each.")
    if any(p.get("no_warranty") for p in lowest):
        covered = [p for p in c["items"] if warranty_line(p) == LED_WARRANTY_LINE]
        if covered:
            first = [p for p in covered if p["price"] == covered[0]["price"]]
            intro += (f" {'It has' if len(lowest) == 1 else 'They have'} no warranty. With the seller's 1-year "
                      f"replacement warranty, prices start at {money(first[0]['price'])} ("
                      + join_words([f'<a href="{p["url"]}">{esc(p["name"])}</a>' for p in first]) + ").")
    shown = (f"These are the {len(items)} lowest-priced of the {total} {esc(c['many'])} listed, cheapest first."
             if total > len(items) else f"All {total} {esc(c['many'])} listed, cheapest first.")
    blocks = ""
    for p in items:
        facts = []
        if socket_of(p):
            facts.append(f"Sockets: {esc(socket_of(p))}")
        if warranty_line(p):
            w = esc(warranty_line(p))
            facts.append("Warranty: " + (f"<strong>{w}</strong>" if p.get("no_warranty") else w))
        facts.append(esc(site.delivery_long(p["price"])))
        blocks += f"""
  <div class="budget-kit">
    <h3><a href="{p['url']}">{esc(p['name'])}</a>: {price_text(p)}</h3>
    <p>{esc(product_line(p))}</p>
    <p class="policy-line">{" · ".join(facts)}</p>
  </div>"""
    return f"""<p>{intro} {shown}</p>
<div class="budget-list">{blocks}
</div>"""


def fill_guide(site: Site, rel: str, text: str) -> str:
    """The generated parts of a guide (see GUIDE_SPAN_RE above): prices, counts, product URLs, price tables, the
    socket table and the FAQ markup, all from today's catalogue."""
    def span(m: re.Match) -> str:
        kind, ref = m.group(2), m.group(3)
        if kind == "price":
            value = price_text(site.live_product(ref, rel))
        elif kind == "hjg":
            value = site.hjg_value(ref, rel)
        else:
            c = site.live_category(ref, rel)
            value = range_text(c["items"]) if kind == "range" else str(len(c["items"]))
        return f"{m.group(1)}{esc(value)}{m.group(5)}"

    text = GUIDE_SPAN_RE.sub(span, text)
    text = GUIDE_LINK_RE.sub(lambda m: m.group(1) + m.group(2) + m.group(3)
                             + site.live_product(m.group(2), rel)["url"] + m.group(5), text)
    # TITLE and DESCRIPTION templates: one of each at most, filled into the head tags that carry them.
    templates = GUIDE_HEAD_RE.findall(text)
    if len({name for name, _t in templates}) != len(templates):
        raise BuildError(f"{rel}: more than one TITLE or DESCRIPTION template")
    for name, template in templates:
        value = esc(site.fill(html_lib.unescape(template.strip()), f"{rel} {name} template"))
        for tag_of, rx in GUIDE_HEAD_TAGS:
            if tag_of == name:
                if len(rx.findall(text)) != 1:
                    raise BuildError(f"{rel}: the {name} template needs exactly one tag matching {rx.pattern}")
                text = rx.sub(lambda m: m.group(1) + value + m.group(3), text)
    names = list(dict.fromkeys(GUIDE_REGION_RE.findall(text)))
    for name in [n for n in names if n != "FAQLD"] + [n for n in names if n == "FAQLD"]:
        if name == "SOCKETS":
            if not SOCKET_FINDER_CONFIRMED:
                raise BuildError(f"{rel}: has a SOCKETS region, but the socket for each car is not confirmed by the "
                                 "shop yet (SOCKET_FINDER_CONFIRMED); remove the region until it is")
            inner = sockets_table(site)
        elif name == "FAQLD":
            inner = guide_faq_ld(text, rel)
        elif name == "HJGTABLE":
            inner = hjg_table(site, rel)
        elif name == "HJGLD":
            inner = ld_script({"@context": "https://schema.org", **hjg_itemlist_ld(site, rel)})
        elif name.startswith("BUDGET-"):
            inner = budget_list(site, budget_items(site, name[len("BUDGET-"):], rel))
        elif name.startswith("BUDGETLD-"):
            items = budget_items(site, name[len("BUDGETLD-"):], rel)
            inner = ld_script({"@context": "https://schema.org", "name": "Lowest-priced " + in_sentence(items[0]["cat"]["name"]),
                               **itemlist_ld(items)})
        else:
            c = site.live_category(name[len("TABLE-"):], rel)
            inner = price_table(c["items"], "Socket" if c["fitment_mode"] == "part-size" else "Type")
        text = replace_region(text, name, inner, rel)
    return text


def build_hand_pages(site: Site) -> dict[str, str]:
    """404.html and the policy pages with the generated menu and footer, so every page outside the home page shares
    one header and footer: {path below the repo root: full new text}. Pages that do not exist are skipped. Guides also
    get their generated prices, tables and FAQ markup (fill_guide)."""
    pages = {}
    for rel in HAND_PAGES:
        path = ROOT / rel
        if not path.is_file():
            continue
        text = path.read_text(encoding="utf-8")
        text = replace_region(text, "HEADER", textwrap.dedent(header_html()), rel)
        text = replace_region(text, "FOOTER", textwrap.dedent(footer_html(site)), rel)
        if rel.startswith("guides/"):
            text = fill_guide(site, rel, text)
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
            img_title = esc(display_name(p))  # the heading name of the product page (one name for Google)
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
        specs = "; ".join(p.get("specs", [])[:3])
        desc = p["cat"]["name"] + (f". {specs}." if specs else ".")
        img_url = abs_url(image_src(p["images"][0]))
        fee = 0 if site.is_free(p["price"]) else site.fee
        lines.append('    <item>')
        lines.append(f'      <g:id>{esc(p["sku"])}</g:id>')
        lines.append(f'      <g:title>{esc(display_name(p))}</g:title>')
        lines.append(f'      <g:description>{esc(desc)}</g:description>')
        lines.append(f'      <g:link>{esc(SITE + p["url"])}</g:link>')
        lines.append(f'      <g:image_link>{esc(img_url)}</g:image_link>')
        lines.append('      <g:condition>new</g:condition>')
        lines.append('      <g:availability>in_stock</g:availability>')
        lines.append(f'      <g:price>{p["price"]} PKR</g:price>')
        # Decision 12 (audit CI-08): a brand only when printed on the box, no made-up mpn, and no GTIN exists.
        if p.get("brand"):
            lines.append(f'      <g:brand>{esc(p["brand"])}</g:brand>')
        lines.append('      <g:identifier_exists>no</g:identifier_exists>')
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
# llms.txt

LLMS = ROOT / "llms.txt"
ROBOTS = ROOT / "robots.txt"
RETURNS_PAGE = "policies/returns/index.html"
# The returns promise, word for word as /policies/returns/ lists it. The build fails when the policy page no longer
# says one of these (check_build 8), so the fact sheet can never promise something the policy does not.
RETURN_WINDOW = f"{RETURN_DAYS} days of the day it was delivered"
RETURN_PROMISES = (("Faulty item", "the shop pays the courier both ways"),
                   ("Changed your mind", "you pay the courier both ways"),
                   ("Does not fit your car", "free exchange, and we pay the courier both ways"))


def llms_txt(site: Site, hand_pages: dict[str, str]) -> str:
    """/llms.txt: a short plain-text fact sheet for AI assistants. Every count and price comes from the catalogue,
    the delivery rule from js/config.js and the rest from the constants the pages use, so it is rebuilt with the
    pages and cannot go stale. It carries no phone number (check_build 8)."""
    def link(label: str, path: str, note: str = "") -> str:
        return f"- [{label}]({SITE}{path})" + (f": {note}" if note else "")

    def live(rel: str) -> bool:
        return rel in hand_pages and not is_noindex(hand_pages[rel])

    cats = [c for c in site.categories if c["index"]]
    lines = [
        "# CarInterior.pk",
        "",
        "> CarInterior.pk is an online marketplace for car accessories in Pakistan. Every product is sold and "
        "delivered by the shop named on its page, and you pay cash on delivery.",
        "",
        'In this file "we" means CarInterior.pk. The counts and prices are filled in from the catalogue each time '
        "the site is built.",
        "",
        "## What the site sells",
        f"- {plural(len(site.products), 'product', 'products')} in {plural(len(cats), 'category', 'categories')}, "
        f"{from_to(site.products)}.",
        "- Each product page shows the price, the shop that sells and delivers the item, and the shop's fitment note.",
        "",
        "## Categories",
    ]
    lines += [link(c["name"], c["url"], f"{plural(len(c['items']), 'product', 'products')}, {range_text(c['items'])}")
              for c in cats]
    lines += [
        "",
        "## Delivery and payment",
        "- Payment: cash on delivery only. You pay the courier in cash when the parcel arrives.",
        f"- Delivery: by courier across Pakistan. {site.delivery_fee_rule()} Each shop sends its own parcel.",
        f"- Time: dispatch in {HANDLING_DAYS[0]} to {HANDLING_DAYS[1]} business days after the order is confirmed, "
        f"then about {TRANSIT_DAYS[0]} to {TRANSIT_DAYS[1]} days with the courier.",
    ]
    # Seat covers (poshish) have their own terms (CATEGORY LINES above); said only while one is on sale.
    has_made_to_order = any(made_to_order(p) for p in site.products)
    if has_made_to_order:
        lines.append(f"- Seat covers are the exception. {MADE_TO_ORDER_LINE}")
    if site.has_policy("shipping") and live("policies/shipping/index.html"):
        lines.append(link("Shipping and cash on delivery", "/policies/shipping/"))
    if live(RETURNS_PAGE):
        lines += ["", "## Returns", f"- You can return an item within {RETURN_WINDOW}."]
        lines += [f"- {label}: {promise}." for label, promise in RETURN_PROMISES]
        if has_made_to_order:
            lines.append(f"- {MADE_TO_ORDER_RETURNS}")
        lines.append(link("Returns policy", "/policies/returns/"))
    lines += [
        "",
        "## How to order",
        "1. Add items to the cart on the website and fill in the order form: name, mobile number, city and delivery "
        "address. The car the items are for and an email are optional. No account is needed.",
        "2. We call the mobile number to confirm the order and the car it is for.",
        f"3. The shop dispatches within {HANDLING_DAYS[0]} to {HANDLING_DAYS[1]} business days"
        + (f" (seat covers are made to order and are ready to send in {MADE_TO_ORDER_DAYS[0]} to "
           f"{MADE_TO_ORDER_DAYS[1]} days)" if has_made_to_order else "")
        + ", and you pay the courier in cash when the parcel arrives.",
        f"- Questions: {EMAIL}",
    ]
    guides = [link(label, f"/guides/{slug}/") for slug, label in GUIDE_PAGES if live(f"guides/{slug}/index.html")]
    if guides:
        lines += ["", "## Guides"] + guides
    more = [link("All categories", "/categories/")]
    if site.cars:
        more.append(link("Shop by car", "/cars/", "a price list for each car model"))
    if any(s["index"] for s in site.shops):
        more.append(link("Shops", "/shops/", "the seller of each product, with its profile"))
    if live(ABOUT_PAGE):
        more.append(link("About", "/about/", "who runs the site and how ordering works"))
    if live("policies/privacy/index.html"):
        more.append(link("Privacy policy", "/policies/privacy/"))
    lines += ["", "## More pages"] + more
    return "\n".join(lines) + "\n"


def robots_blocks(path: str) -> bool:
    """True when a Disallow line in robots.txt matches the path ('*' and '$' as robots.txt uses them)."""
    text = ROBOTS.read_text(encoding="utf-8") if ROBOTS.is_file() else ""
    for rule in re.findall(r"(?im)^\s*Disallow:[ \t]*(\S+)", text):
        if re.match(re.escape(rule).replace(r"\*", ".*").replace(r"\$", "$"), path):
            return True
    return False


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
                hand_pages: dict[str, str], llms: str) -> list[str]:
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
            products = [n for n in nodes if n.get("@type") == "Product"]
            offers = [n.get("offers") or {} for n in products]
            if p.get("price_sedan"):
                ok = (len(offers) == 1 and offers[0].get("@type") == "AggregateOffer"
                      and offers[0].get("lowPrice") == p["price"] and offers[0].get("highPrice") == p["price_sedan"])
                if not ok:
                    errors.append(f"{path}: Product markup needs one AggregateOffer from the hatchback to the sedan price")
            elif len(offers) != 1 or offers[0].get("@type") != "Offer" or offers[0].get("price") != p["price"]:
                errors.append(f"{path}: Product markup needs one Offer with the page's price")
            for n in products:
                brand = (n.get("brand") or {}).get("name")
                if brand is not None and brand not in REAL_BRANDS:
                    errors.append(f"{path}: brand {brand!r} is not a real box brand (decision 12)")
                if "mpn" in n:
                    errors.append(f"{path}: mpn in markup, but no product has a real manufacturer part number")
        # Titles and descriptions Google shows in full (hard rule of the 8 Dec SEO pass).
        if len(pg["title"]) > TITLE_MAX:
            errors.append(f"{path}: title is {len(pg['title'])} characters (max {TITLE_MAX}): {pg['title']}")
        if (not DESC_MIN <= len(pg["desc"]) <= DESC_MAX or RS_END_RE.search(pg["desc"])
                or pg["desc"].count("(") != pg["desc"].count(")")):
            errors.append(f"{path}: description is {len(pg['desc'])} characters (needs {DESC_MIN}-{DESC_MAX}, "
                          f"not ending on 'Rs.' or inside a bracket): {pg['desc']}")
    home_types = [n.get("@type") for n in ld_nodes(regions["index.html JSONLD"][1], "index.html JSONLD", errors)]
    if home_types != ["OnlineStore", "WebSite"]:
        errors.append(f"index.html JSONLD: expected OnlineStore + WebSite, found {home_types}")

    # 3b. Guides: every link works, the markup parses, title and description fit, and no price is typed by hand or
    #     names a product that is not live (audit CI-01).
    allowed = {money(site.fee), money(site.free_from)}
    for rel, text in hand_pages.items():
        if not rel.startswith("guides/"):
            continue
        url = hand_page_url(rel)
        for attr, value in LINK_RE.findall(text):
            path = site_path(value, url, keep_query=False)
            if path is not None and not path.startswith("/_vercel/") and not target_exists(path, generated):
                errors.append(f"{rel}: broken {attr} {value}")
        ld_nodes(text, rel, errors)
        m = re.search(r"<title>(.*?)</title>", text, re.S)
        title = html_lib.unescape(m.group(1)) if m else ""
        if not title or len(title) > TITLE_MAX:
            errors.append(f"{rel}: title is {len(title)} characters (max {TITLE_MAX})")
        m = re.search(r'<meta name="description" content="([^"]*)"', text)
        desc = html_lib.unescape(m.group(1)) if m else ""
        if not DESC_MIN <= len(desc) <= DESC_MAX or desc.count("(") != desc.count(")"):
            errors.append(f"{rel}: description is {len(desc)} characters (needs {DESC_MIN}-{DESC_MAX}, no open "
                          "bracket)")
        bare = GUIDE_SPAN_RE.sub("", text)
        for name in [n for n in dict.fromkeys(GUIDE_REGION_RE.findall(text))]:
            bare = bare.replace(region_text(bare, name), "")
        for name in {n for n, _t in GUIDE_HEAD_RE.findall(text)}:  # filled by the build from the template
            for tag_of, rx in GUIDE_HEAD_TAGS:
                if tag_of == name:
                    bare = rx.sub("", bare)
        for amount in sorted(set(re.findall(r"\bRs\.?\s*[\d,]+\d", bare))):
            if re.sub(r"Rs\.?\s*", "Rs. ", amount) not in allowed:
                errors.append(f"{rel}: typed price {amount!r}; use <span data-price=\"<id>\"> or "
                              "<span data-range=\"<category>\"> so the build fills it")
        for name in site.retired_names:
            if html_lib.escape(name).lower() in text.lower() or name.lower() in text.lower():
                errors.append(f"{rel}: names {name!r}, which is not a live product")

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

    # 8. llms.txt: no phone number or Maps link, every link is a page in the sitemap, every rupee amount is one the
    #    catalogue or the delivery rule gives, the returns promise is what the returns page says, and robots.txt
    #    lets crawlers read the file.
    for what, rx in PRIVACY_PATTERNS:
        if rx.search(llms):
            errors.append(f"llms.txt: contains {what}")
    for url in re.findall(r"\]\((https?://[^)\s]+)\)", llms):
        if url not in sitemap_urls:
            errors.append(f"llms.txt: links to {url}, which is not in the sitemap")
    known = {site.fee, site.free_from}
    for group in [site.products] + [c["items"] for c in site.categories]:
        known |= {min(p["price"] for p in group), max(top_price(p) for p in group)}
    for amount in sorted(set(re.findall(r"\bRs\.?\s*([\d,]*\d)", llms))):
        if int(amount.replace(",", "")) not in known:
            errors.append(f"llms.txt: Rs. {amount} is not a catalogue price or a delivery amount")
    returns_text = plain_text(hand_pages.get(RETURNS_PAGE, ""))
    if "## Returns" in llms:
        for said in [RETURN_WINDOW] + [f"{label}: {promise}." for label, promise in RETURN_PROMISES]:
            if said not in returns_text:
                errors.append(f"llms.txt: the returns page no longer says {said!r}; bring RETURN_PROMISES in line with it")
    if robots_blocks("/llms.txt"):
        errors.append("llms.txt: robots.txt blocks /llms.txt")

    # 9. CATEGORY LINES (owner, 25 Dec 2026). Every LED light page and its quick-view data carry the seller's
    #    warranty and no other product does. A made-to-order page carries its two sentences, a "not permitted"
    #    return policy and its own handling time, and none of the general dispatch / returns / exchange lines. The
    #    policy pages say the same.
    general = (f"{RETURN_DAYS}-day returns", f"dispatch in {HANDLING_DAYS[0]}–{HANDLING_DAYS[1]} business days",
               "Right fit or free exchange", RIGHT_FIT_LINE)
    catalog_text = region_text(index_html, "CATALOG")
    embedded = json.loads(catalog_text[catalog_text.index("{"):catalog_text.rindex("}") + 1].replace("<\\/", "</"))
    embedded_by_url = {q["url"]: q for q in embedded["products"]}
    for pg in pages:
        if pg["kind"] != "product":
            continue
        p, html, path = site.by_url[pg["path"]], pg["html"], pg["path"]
        q = embedded_by_url.get(path, {})
        own_line = warranty_line(p)
        is_led = own_line == LED_WARRANTY_LINE
        if own_line and (f"<li>{esc(own_line)}</li>" not in html or own_line not in q.get("specs", [])):
            errors.append(f"{path}: must say {own_line!r} on the page and in the quick view")
        if (f"<li>{esc(LED_WARRANTY_LINE)}</li>" in html) != is_led or (LED_WARRANTY_LINE in q.get("specs", [])) != is_led:
            errors.append(f"{path}: the LED warranty line must be on every LED light with the 1-year warranty (page and quick view) and on "
                          "no other product")
        offers = [n.get("offers") or {} for n in ld_nodes(html, path, []) if n.get("@type") == "Product"]
        offer = offers[0] if offers else {}
        handling = ((offer.get("shippingDetails") or {}).get("deliveryTime") or {}).get("handlingTime") or {}
        handling_days = (handling.get("minValue"), handling.get("maxValue"))
        returns = offer.get("hasMerchantReturnPolicy") or {}
        main = (re.search(r"<article>.*?</article>", html, re.S) or re.search(r"<main\b.*?</main>", html, re.S)).group(0)
        if made_to_order(p):
            if esc(MADE_TO_ORDER_LINE) not in main or esc(MADE_TO_ORDER_RETURNS) not in main:
                errors.append(f"{path}: a made-to-order page must say its two made-to-order sentences")
            for line in general:
                if esc(line) in main:
                    errors.append(f"{path}: a made-to-order page must not say {line!r}")
            if returns != NO_RETURN_POLICY or handling_days != MADE_TO_ORDER_DAYS:
                errors.append(f"{path}: made-to-order markup needs MerchantReturnNotPermitted and a handling time "
                              f"of {MADE_TO_ORDER_DAYS[0]} to {MADE_TO_ORDER_DAYS[1]} days")
            if q.get("notes") != [MADE_TO_ORDER_LINE, MADE_TO_ORDER_RETURNS]:
                errors.append(f"{path}: the quick-view data must carry the made-to-order notes")
        elif returns != OFFER_RETURN_POLICY or handling_days != HANDLING_DAYS or "notes" in q:
            errors.append(f"{path}: needs the general return policy and handling time, and no made-to-order notes")
    # A page that lists a made-to-order product beside the general promises (a car page, the shop page) must state
    # the exception, so "14-day returns" is never the only thing said next to a seat cover.
    made_urls = [p["url"] for p in site.products if made_to_order(p)]
    for pg in pages:
        if pg["kind"] == "product":
            continue
        if (any(f'href="{u}"' in pg["html"] for u in made_urls) and esc(f"{RETURN_DAYS}-day returns") in pg["html"]
                and esc(MADE_TO_ORDER_EXCEPTION) not in pg["html"]):
            errors.append(f"{pg['path']}: lists a made-to-order product beside the general promises, so it must say "
                          "the made-to-order exception")
    if any(made_to_order(p) for p in site.products):
        for rel, said in ((RETURNS_PAGE, MADE_TO_ORDER_RETURNS), ("policies/shipping/index.html", MADE_TO_ORDER_LINE)):
            if rel in hand_pages and said not in plain_text(hand_pages[rel]):
                errors.append(f"{rel}: must say {said!r} (seat covers are sold and llms.txt says it)")

    # 11 (written before 10 only because it is one line): every social profile the markup names (sameAs) is also a
    #     link a visitor can press in the home page footer, and in the "Follow us" row of every other page.
    for profile in SOCIAL_PROFILES:
        if f'<a href="{profile}"' not in index_html:
            errors.append(f"index.html: the footer must link to {profile} (it is in SOCIAL_PROFILES)")
        for label, text in ([(pg["path"], pg["html"]) for pg in pages]
                            + [(rel, region_text(text, "FOOTER")) for rel, text in hand_pages.items()]):
            if f'<a href="{profile}"' not in text:
                errors.append(f"{label}: the footer must link to {profile} (it is in SOCIAL_PROFILES)")

    # 12. ONE NAME PER PRODUCT (26 Dec 2026). The H1, the Product markup, the last breadcrumb (visible and markup) and
    #     the product feed title of a product are the same words, so Google never reads two names for one page. The
    #     page's og:image:alt is the first photo's own note ("image_alt") or, without one, the same name.
    feed = merchant_feed_xml(site)
    feed_titles = {html_lib.unescape(link): html_lib.unescape(title) for title, link in
                   re.findall(r"<g:title>(.*?)</g:title>.*?<g:link>(.*?)</g:link>", feed, re.S)}
    h1_of: dict[str, str] = {}  # product page address -> the words of its H1

    def og_alt_of(html: str) -> str:
        m = re.search(r'<meta property="og:image:alt" content="([^"]*)">', html)
        return html_lib.unescape(m.group(1)) if m else ""

    def want_alt(url: str) -> str:
        """The og:image:alt of a page that shows the first photo of the product at 'url': the photo's own note, else
        the H1 name."""
        p = site.by_url[url[len(SITE):]]
        return (p.get("image_alt") or [""])[0].strip() or h1_of[url]

    for pg in pages:
        if pg["kind"] != "product":
            continue
        html, path = pg["html"], pg["path"]
        nodes = ld_nodes(html, path, [])
        h1 = plain_text((re.search(r"<h1[^>]*>(.*?)</h1>", html, re.S) or ["", ""])[1])
        crumb = plain_text((re.search(r'<span aria-current="page">(.*?)</span>', html, re.S) or ["", ""])[1])
        names = {"H1": h1, "breadcrumb": crumb, "product feed title": feed_titles.get(SITE + path)}
        names.update({"Product markup": n.get("name") for n in nodes if n.get("@type") == "Product"})
        names.update({"breadcrumb markup": n["itemListElement"][-1].get("name") for n in nodes
                      if n.get("@type") == "BreadcrumbList"})
        if len(names) != 5 or len(set(names.values())) != 1 or not h1:
            errors.append(f"{path}: one name per product, but found {names}")
        h1_of[SITE + path] = h1
        if og_alt_of(html) != want_alt(SITE + path):
            errors.append(f"{path}: og:image:alt must be the first photo's own note or the H1 name "
                          f"{want_alt(SITE + path)!r}, found {og_alt_of(html)!r}")
    #     The same name in the three other places Google reads: the ItemList entries of category and car pages, the
    #     og:image:alt of those pages (the first product's photo: its own note, else the H1 name) and the titles and
    #     captions of the picture sitemap. The cards and tables a visitor sees keep the catalogue name.
    for pg in pages:
        if pg["kind"] not in ("category", "car"):
            continue
        entries = [e for n in ld_nodes(pg["html"], pg["path"], []) if n.get("@type") == "ItemList"
                   for e in n.get("itemListElement", [])]
        for e in entries:
            if e.get("url") not in h1_of or e.get("name") != h1_of[e["url"]]:
                errors.append(f"{pg['path']}: ItemList entry {e.get('url')} must carry the H1 name of that page "
                              f"{h1_of.get(e.get('url'))!r}, found {e.get('name')!r}")
        if not entries:
            errors.append(f"{pg['path']}: no ItemList entries")
        elif entries[0].get("url") in h1_of and og_alt_of(pg["html"]) != want_alt(entries[0]["url"]):
            errors.append(f"{pg['path']}: og:image:alt must be the first photo's own note or the H1 name "
                          f"{want_alt(entries[0]['url'])!r}, found {og_alt_of(pg['html'])!r}")
    for block in re.findall(r"<url>(.*?)</url>", image_sitemap_xml(site), re.S):
        loc = html_lib.unescape((re.search(r"<loc>(.*?)</loc>", block) or ["", ""])[1])
        titles = [html_lib.unescape(t) for t in re.findall(r"<image:title>(.*?)</image:title>", block)]
        captions = [html_lib.unescape(t) for t in re.findall(r"<image:caption>(.*?)</image:caption>", block)]
        h1 = h1_of.get(loc)
        if (not h1 or not titles or len(titles) != len(captions) or any(t != h1 for t in titles)
                or any(not t.startswith(h1 + " \u2013 ") for t in captions)):
            errors.append(f"sitemap-images.xml {loc}: every picture title must be the H1 name {h1!r} and every "
                          f"caption must start with it, found {sorted(set(titles + captions))}")

    # 13. LINK PREVIEWS (26 Dec 2026). Every og:image is a picture file of this site and the page says its real width
    #     and height and a text for it, on generated pages (og_image_tags) and in the hand-written heads, where the
    #     numbers are typed. The pages about the whole shop show SITE_PREVIEW, which is 1200 x 630.
    preview_rel = SITE_PREVIEW.lstrip("/")
    if not exact_file(preview_rel):
        errors.append(f"{preview_rel}: missing; run python scripts/make-site-preview.py")
    elif image_size(preview_rel) != (1200, 630):
        errors.append(f"{preview_rel}: must be 1200 x 630 pixels, found {image_size(preview_rel)}")
    whole_shop = (("/", "/about/", "/categories/", "/cars/", "/shops/")
                  + tuple(f"/policies/{slug}/" for slug, _label in site.policies))
    heads = [(pg["path"], pg["html"]) for pg in pages] + [("/", index_html)]
    heads += [(hand_page_url(rel), text) for rel, text in hand_pages.items()]
    for label, text in heads:
        meta = {k: html_lib.unescape(v) for k, v in
                re.findall(r'<meta (?:property|name)="((?:og|twitter):image(?::[a-z]+)?)" content="([^"]*)"', text)}
        url = meta.get("og:image", "")
        if not url:
            if label in whole_shop or label.startswith(("/p/", "/guides/")):
                errors.append(f"{label}: no og:image")
            continue
        rel = unquote(url[len(SITE):]).lstrip("/")
        if not url.startswith(SITE + "/") or not exact_file(rel):
            errors.append(f"{label}: og:image {url} is not a picture file of this site")
            continue
        if (meta.get("og:image:width"), meta.get("og:image:height")) != tuple(str(n) for n in image_size(rel)):
            errors.append(f"{label}: og:image:width and og:image:height must be {image_size(rel)}, the size of {rel}")
        if not meta.get("og:image:alt", "").strip():
            errors.append(f"{label}: og:image:alt is missing")
        if meta.get("twitter:image") != url:
            errors.append(f"{label}: twitter:image must be the same picture as og:image")
        if label in whole_shop and url != abs_url(SITE_PREVIEW):
            errors.append(f"{label}: a page about the whole shop must show {SITE_PREVIEW} as its og:image")

    # 10. KITS SOLD PER SOCKET (owner, 25 Dec 2026). Every "fit" in the embedded catalogue is one of FIT_CLASSES, and
    #     a product marked fits_by_socket (and no other) has "socket". The page's script is hand-written: this only
    #     checks that the rule is still wired in (the function exists, reads the class, and renderProducts calls it).
    #     That a visitor who picks a car really sees the kit is proven by scripts/test-storefront.js, which runs the
    #     page's renderProducts for every car pick in the markup. Vercel runs that file before every build; run it
    #     here too before a push.
    for q in embedded["products"]:
        if q.get("fit") not in FIT_CLASSES:
            errors.append(f"{q.get('url')}: unknown fit {q.get('fit')!r} in the home page catalogue")
    for p in site.products:
        if (embedded_by_url.get(p["url"], {}).get("fit") == "socket") != (p.get("fits_by_socket") is True):
            errors.append(f"{p['url']}: fit 'socket' and fits_by_socket must go together")
    if any(q.get("fit") == "socket" for q in embedded["products"]):
        rule = re.search(r"function shownForPickedCar\(p, pick\) \{(.*?)\n    \}", index_html, re.S)
        if not rule or not re.search(r"p\.fit === [\'\"]socket[\'\"]", rule.group(1)):
            errors.append("index.html: shownForPickedCar must show a product whose fit is 'socket' for a picked car")
        if not re.search(r"const matchCar = [^;\n]*shownForPickedCar\(p, selectedCar\)", index_html):
            errors.append("index.html: renderProducts must use shownForPickedCar(p, selectedCar) for a picked car")

    # 14. HJG PRICE LIST, LOW-PRICE LISTS and "NO WARRANTY" (28 Dec 2026).
    #     a. The LIU HJG price list shows every model of data/hjg-price-list.json once, with its price. A model with
    #        a product page links to it and has no order button; every other model has exactly one order button that
    #        names it. The page holds no phone number, loads the two scripts the buttons need, and carries no Product
    #        or Offer markup (the models without a page have no photo, seller or delivery terms to state).
    def main_text(text: str) -> str:
        m = re.search(r"<main\b.*?</main>", text, re.S)
        return plain_text(m.group(0) if m else text)

    hub = hand_pages.get(HJG_GUIDE)
    if hub is not None and "<!-- HJGTABLE:START" in hub:
        rows = re.findall(r'<tr id="([^"]*)">(.*?)</tr>', region_text(hub, "HJGTABLE"), re.S)
        if [code for code, _r in rows] != [m["code"].lower() for m in site.hjg]:
            errors.append(f"{HJG_GUIDE}: the price list must have one row for each model of {HJG_PRICES.name}, in "
                          "the file's order")
        for (_code, row), m in zip(rows, site.hjg):
            buttons = re.findall(r"<button\b[^>]*\bdata-wa-order\b[^>]*>", row)
            if money(m["price"]) not in row or HJG_UNITS[m["unit"]] not in row:
                errors.append(f"{HJG_GUIDE}: the row of {m['code']} must show {money(m['price'])} {HJG_UNITS[m['unit']]}")
            if m["product"]:
                if buttons or f'href="{m["product"]["url"]}"' not in row:
                    errors.append(f"{HJG_GUIDE}: {m['code']} has a product page, so its row links to it and has no "
                                  "order button")
            elif "mailto:" not in row and (len(buttons) != 1 or esc(m["name"]) not in buttons[0]
                                           or esc(money(m["price"])) not in buttons[0]):
                errors.append(f"{HJG_GUIDE}: the row of {m['code']} needs one order button that names the model and "
                              "its price")
        for what, rx in PRIVACY_PATTERNS:
            if rx.search(hub):
                errors.append(f"{HJG_GUIDE}: contains {what}")
        types = [n.get("@type") for n in ld_nodes(hub, HJG_GUIDE, [])]
        if "Product" in types or "Offer" in types or '"offers"' in hub:
            errors.append(f"{HJG_GUIDE}: no Product or Offer markup on the price list")
        lists = [n for n in ld_nodes(hub, HJG_GUIDE, []) if n.get("@type") == "ItemList"]
        if len(lists) != 1 or lists[0].get("numberOfItems") != len(site.hjg):
            errors.append(f"{HJG_GUIDE}: needs one ItemList with the {len(site.hjg)} models (HJGLD region)")
        with_page = [m["product"] for m in site.hjg if m["product"]]
        # Since 29 Dec 2026 some listed lights have the warranty and some have none: the sentence may stand only when
        # a listed product has it, and every model without a warranty must be named in a "no warranty" sentence.
        said = main_text(hub)
        if LED_WARRANTY_LINE in said and not any(warranty_line(p) == LED_WARRANTY_LINE for p in with_page):
            errors.append(f"{HJG_GUIDE}: says {LED_WARRANTY_LINE!r}, which no listed product page says")
        bare_text = " ".join(s for s in re.split(r"(?<=[.!?])\s+", said) if re.search(r"\bno warranty\b", s, re.I))
        for m in site.hjg:
            if m["product"] and m["product"].get("no_warranty") and m["code"] not in bare_text:
                errors.append(f"{HJG_GUIDE}: {m['code']} has no warranty, so the page must say so by its model code")
    #     b. An order button has no number in the page: js/tracking.js builds the link from js/config.js on click, so
    #        a hand-written page with such a button must load both.
    for rel, text in hand_pages.items():
        if "data-wa-order" in text and not all(f'<script src="/js/{name}"></script>' in text
                                                for name in ("config.js", "tracking.js")):
            errors.append(f"{rel}: has a WhatsApp order button, so it must load /js/config.js and /js/tracking.js")
    #     c. A BUDGET region lists the category's lowest-priced items in price order.
    for rel, text in hand_pages.items():
        for name in dict.fromkeys(GUIDE_REGION_RE.findall(text)):
            if not name.startswith("BUDGET-"):
                continue
            want = [p["url"] for p in budget_items(site, name[len("BUDGET-"):], rel)]
            found = re.findall(r'<h3><a href="([^"]*)">', region_text(text, name))
            if found != want:
                errors.append(f"{rel}: the {name} region must list the {len(want)} lowest-priced items, cheapest first")
    #     d. A guide that says in its own words which kit is the lowest-priced, and that every other kit of the
    #        category, except the ones it names, has the seller's warranty (LOWEST_PRICE_CLAIMS).
    for rel, key, pid, bare in LOWEST_PRICE_CLAIMS:
        if rel not in hand_pages:
            continue
        items = (site.cat_by_key.get(key) or {}).get("items") or []
        lowest = [p["id"] for p in items if p["price"] == min(q["price"] for q in items)]
        if lowest != [pid]:
            errors.append(f"{rel}: says product {pid} is the lowest-priced of {key}, but the lowest-priced now "
                          f"{'is' if len(lowest) == 1 else 'are'} {', '.join(map(str, lowest)) or 'none'}; rewrite "
                          "the page (and LOWEST_PRICE_CLAIMS)")
        if {p["id"] for p in items if warranty_line(p) != LED_WARRANTY_LINE} != set(bare):
            errors.append(f"{rel}: says only {', '.join(map(str, bare))} of {key} do not have the 1-year warranty, "
                          "which is no longer so; rewrite the page (and LOWEST_PRICE_CLAIMS)")
    #     e. NO WARRANTY, said plainly (owner, 28 Dec 2026). A guide or a category page that links to a product
    #        without a warranty and speaks of a warranty anywhere must also say that this product has none.
    unwarranted = [p for p in site.products if p.get("no_warranty")]
    texts = [(rel, text) for rel, text in hand_pages.items() if rel.startswith("guides/")]
    texts += [(pg["path"], pg["html"]) for pg in pages if pg["kind"] == "category"]
    for label, text in texts:
        said = main_text(text)
        for p in unwarranted:
            if (f'href="{p["url"]}"' in text and re.search(r"warrant", said, re.I)
                    and not re.search(r"\bno warranty\b", said, re.I)):
                errors.append(f"{label}: links to {p['name']} and speaks of a warranty, so it must say that this kit "
                              "has no warranty")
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
        hjg = load_hjg()
        errors = check_data(products, sellers, categories, cars) + check_hjg(hjg, products)
        if errors:
            raise BuildError("Catalogue errors:\n  " + "\n  ".join(errors))
        fee, free_from = delivery_rules()
        site = Site(products, sellers, categories, cars, fee, free_from, hjg)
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

        llms = llms_txt(site, hand_pages)
        errors = check_build(site, pages, index_html, sitemap_urls, hand_pages, llms)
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
        LLMS.write_text(llms, encoding="utf-8")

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
    per_socket = [f"{p['id']} ({p['socket']})" for p in site.products if p["fit"] == "socket"]
    print("Sold per socket, shown for every car a visitor picks: " + (", ".join(per_socket) if per_socket else "none"))
    for w in warnings:
        print(f"WARNING: {w}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
