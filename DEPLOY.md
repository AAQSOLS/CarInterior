# Deploy CarInterior.pk (static site)

> **Superseded (2026-11-20):** the real backend is built. Follow **`ops/GO-LIVE-CHECKLIST.md`** (owner steps) and **`ops/WINDOWS-SERVER-RUNBOOK.md`** (server, Cloudflare, backups). The storefront config key is now `apiBaseUrl` (set by `scripts/deploy/build-storefront.ps1`), not `ordersWebhookUrl`. Never publish the repository root: it contains the backend source.


**Source:** `C:\Users\qasim.faridi\source\repos\CarInterior`  
**Full go-live steps:** `GO-LIVE-RUNBOOK.md`

## Nexus / cPanel (carinterior.pk)

1. File Manager or FTP → `public_html`.
2. Upload **files inside** `CarInterior/` (not the folder wrapper).
3. Required folders: `images/`, **`images-opt/`**, `assets/`, `js/`, `css/`, `data/`, `p/`, `categories/`, `fitment/`, `partners/`, `policies/`.
4. Root files: `index.html`, `sitemap.xml`, `robots.txt`, `.htaccess`.
5. Set `ordersWebhookUrl` in `js/config.js` **before** or immediately after upload.
6. Enable **SSL** → uncomment HTTPS redirect in `.htaccess`.

## Verify upload

- `https://carinterior.pk/` — home + catalog
- `https://carinterior.pk/p/ci-pj-008-y6-h4-mini-led-projector-lens-headlight-pair/` — product page
- `https://carinterior.pk/policies/shipping/` — policies
- `https://carinterior.pk/sitemap.xml` — 42 URLs

## Netlify / Cloudflare Pages (alternative)

- Build command: *(none)*
- Publish directory: repository root of `CarInterior`
- Custom domain + HTTPS automatic

## After deploy

1. Run live COD test (`GO-LIVE-RUNBOOK.md` C1).
2. Search Console → sitemap.
3. GBP → website URL.

## Not uploaded to hosting

- `google-apps-script/` — lives only in Google Apps Script project
- **Do not upload** `ops/` or `scripts/` to production (local dev / QA only; `robots.txt` disallows `/ops/`)