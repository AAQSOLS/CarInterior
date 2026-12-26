# CarInterior.pk: Real Backend Spec (replaces Google Sheet + Apps Script)

**Builder:** Cursor · **QA:** Claude (results in `BUGS.md`; GAS/marketplace history in `BUGS-ARCHIVE-GAS.md`) · **Owner:** Qasam · **Date:** 2026-11-18
**Decisions (owner):** ASP.NET Core + PostgreSQL · hosted on the owner's own Windows server · a separate React app for the admin and seller panels.
**Status:** Ready to build, phase by phase (§9). Each phase has acceptance criteria that QA will test.

---

## 1. Architecture

```
Customers ──► carinterior.pk (static storefront: HTML/JS/WebP; unchanged)
                    │  fetch/sendBeacon
                    ▼
            api.carinterior.pk ──► ASP.NET Core API (.NET 10 LTS, Kestrel, Windows Service)
                    │                     ├─ PostgreSQL 17+ (same server, local only)
Owner / shops ──► panel.carinterior.pk     ├─ BackgroundService workers (notifications, digests, event flush)
                  (React SPA, built files  └─ WhatsApp Cloud API + SMTP (outbound only)
                   served by the API)
All public traffic ──► Cloudflare (DNS, TLS, WAF, rate limiting) ──► Cloudflare Tunnel ──► Windows server
```

- **No open inbound ports** on the Windows server. `cloudflared` runs as a Windows service and connects outbound to Cloudflare.
  This hides the server's IP, gives free TLS, and works without a static IP.
- **The storefront stays static.** Host it on Cloudflare Pages (or the current cPanel host) so it **stays up even when the
  Windows server is down**. Checkout already handles a backend outage: it shows "Order NOT confirmed" with the email hand-off (CI-001).
- **One deployable:** the API project also serves the React build at `panel.carinterior.pk` (`UseStaticFiles` + SPA fallback).

## 2. Self-hosting on a Windows server: required safeguards

| Risk | Required safeguard |
|---|---|
| Power cuts / load-shedding | UPS sized for ≥ 30 min. Windows set to auto-start after power restore (BIOS). API, PostgreSQL and `cloudflared` as **auto-start Windows services** |
| Internet outage | Storefront on Cloudflare (always up) + checkout hand-off. Uptime monitor (UptimeRobot / Cloudflare Health Check) alerting the owner by WhatsApp/email when `/health` fails for 3 min |
| Disk failure / ransomware | Nightly `pg_dump` (encrypted, 30-day retention) to **off-site** storage (e.g. Backblaze B2 / OneDrive / S3) plus a weekly restore test. Keep the `appsettings` secrets backup separately |
| Unpatched OS | Windows Update auto-install at 04:00 with auto-restart. Services must survive reboots (tested) |
| Exposed database | PostgreSQL listens on `127.0.0.1` only. Strong `postgres` password. The app uses a least-privilege DB user (no superuser) |
| Secrets | No secrets in the repo. Use Windows environment variables or `appsettings.Production.json` outside the repo, ACL-restricted to the service account. Options: connection string, WhatsApp token, SMTP password, JWT/cookie keys, Turnstile secret |
| Service account | Run the API as a dedicated low-privilege Windows account, not Administrator |

## 3. Data model (PostgreSQL, EF Core migrations)

