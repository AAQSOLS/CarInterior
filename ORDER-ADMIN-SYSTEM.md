# CarInterior.pk — Order + ads tracking + Admin

**Proper system without Shopify:** public website → database (Google Sheet) → password admin.

---

## Architecture

```
Customer (carinterior.pk)
    │  Place order form + Meta Pixel (utm, fbclid, ref)
    ▼
Google Apps Script (CarInteriorBackend.gs)
    │  create_order
    ▼
Google Sheet "Orders"  ←──  Admin UI (?page=admin)
    │                         list / stats / status update
    ▼
You: confirm → ship COD → mark delivered
```

| Piece | Role |
|-------|------|
| **Website** `index.html` + `checkout.js` | COD form, catches ads |
| **Sheet** | Order database |
| **Apps Script** | API + admin |
| **Meta Pixel** | `InitiateCheckout`, `Lead`, `WebsiteOrder` |
| **Admin** | Not on public site — Google-hosted |

---

## Setup (one time, ~45 min)

### 1. Google Sheet

Create spreadsheet. Tab **Orders**, row 1 headers (copy exactly):

```
order_id | recorded_at | status | channel | product | sku | car_model | price_pkr | customer_name | customer_phone | customer_city | customer_address | affiliate | utm_source | utm_medium | utm_campaign | utm_content | fbclid | page_url | notes
```

### 2. Apps Script

1. Extensions → Apps Script  
2. Add files: `CarInteriorBackend.gs` + `Admin.html` (from `google-apps-script/`)  
3. Set `SHEET_ID` in **Script properties** (not in code). Full steps: `GO-LIVE-RUNBOOK.md` A1  
4. Project Settings → **Script properties** → add `ADMIN_TOKEN` = long random password (save in password manager); optional `NOTIFY_EMAIL` = `info@carinterior.pk` for email on each new order
5. Run **`setupSheets()`** once in the editor (safe to re-run; never deletes data)  
6. Deploy → Web app → Execute as **Me** → **Anyone**  
7. Copy deployment URL → `js/config.js` → `ordersWebhookUrl`

### 3. Admin URL (bookmark)

```
YOUR_WEB_APP_URL?page=admin
```

Login with `ADMIN_TOKEN`.  
**Do not** put admin on `carinterior.pk/admin` — keeps token off public hosting.

### 4. Meta Ads

- Pixel ID in `config.js`  
- Ad link:  
  `https://carinterior.pk/?utm_source=meta&utm_medium=paid&utm_campaign=corolla_covers&ref=CI-ALI`  
- Optimize for **Lead** or custom **WebsiteOrder** (after events show in Manager)

---

## Order statuses (admin)

| Status | Meaning |
|--------|---------|
| `new` | Form submitted |
| `confirmed` | Fit/price confirmed by phone |
| `shipped` | Courier booked |
| `delivered` | COD collected |
| `cancelled` | No sale |
| `returned` | RMA |

When you mark **delivered**, optionally fire offline conversion in Meta (manual or later CAPI).

---

## What gets tracked per order

| Field | Source |
|-------|--------|
| utm_source / campaign / content | URL or stored from first visit |
| affiliate | `?ref=` |
| fbclid | Meta ads click |
| page_url | Landing page |

**Admin stats:** today count, total, by campaign, by affiliate, by source (incl. `meta`).

---

## Daily workflow (low time)

1. Open **Admin** → filter **new** orders  
2. Call customer once → **confirmed** or **cancelled**  
3. Ship → **shipped** (+ tracking in notes)  
4. Courier paid → **delivered**  
5. Weekly: compare Sheet **utm_campaign** with Meta Ads Manager spend  

No open-ended WhatsApp shopping threads.

---

## Upgrade path (later)

| When | Upgrade |
|------|---------|
| 100+ orders/month | Supabase + React admin, or WooCommerce |
| Need inventory | SKU stock column + low-stock alert in Script |
| Meta accuracy | Conversions API (server) sending `delivered` |

---

## Files

| File | Purpose |
|------|---------|
| `js/checkout.js` | Form submit |
| `js/tracking.js` | Pixel + POST to backend |
| `google-apps-script/CarInteriorBackend.gs` | API |
| `google-apps-script/Admin.html` | Admin UI |

Legacy `OrdersWebhook.gs` has been deleted; it must not be in the Apps Script project (duplicate `doPost`).