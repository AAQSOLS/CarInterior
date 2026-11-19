# CarInterior.pk — launch checklist

**Site folder:** `C:\Users\qasim.faridi\source\repos\CarInterior`  
**Full runbook:** [`GO-LIVE-RUNBOOK.md`](./GO-LIVE-RUNBOOK.md) · Pre-flight: `.\scripts\verify-go-live.ps1`

## Preview locally (see the site now)

```powershell
cd C:\Users\qasim.faridi\source\repos\CarInterior
python -m http.server 8777
```

Open **http://localhost:8777/** (or run `.\scripts\preview.ps1`).

## 1. Orders backend (do before ads)

1. Create a Google Sheet → put its ID in Apps Script **Script properties** as `SHEET_ID` (see `GO-LIVE-RUNBOOK.md` A1).
2. Deploy **CarInteriorBackend.gs** as web app (Anyone can access).
3. Paste the `/exec` URL into `js/config.js` → `ordersWebhookUrl`.
4. Test checkout: cart → COD → should show **✅ Order received** (no email fallback).

Admin: `YOUR_WEB_APP_URL?page=admin` with `ADMIN_TOKEN` in Script Properties (see `ORDER-ADMIN-SYSTEM.md`).

## 2. Upload to Nexus (cPanel)

Upload **everything** in this folder to `public_html`, including:

- `index.html`, `sitemap.xml`, `robots.txt`, `.htaccess`
- `images/`, **`images-opt/`**, `assets/`, `css/`, `js/`, `data/`, `p/`, `categories/`, `fitment/`

Enable **SSL** for `carinterior.pk`.

## 3. Google (free traffic)

1. [Search Console](https://search.google.com/search-console) → `https://carinterior.pk`
2. Submit `https://carinterior.pk/sitemap.xml` (38 URLs)
3. GBP website = same URL

## 4. Config (`js/config.js`)

| Setting | Purpose |
|---------|---------|
| `ordersWebhookUrl` | **Required** for live orders |
| `enableOnlinePay` | `false` until Safepay is server-side |
| `metaPixelId` / `ga4Id` | When you run ads |

No client-side admin PIN or secret keys in this file.

## 5. Test COD order

1. Add **Y6 projector** (CI-PJ-008) to cart.
2. Checkout with mobile `03XXXXXXXXX`, Karachi address.
3. Confirm success alert or fix webhook.

## 6. Catalog / SEO maintenance

```powershell
python scripts/optimize-images.py
python scripts/build-seo-pages.py
```

Re-upload changed folders after new photos.