| Table | Key columns |
|---|---|
| `sellers` | id (`S001`…), name, slug, city, area, address, hours, facebook_url, public_whatsapp, whatsapp_e164 (private), email (private), status (`active`/`paused`), commission_pct (0), consent_on_file, created_at |
| `products` | sku (PK), seller_id (FK), name, brand, category, socket, tier, price (int PKR), images (jsonb), specs (jsonb), cars, active |
| `orders` | id (parent, `CIPK-…`), idempotency_key (unique), customer_name, customer_phone, customer_email, city, address, car_model, payment_method (`COD`), subtotal, delivery_total, total, utm/affiliate/fbclid, page_url, created_at |
| `sub_orders` | id (`{parent}-{seller}`), order_id (FK), seller_id (FK), subtotal, shipping, total, status (`new`/`confirmed`/`dispatched`/`delivered`/`cancelled`/`returned`), status_reason, delivered_at |
| `order_items` | sub_order_id, sku, name (snapshot), qty, unit_price (snapshot), line_total |
| `outbox_notifications` | id, sub_order_id / order_id, channel (`wa_seller`, `mail_seller`, `wa_owner`, `mail_owner`), status (`pending`/`sending`/`sent`/`failed_retry`/`needs_manual`/`gave_up`), attempts, next_attempt_at, claimed_at, last_error, created_at |
| `seller_applications` | id, shop_name, contact_person, phone, city, area, categories, social_link, consent, status, created_at, decided_at |
| `event_daily` | (date, sku) PK, seller_id, views, add_to_cart, checkout_started, orders, whatsapp_clicks |
| `settlements` | week_start, seller_id, online_orders, gross_paid, refunds, payout_due, paid_on, reference (Phase 1b) |
| `users` | ASP.NET Core Identity: owner/admin and seller users (seller_id claim), password hash, 2FA (TOTP), lockout |
| `audit_log` | who, action, entity, entity_id, before/after (no PII beyond IDs), at |
| `stock_items` | id, code (unique, upper-case), name, unit (`pair`/`piece`), product_sku (optional FK, not used for counting yet), note, active, created_at, sale_price (selling price, optional), on_rate_list, price_updated_at |
| `stock_purchases` | id, supplier, invoice_date, paid, note, created_by, created_at |
| `stock_movements` | id, stock_item_id (FK), kind (`purchase`/`sale`/`correction`), qty (signed), unit_cost (purchase rate), unit_price (optional sale price), channel (`shop`/`online`), purchase_id (FK), reverses_id (the row this one undoes, unique), note, who, at |

**Stock counting (owner only, added December 2026).** One shared count per item for the walk-in shop and the online orders, entered by
the owner. `stock_movements` is a ledger: rows are only added, a mistake is undone by a new row, and the count is `SUM(qty)`. A sale is never
refused for a low count (the shop restocks from the importer), so a count below zero means a purchase is not entered yet. The website does
not read stock: nothing goes out of stock by itself. **Purchase rates and supplier names live only in these tables and are served only by
`/api/v1/owner/stock/*` (owner role + 2FA).** They must never be added to `products`, to `data/*.json`, to the storefront build, to the feed,
to a seller response or to `audit_log`. `StockLeakGuardTests` and `scripts/test-storefront.js` fail the build if that changes. The catalogue
sync does not touch these tables.

**Customer rate list (no login, added December 2026).** `GET /rates` (a page) and `GET /api/v1/rate-list` (the same list as JSON) show
the stock items the owner ticked ("Show on the customer rate list"): **name, unit and selling price, nothing else**. No code, count, note,
purchase rate or supplier. `RateListService` selects those three columns only, the page runs no script (its policy allows its own style
block and nothing more), it asks search engines not to index it, and both routes use the public rate limit. An item needs a selling price
before it can be ticked; a hidden item or a price of 0 takes it off the list. The name is shown as the owner typed it, so private words
belong in the note. `RateList:Brand`, `RateList:OrderUrl` and `RateList:OrderText` set the heading and the button under the list.
`RateList:Hosts` names the customers' own host (rates.carinterior.pk): there the front page `/` is the list itself, on every other host
`/` leads to the panel. `RateList:PublicUrl` is the address the owner's Stock page shows and copies.

**Prices and `seller_id` come only from `products`.** `products.json` / `sellers.json` remain the build source for the storefront.
Add a `scripts/import-catalog` command (or an admin "Sync catalog" button) that upserts them into PostgreSQL. **Fail the build if the API catalog and
`products.json` differ** (replaces `Catalog.gs`).

## 4. Public API (storefront)

Base: `https://api.carinterior.pk/api/v1`. CORS allows **only** `https://carinterior.pk` (plus `http://localhost:8777` in Development).

