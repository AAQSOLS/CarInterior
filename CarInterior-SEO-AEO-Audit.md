# CarInterior.pk — SEO & AEO Audit

**Date:** 14 November 2026  
**Scope:** `CarInterior-web/` — static site, WhatsApp checkout (no Shopify)  
**AEO** = Answer Engine Optimization (Google AI Overviews, ChatGPT, Perplexity, etc.)

---

## Executive scorecard (static site as built)

| Area | Score | Status |
|------|-------|--------|
| Technical SEO basics | 7/10 | Meta, canonical, OG — add sitemap when on production domain |
| On-page (keywords) | 6/10 | Good structure; need model pages + real copy |
| Local SEO | 5/10 | JSON-LD Store; **must** match Google Business Profile NAP |
| Schema / structured data | 8/10 | Organization, WebSite, Store, FAQPage in HTML |
| AEO (AI-friendly facts) | 7/10 | Clear FAQ, entity name, COD — expand “how to order” |
| Meta Ads readiness | 8/10 | Pixel + events wired; **add Pixel ID** in config |
| Affiliate readiness | 7/10 | `?ref=` capture + order log column |
| Order records | 7/10 | Sheet webhook + local backup |

**Before ads spend:** Pixel ID live, test events in Events Manager, Sheet receiving rows.

---

## SEO checklist

### Done on static site

- [x] Unique `<title>` with Pakistan + COD intent
- [x] Meta description (&lt; 160 chars)
- [x] `lang="en"` (add `ur` content blocks in body)
- [x] Canonical URL placeholder
- [x] Open Graph + Twitter Card tags
- [x] FAQ visible on page (matches FAQ schema)
- [x] Mobile viewport + responsive layout
- [x] Semantic headings (one H1)
- [x] Internal anchor nav (shop by car, FAQ)

### To do before go-live

- [ ] **Production domain** `https://carinterior.pk` on all canonicals (upload `CarInterior-web` to host)
- [ ] `robots.txt` + `sitemap.xml` at domain root (included in repo)
- [ ] **Google Search Console** property verified
- [ ] **Page per model:** `/collections/toyota-corolla-seat-covers` etc.
- [ ] Product schema (`Product` + `Offer` + `priceCurrency PKR`)
- [ ] Image `alt` text with model + product
- [ ] Core Web Vitals (compress images, lazy-load)
- [ ] **hreflang** if Urdu pages added later

### Target keywords (Pakistan)

| Priority | Keyword / page |
|----------|----------------|
| P0 | corolla seat covers pakistan |
| P0 | car floor mats 9d pakistan |
| P0 | car interior accessories pakistan |
| P1 | civic seat cover cod |
| P1 | car interior lights pakistan |
| P1 | daihatsu mira seat cover |
| P2 | car interior rawalpindi (local + GBP) |

Head term `car interior` (~12/mo) — use in brand/footer, not sole focus.

---

## AEO checklist (AI search)

AI systems cite pages that state **clear facts** in plain language.

### Done / partial

- [x] Entity: **CarInterior.pk** = car interior accessories, Pakistan, COD
- [x] FAQ: delivery time, COD, fit confirmation, returns
- [x] Structured FAQPage JSON-LD
- [x] Geographic: Rawalpindi base, nationwide delivery stated

### Improve for AI citations

- [ ] Add short **“What is CarInterior.pk?”** paragraph (2–3 sentences) on homepage
- [ ] **How to order** numbered list: WhatsApp → confirm model → COD delivery
- [ ] **Price band** example: “Seat covers from Rs X” (update when live)
- [ ] **Contact** in schema same as WhatsApp on site
- [ ] Blog/guide: “How to choose seat cover size for Corolla in Pakistan” (1 article = strong AEO)

### AEO test prompts (monthly)

Ask ChatGPT / Google AI:

- “Where to buy car seat covers online in Pakistan with COD?”
- “Car interior accessories shop Rawalpindi”
- “9D floor mats Honda Civic Pakistan”

Track if CarInterior.pk appears after 8–12 weeks of content + GBP.

---

## Meta Ads & Pixel readiness

### Implemented in `js/tracking.js`

| Event | When |
|-------|------|
| `PageView` | Load (if `metaPixelId` set) |
| `Contact` | WhatsApp order / generic WA click |
| `WhatsAppOrderIntent` (custom) | Product WA with order ref |
| `Lead` | Contact form submit (wire in main.js) |

### Your setup steps

1. **Meta Business Suite** → Events Manager → Create **Pixel**
2. Paste Pixel ID in `js/config.js` → `metaPixelId`
3. Install **Meta Pixel Helper** Chrome extension → click WA button → verify events
4. Create **Custom conversion** on `WhatsAppOrderIntent` (optional)
5. **Aggregated Event Measurement** — prioritize: Purchase (later), Contact, Lead
6. iOS / ATT: expect under-reporting; plan **Conversions API** later (`metaConversionsApiToken`)

### Ad landing URLs

```
https://carinterior.pk/?utm_source=meta&utm_medium=paid&utm_campaign=corolla_covers
https://carinterior.pk/?ref=CI-ALI&utm_source=meta&utm_medium=paid
```

Affiliate `ref` is stored and logged on each WhatsApp order.

### Pixel on this stack

Pixel loads from `js/config.js` + `js/tracking.js` on every page. No theme app needed. When you add more `.html` pages, include the same three scripts in `<head>` / before `</body>`.

---

## Affiliate (future) — current foundation

| Feature | Status |
|---------|--------|
| URL `?ref=CODE` | 30-day localStorage |
| Logged on order row | `affiliate` column |
| WhatsApp message includes ref | Yes |
| Payout dashboard | **Not built** — use Sheet pivot later |
| Seller multi-vendor | Playbook Phase 3 |

**Affiliate link format:**  
`https://carinterior.pk/?ref=CI-SADDAR01`

---

## Order records (WhatsApp-first)

### Flow

1. Customer clicks **Order on WhatsApp** → system generates `CI-2026-00001`
2. Row sent to **Google Sheet** (if webhook configured)
3. Backup in browser `localStorage` (`ci_order_backlog`) if webhook fails
4. Customer message includes **Ref** + optional **Affiliate**

### Ops after WhatsApp chat

Manually update Sheet columns or add tab **Orders_Status**:

| order_id | ops_status | customer_phone | delivered | cod_collected |
|----------|------------|----------------|-----------|---------------|

Statuses: `whatsapp_started` → `confirmed` → `shipped` → `delivered` → `cancelled`

### Console API (future)

`window.CarInteriorTracking.logOrder({ order_id, status: 'confirmed', customer_phone: '03...' })`

---

## Risks & fixes

| Risk | Fix |
|------|-----|
| Pixel fires without ID | Empty ID = no script load (safe) |
| `no-cors` can’t read Sheet response | Check Sheet manually; use doGet test URL |
| Duplicate order IDs | Move seq to Sheet (Phase 2) or server |
| Fake Meta events | Test only on staging until ID is production |

---

## 30-day SEO/AEO action plan

| Week | Task |
|------|------|
| 1 | GSC, GBP, Pixel ID, Sheet webhook live |
| 2 | 6 model pages (e.g. `corolla.html`, `civic.html`) |
| 3 | 4 Reels + embed on site or GB posts |
| 4 | 1 guide article + FAQ update + re-run AI prompt test |

---

*Update this audit after `carinterior.pk` is live and first Meta campaign runs.*