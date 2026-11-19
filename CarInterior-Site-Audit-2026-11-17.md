# CarInterior.pk: Site Audit

**Audited:** `http://localhost:8765/` (served by `python -m http.server` from this folder), 2026-11-17
**Scope:** checkout and order flow, admin, payments, security, performance, mobile, SEO
**Method:** live browser checks (desktop and 375 px mobile), network and console, plus source review of
`index.html`, `js/*`, `google-apps-script/*`, `.htaccess`, `robots.txt` and `sitemap.xml`.

> **Update 2026-11-17: critical items C1–C4 are fixed in code.** See [Fix log](#fix-log-2026-11-17) at the end.
> The site still needs the **go-live steps** listed there, mainly deploying the Apps Script backend, before orders flow.

## Verdict

**Not ready to launch.** The storefront looks good and the SEO groundwork is solid, but **orders and payments
don't work**. Orders only reach you if the customer manually sends a pre-filled email, "Pay Online" marks
orders **paid without taking any money**, and the admin is protected only by a PIN anyone can read.

| Severity | Count |
|---|---|
| 🔴 Critical | 4 |
| 🟠 High | 5 |
| 🟡 Medium | 6 |
| 🟢 Low | 4 |

---

## 🔴 Critical

### C1. Orders never reach the shop owner reliably
`index.html` ~L2083–2112. On "Place order" the order is:
1. saved to **the customer's own browser** (`localStorage.cipk_orders`), and
2. opened as a `mailto:` draft in the customer's email app.

Nothing is sent to a server. If the customer has no mail app set up (most phones), or closes the draft,
**the order is lost**. The "Admin Hub" order list reads the *same browser's* localStorage, so the owner never
sees customer orders there either.

The Google Apps Script backend (`google-apps-script/CarInteriorBackend.gs`) and `js/checkout.js` / `js/tracking.js`
were written for this, but **aren't wired in**: `index.html` doesn't load `checkout.js` or `tracking.js`,
`config.js` has no `ordersWebhookUrl`, and `SHEET_ID` is still `PASTE_SPREADSHEET_ID_HERE`.

**Fix:** deploy the Apps Script, set `ordersWebhookUrl`, and `POST` every order to it before showing "Confirmed".
Show an error and keep the cart if the POST fails.

### C2. "Pay Online" marks orders paid without any payment
`index.html` ~L2062–2081. For online payment the code builds a `Safepay` object, shows
`alert("Redirecting to Safepay Secure Gateway...")`, and then **does not redirect or charge anything**.
The order is saved with `status: "paid"`, the **10% discount** and **free delivery**.

During the audit the Safepay SDK also didn't load (`ERR_CERT_DATE_INVALID`, `window.Safepay` undefined), so the
`if (window.Safepay ...)` block was skipped. *Correction:* Google Fonts failed the same way, so that certificate error
comes from the audit machine's network (TLS inspection), not from unpkg or the site. The main problem stands either way:
the code never charges the customer.

**Fix:** create a Safepay checkout session **server-side**, redirect the customer, and mark orders
paid only from Safepay's **server webhook** (signature verified), never in the browser.
Until then, hide "Pay Online" or route it to COD.

### C3. Admin PIN is public, and the admin is client-side only
`js/config.js` L24: `adminPin: "4829"`, which any visitor can read via View Source. `index.html` L2146 also hard-codes
`"4829"` as a fallback. The check is a browser `prompt()`, so anyone can open the console and call `showAdminView()`.

The admin can edit **products, prices, discount, delivery fee and the Safepay key**, but only in that
browser's localStorage. It's a demo panel, not a real admin.

**Fix:** remove the PIN and the admin from the public page. Use the Apps Script admin
(`?page=admin` with a long `ADMIN_TOKEN` in Script Properties) or a proper login.

### C4. Payment key in client config with `safepayEnv: "production"`
`js/config.js` L17–18: `safepayKey: "sec_…"`. Confirm in the Safepay dashboard that this is the **public client key**.
If it's a **secret key**, rotate it now: it's published to every visitor.
`index.html` also lets the admin overwrite the key in localStorage (L2310).

---

## 🟠 High

### H1. Cart is off-screen on mobile
At 375 px the header doesn't wrap. **Cart** (`#openCartBtn`) is at x = 523–620 px, Admin at 441–510 px and
"Become a Seller" is clipped, so the page scrolls sideways to 620 px. Most traffic will be mobile,
so this directly blocks sales.
**Fix:** wrap the header or collapse it on small screens, and keep Cart (with its count) always visible, e.g. a sticky icon.

### H2. No phone number at checkout
The checkout form has Name, **Email**, City, Address and Car, but **no phone number**. For COD in Pakistan, a phone
number is essential for confirmation calls, the courier and WhatsApp.
**Fix:** add a required `tel` field (`03XXXXXXXXX` pattern). Email can become optional.

### H3. Payment script is unpinned from a third-party CDN
`<script src="https://unpkg.com/@getsafepay/safepay-js@latest/...">` has no version pin and no `integrity`
hash. Any change upstream runs on your checkout page.
**Fix:** pin an exact version and add SRI, or self-host the file.

### H4. 14 MB on first screen; 234 MB of product photos
104 JPGs, 1.9–3.3 MB each, at 1792×2390 px, displayed at ~347 px. The first view alone downloads **~14 MB**:
6 photos plus the 717 KB logo. Lazy loading is on, but each card still costs ~2 MB. That's slow and costly on Pakistani
mobile data, and it hurts Core Web Vitals and SEO.
**Fix:** export ~600–800 px WebP/AVIF thumbnails (~40–80 KB) plus a ~1400 px detail image, and use `srcset`/`sizes`.
Make the logo and favicon a small PNG/SVG. `assets/logo.png` is actually a JPEG.

### H5. No HTTPS enforcement or security headers
`.htaccess`: the HTTPS redirect is commented out, and only `X-Content-Type-Options` is set.
**Fix:** after SSL, enable the redirect and add `Strict-Transport-Security`, `Content-Security-Policy`
(allow only self, Google Fonts, Safepay), `X-Frame-Options: DENY`/`frame-ancestors`, and `Referrer-Policy`.

---

## 🟡 Medium

| # | Issue | Where | Fix |
|---|---|---|---|
| M1 | Order data is inserted with `innerHTML` unescaped: name, email, address and city in the admin table, product fields in modals. It's harmless while orders stay local, but becomes **stored XSS in the admin** once orders come from a server. | `index.html` L2184+, L1760, L1859–1865 | Escape all text, or build with `textContent`. |
| M2 | Order ID is `CIPK-` plus a random 4-digit number, giving only 9,000 values, so collisions are likely. | L2044 | Use a timestamp plus random value, or a server-issued ID. |
| M3 | Prices, discount and delivery fee are read from editable localStorage, and totals are computed in the browser. | L1646, L1661, L2039–2042 | Recompute totals on the server from `data/products.json` / the Sheet. |
| M4 | Apps Script admin page sets `XFrameOptionsMode.ALLOWALL` (can be framed anywhere, so clickjacking). `create_order` has no validation or rate limit (spam rows). | `CarInteriorBackend.gs` L46–48, L63 | Use the default framing; validate fields and length; add a honeypot or captcha. |
| M5 | The product modal has `<img id="modalMainImg" src="">`, which requests the page itself and shows as a broken image until the modal opens. | `index.html` | Leave `src` out until it's set. |
| M6 | **The site lives inside the Zindigi bank repo** as an untracked folder (`Zindigi_Rebranding/Zindigi.Rebranding/CarInterior-web`, ~240 MB). A `git add .` would commit it and its config to the bank's repo. | repo | Move it to its own repo/folder, or add it to `.git/info/exclude`. |

## 🟢 Low

- **L1. Inconsistent payment claims:** the top bar says "SAFEPAY / CARDS / JAZZCASH", the trust strip says "Safepay / Card / EasyPaisa / Raast".
  Show only what's actually enabled.
- **L2. Unproven trust claims:** "Verified Sellers", "7-Day Guarantee" and "100% replacement" need a returns and warranty policy page.
- **L3. No analytics IDs:** `metaPixelId` and `ga4Id` are empty, so tracking is a no-op, although the code loads them conditionally.
- **L4. Small tap targets:** 70 buttons and links are smaller than 32 px on mobile. Aim for 44 px.

---

## ✅ What's good

- One `<h1>`, a descriptive `<title>`, `meta description`, canonical, Open Graph, `lang="en-PK"`.
- JSON-LD `AutoPartsStore` + `FAQPage` structured data.
- `robots.txt` plus a 38-URL `sitemap.xml`. **Every sitemap URL exists locally**, with static product, category and fitment pages.
- All 28 images have `alt` text, and product images are `loading="lazy"`.
- No console errors except the Safepay CDN certificate failure. DOMContentLoaded is ~0.7 s locally.

---

## Fix order (suggested)

1. **C1 + H2:** wire orders to the Apps Script/Sheet and add a phone field. *Without this you can't take orders.*
2. **C2:** hide "Pay Online" until a server-side Safepay session and webhook are done.
3. **C3 + C4:** remove the client admin/PIN and confirm or rotate the Safepay key.
4. **H1:** mobile header and cart.
5. **H4:** image compression (biggest speed and SEO win).
6. **H3, H5, M1–M6:** hardening before going live.

---

## Fix log (2026-11-17)

Backups of the original `index.html`, `js/config.js` and `CarInteriorBackend.gs` were taken before editing.

| ID | Status | What changed |
|---|---|---|
| **C1** | ✅ Fixed in code | Checkout now `POST`s the order (as JSON, `text/plain` to avoid a CORS preflight) to `ordersWebhookUrl`, the Apps Script backend. "Received" is shown only when the backend returns `ok: true`. If the URL is empty or the call fails, the customer is told plainly to **send** the pre-filled email, and the order isn't treated as placed. Orders are no longer stored in the customer's browser, and old `cipk_*` localStorage data (incl. PII) is cleared on load. |
| **H2** | ✅ Fixed | Required **mobile number** (`03XXXXXXXXX`, validated in browser and on server). Email is now optional. |
| **M2** | ✅ Fixed | Order ID = `CIPK-YYMMDD-HHMMSS-XXXX` instead of a 4-digit random number. |
| **C2** | ✅ Fixed (online pay disabled) | The fake Safepay flow is gone and online payment is **off**, so checkout is COD-only. Orders can never be "paid" from the browser, because the backend always writes `status = "new"`. The "Pay online 10% OFF" top banner is hidden while online pay is off. |
| **H3** | ✅ Fixed | The unpinned `unpkg …safepay-js@latest` script is removed. |
| **C3** | ✅ Fixed | Removed the public **Admin** button, the client admin view (orders, prices, settings, Safepay key editor), the PIN prompt and `adminPin: "4829"`. The admin is the Apps Script page (`WEB_APP_URL?page=admin`, `ADMIN_TOKEN`). |
| **C4** | ⚠️ Removed from site, **action needed** | `safepayKey` removed from `config.js` and from the deleted admin markup. **Confirm in the Safepay dashboard whether `sec_e1cc…` was a secret key, and rotate it if so.** It was in public files. |
| **M3** | ✅ Partly | Prices, discount and fee can no longer be overridden from localStorage. Totals are still computed in the browser. Re-pricing on the server is a later step. |
| **M4** | ✅ Fixed | The Apps Script admin uses default framing (`ALLOWALL` removed). `create_order` validates name, phone and address, caps field lengths, neutralises spreadsheet formulas (`=`, `+`, `-`, `@`), and uses server time. |
| **M1** | ✅ Partly | The Apps Script admin now escapes `order_id` and `status` (other fields were already escaped). The storefront's product rendering still uses `innerHTML` with catalog data, which is low risk now that only the page itself supplies that data. |

**Tested in the browser** (with `fetch` stubbed, so nothing was sent): Admin button, admin view, PIN, Safepay key and
script are all gone. Checkout shows COD only. An invalid phone is blocked. A valid order sends the expected payload
(customer, phone, items, subtotal 4,500 + shipping 250 = total 4,750, `Cash on Delivery`). The success message
shows, the cart clears, and there are no JavaScript errors.

### Go-live steps (owner)
1. **Google Sheet:** tab `Orders`, row 1 = the 27 headers in `HEADERS` in `CarInteriorBackend.gs`, in that order.
2. **Apps Script:** paste `CarInteriorBackend.gs` + `Admin.html`, set `SHEET_ID`. In Script properties, set
   `ADMIN_TOKEN` = a long random password. Deploy as a Web app (Execute as **Me**, access **Anyone**).
3. Put the web-app URL in `js/config.js` → `ordersWebhookUrl`.
4. Place one real test order and check that the row appears in the Sheet and in `WEB_APP_URL?page=admin`.
5. **Safepay:** confirm or rotate the old key (C4). Keep online pay off until a server-side checkout session and a
   signature-verified webhook exist.
6. Don't deploy the older `google-apps-script/OrdersWebhook.gs`. It's superseded and has no validation.

### Still open
- **Copy still advertises online "10% OFF + free delivery"**: the hero text, trust strip, the "How do I get 10% off?" FAQ
  and the FAQ JSON-LD. Edit them, or leave them until Safepay is live.
- **H1** mobile header and cart, **H4** images (14 MB first view), **H5** HTTPS and security headers, **M5** empty `src`,
  **M6** the site folder sits inside the Zindigi repo, **L1–L4**.
- `js/checkout.js`, `js/tracking.js` and `js/main.js` aren't loaded by `index.html`, so they're dead code.

### Fix log, round 2 (2026-11-17): H1 mobile header, H4 images

| ID | Status | What changed |
|---|---|---|
| **H1** | ✅ Fixed | Below 600 px the header wraps into two rows: **logo + Cart** on top (Cart 44 px tall, always on screen), then **full-width search**, which was hidden on phones before (16 px font stops iOS zoom). "Become a Seller" moves to the footer on mobile. Tested at 375 px: no horizontal scroll (scroll width 375), Cart at x 242–355. |
| **H4** | ✅ Fixed (home page) | New `scripts/optimize-images.py` (Pillow) builds `images-opt/thumb/*.webp` (720 px) and `images-opt/full/*.webp` (1400 px), with EXIF rotation applied. **All 104 photos: 233.7 MB → 3.1 MB thumbnails + 8.5 MB detail images.** Cards, cart and modal thumbnails use the thumbnails, and the modal main image uses `full`. If a WebP is missing, `onerror` falls back to the original JPG. Logo **717 KB → 1.9 KB** (`logo-96.webp`), plus a real `favicon-64.png` and `apple-touch-icon.png`. |
| L4 | ✅ Partly | Mobile Cart and search are now ≥ 44 px tap targets. |

**Measured:** desktop first view **~14 MB → ~0.2 MB**. On mobile, scrolling the catalog loaded 15 cards in **472 KB** (originals ≈ 33 MB),
and the product modal image is **48 KB** (1050×1400). No original JPGs were requested, there were no broken images, and there were no new console errors.

**Re-run after adding photos:** `python scripts/optimize-images.py` (it skips images that are already up to date). Upload `images-opt/`
and the new `assets/*.webp|png` with the site.

**Still open after round 2**
- The static SEO pages (`/p/…`, `/categories/…`, `/fitment/…`) and `og:image` still point to the original JPGs. Switch them to
  `images-opt/full/…webp` (or a 1200×630 JPG for `og:image`) in `scripts/build-seo-pages.py`.
- Product cards still say "10% OFF if Paid Online", and the hero, trust strip and FAQ still advertise the online discount (see round 1).
- **H5** HTTPS and security headers, **M5** empty `src`, **M6** the site folder sits inside the Zindigi repo, **L1–L3**.

### Fix log, round 3 (2026-11-17): static SEO pages on optimized images

- **`scripts/optimize-images.py`** also builds `images-opt/og/*.jpg` (1200 px JPG, ~112 KB avg) for social previews and schema.
- **`scripts/build-seo-pages.py`** now emits:
  - Product hero → `<picture>` with `images-opt/full/*.webp` (srcset URL-encoded, because file names contain spaces), original JPG as fallback.
  - Category cards → `<picture>` with `images-opt/thumb/*.webp`.
  - Product pages get an **`og:image`** (they had none) + `twitter:card`, and the Product schema `image` uses the og JPG.
  - Favicon → `favicon-64.png`.
- Home page `og:image` and store schema image → `images-opt/og/008/008 (1).jpg` (141 KB, was ~3 MB).
- **Regenerated all 37 pages** (26 product, 5 category, 6 fitment). A diff against the backup shows **only image, favicon
  and og lines changed**. `sitemap.xml` and `data/product-slugs.json` are unchanged.
- **Tested:** the product page hero loads `full/…webp` (1400 px, **118 KB** vs ~2.5 MB). In a fresh tab, the category page loads
  11 WebP thumbnails and **no original JPGs**, with no broken images.

**Build order after adding or changing photos:** `python scripts/optimize-images.py` → `python scripts/build-seo-pages.py`.

### Fix log, round 4 (2026-11-17): M6 resolved

- Site moved **out of the Zindigi repo** to `C:\Users\qasim.faridi\source\repos\CarInterior` (482 files, 259 MB).
  It was never committed, staged or stashed in Zindigi, and `git status` there no longer shows it.
- The local preview server (`python -m http.server 8765`) was still pointing at the old path. Restart it from the new folder.