| Endpoint | Rules (carry over every verified fix from `BUGS.md`) |
|---|---|
| `POST /orders` | Body as today (`items[{sku,qty,price}]`, customer fields, `order_id` used as the **idempotency key**, `total`). **Server re-prices** from `products`. Mismatch → `409 {error:"price_changed", prices, delivery_fee_per_seller, free_delivery_from_per_seller, total}`. Split by seller (one `sub_order` each). Delivery per seller: Rs 250 (`Orders:DeliveryFeePerSeller`), or Rs 0 when that seller's items total Rs 3,000 or more (`Orders:FreeDeliveryFromPerSeller`, default 3000; 0 = never free). Example: shop A Rs 4,500 (free) + shop B Rs 900 (Rs 250) = Rs 250 delivery. `js/config.js` `codDeliveryFee` and `freeDeliveryFromPerSeller` must match, or the storefront's total gets `price_changed`. Same key + phone → original `200` response (MP-010). Caps: 30 lines, qty 1–20 per merged SKU, error over 20 (MP-014). Honeypot + Cloudflare Turnstile token verified server-side (MP-004). Rate limits: per phone 3/10 min, global configurable (default 60/h, owner-alerted when hit). Order + sub-orders + items + outbox rows in **one DB transaction** (MP-021/022). Response `201 {ok, order_id, total, delivery_fee_total, sub_orders[{order_id, seller_id, seller_name, subtotal, shipping, total}]}` |
| `POST /seller-applications` | Validation as today (03 mobile, https FB/IG only, consent), honeypot + Turnstile, per-phone and daily limits (MP-020), one owner alert |
| `POST /events` | `{event, sku, sid}`. Only known events and SKUs (MP-013). Counted **in memory** (ConcurrentDictionary) and flushed to `event_daily` every 60 s. Per-sid and per-SKU/day ceilings. **Never blocks or slows orders** (MP-006). Returns `204` |
| `GET /health` | `200` with DB check (for the uptime monitor). No details to the public |

Errors: known validation messages only. Anything else → `500 {error:"server_error"}` with a correlation ID, details only in logs (MP-019).
**Storefront change:** `ordersWebhookUrl` becomes an `apiBaseUrl`. The storefront calls the endpoints above and keeps the existing UI flows (hand-off, price_changed,
idempotent retry). `Content-Type: application/json` is fine now (real CORS).

## 5. Notifications (outbox pattern; replaces MP-021…034 workarounds)

- Rows are written in the order transaction. A `BackgroundService` polls every 15 s and **claims** with
  `UPDATE … SET status='sending', claimed_at=now() WHERE id IN (SELECT id … WHERE status IN ('pending','failed_retry') AND next_attempt_at<=now() ORDER BY id LIMIT 20 FOR UPDATE SKIP LOCKED) RETURNING *`.
  Send **outside** the transaction, then record the result. `sending` older than 10 min goes back to `pending` (MP-032). There's only one worker per process, but SKIP LOCKED keeps it safe anyway.
- **Seller:** WhatsApp template `new_order_seller`. If it isn't `sent` → email the seller. **Done when either succeeds** (MP-030).
- **Permanent config errors** (WhatsApp not configured / no number): skip WhatsApp, email only. If no channel works → `needs_manual` with one
  owner "[Action needed]" (MP-033).
- **Caps** (WhatsApp/email daily and hourly, per channel, configurable): mark `failed_retry` with `next_attempt_at` = next window. No attempt
  used (MP-031). Transient errors: exponential backoff, max 5 attempts → `gave_up`.
- **Owner:** one summary per parent order (WhatsApp, else email) (MP-005). An **attention digest** whenever new `needs_manual` / `gave_up` /
  stuck (> 15 min) items appear (max 1/h) (MP-023/034).
- **Daily digest** at 21:00 Asia/Karachi (use `TimeZoneInfo` "Pakistan Standard Time"). One per active seller with activity, marked
  approximate. Idempotent per seller per day (MP-008).
- WhatsApp Cloud API through a typed `HttpClient` + Polly timeout (10 s). Template parameters sanitised (no newlines, ≤ 200 chars) (MP-018).

## 6. React panel (`/panel`): owner admin + seller panel

- **Stack:** Vite + React + TypeScript, TanStack Query, React Router, a simple component library (e.g. Mantine or shadcn/ui). Built files are served
  by the API. Mobile-first: shop owners will use phones.
- **Auth:** ASP.NET Core Identity with **cookie auth** (HttpOnly, Secure, SameSite=Strict) + antiforgery token on mutations. No JWT in localStorage.
  - Owner: email + password + **TOTP 2FA** (required). Lockout 5 fails / 15 min **per account**, plus Cloudflare rate limiting on `/auth/*` (replaces MP-009/026).
  - Seller users: created by the owner per shop (invite link, set password). Role `seller` + claim `seller_id`.
  - Every API query is scoped server-side by role/claim (MP-004 §4 isolation). QA will test crafted requests across sellers.
- **Owner screens:** Dashboard (today's orders, pending/needs-manual alerts, worker last run, uptime); Orders (grouped by parent, filters,
  CSV export for couriers); Sellers (add/pause, invite users); Applications (approve → creates the seller, **atomically, with the button disabled while saving**,
  MP-011); Products (read-only view of the synced catalog + "Sync catalog"); Interest (daily stats); Settlements (Phase 1b);
  Stock (count per item, purchase invoices with rates and supplier, shop and online sales entered by hand, count corrections, undo,
  selling price per item and the tick that puts an item on the customer rate list).
- **Seller screens:** My orders (new first), order detail (items, customer name/phone/address only for **their** sub-orders), status
  updates (new → confirmed → dispatched → delivered; cancel/return with a reason), My interest (daily stats).
- Status changes are written to `audit_log`.

## 7. Cross-cutting

- **Validation:** FluentValidation; phone `^03\d{9}$`; length caps as in Apps Script (`clean_` limits); strip control characters and newlines in single-line fields.
- **Logging:** Serilog to rolling files + Windows Event Log; **no PII** in logs (mask phones as `03xx…67`), correlation IDs.
- **Rate limiting:** ASP.NET Core `RateLimiter` (per IP via `CF-Connecting-IP`, trusting it only from Cloudflare IP ranges) + Cloudflare WAF rules.
- **Config:** every cap and limit lives in `appsettings` (not code constants).
- **Security headers:** API sends HSTS, `X-Content-Type-Options`, `Referrer-Policy`; the panel gets a strict CSP (no inline scripts; it's a built SPA).
- **Tests:** xUnit + **Testcontainers (real PostgreSQL)** for pricing, split, idempotency, outbox claim/retry/caps, seller isolation, rate
  limits; Playwright smoke tests for the panel and the storefront checkout against a local API. **Port every scenario from
  `scripts/test-gas-backend.js`** so no verified behaviour regresses.

## 8. Migration

- Apps Script was never deployed with real orders, so there's **no data to migrate**. Import the catalog + sellers from JSON.
- Keep `google-apps-script/` in the repo marked **deprecated** until the API is live, then delete it. Don't deploy both.

## 9. Phases (Cursor marks each "BE-Pn ready for QA" in `BUGS.md`)

| Phase | Scope | QA acceptance |
|---|---|---|
| **BE-P1** | Solution skeleton (`src/CarInterior.Api`, `src/CarInterior.Domain`, `tests/…`), PostgreSQL + EF migrations, catalog/sellers import, `/health`, Serilog, config, Windows-service hosting | Fresh clone → `dotnet test` green; migrations create the schema; import matches `products.json` exactly |
| **BE-P2** | `POST /orders` (pricing, split, idempotency, limits, Turnstile, outbox rows) + storefront switched to `apiBaseUrl` | All checkout scenarios from the previous QA rounds pass against the local API; DB transaction rollback test |
| **BE-P3** | Notification worker (outbox, WhatsApp/email, caps, needs_manual, attention digest) + daily digest | Outbox tests: no duplicate sends, retries, caps don't burn attempts, email fallback counts as done |
| **BE-P4** | Auth (Identity, cookies, 2FA owner, seller invites) + React panel (owner + seller screens) | Cross-seller access attempts all `403/404`; lockout; CSRF; mobile layout |
| **BE-P5** | `/events` + `/seller-applications` + Interest screen | Event flood doesn't slow `/orders` (load test); approval atomicity |
| **BE-P6** | Deployment runbook for the Windows server: services, Cloudflare Tunnel, backups + restore test, uptime monitor, update policy | QA walks through the runbook on the real server with the owner; reboot and power-cut drill |

**Phase 1b (online payments)** comes after BE-P6: Safepay checkout session created server-side, verified webhook, weekly settlements (see
`MARKETPLACE-PHASE1.md` §6).

## 10. Owner inputs needed
1. **Server:** Windows version, CPU/RAM/disk, UPS, internet connection. Minimum: 4 cores, 8 GB RAM, SSD, UPS.
2. **Cloudflare:** move the `carinterior.pk` DNS to Cloudflare (free plan) and create the Tunnel. The runbook will give the steps.
3. **Email:** an SMTP sender (e.g. Zoho Mail / Google Workspace / a transactional provider) for `orders@carinterior.pk`.
4. **WhatsApp:** Meta Business + WhatsApp Business Platform number and templates (unchanged from the previous plan).
5. **Interim: DECIDED 2026-11-19, wait for the real backend.** Don't deploy the Apps Script backend. The site goes live only
   after BE-P6 passes QA. Until then, `ordersWebhookUrl`/`apiBaseUrl` stays empty in production, so checkout shows "unavailable". Cursor:
   mark `google-apps-script/` as deprecated in `GO-LIVE-RUNBOOK.md` and take its deploy steps out of the runbook.
