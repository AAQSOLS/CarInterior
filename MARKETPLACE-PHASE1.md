# CarInterior.pk: Marketplace Phase 1 Spec

**Builder:** Cursor · **QA:** Claude (results go in `BUGS.md`) · **Owner:** Qasam · **Date:** 2026-11-17
**Status:** Ready to build. Build in the order of the sections below. Each section has acceptance criteria that QA will test.

---

## 0. Business rules (decided by owner)

| Rule | Decision |
|---|---|
| Sellers | 1–5 decoration shops to start (Hasnain Auto Decoration = seller #1) |
| Who delivers | **The seller**: CarInterior.pk sends the order, the seller ships it |
| COD | **The seller collects cash.** CarInterior.pk handles no COD money |
| Commission | **None for now.** Keep a `commission_pct` field (default `0`) so it can be switched on later without code changes |
| Online payment discount | **10%, funded by the seller**: the seller's payout is the discounted amount actually paid |
| Online payment payouts | CarInterior.pk collects, then pays each seller **weekly** for orders delivered **and** past the 7-day return window. Refunds are deducted from the next payout |
| Notifications | **WhatsApp to the seller** for every order. Interest/leads are reported as described in §5, not one message per view |
| Become a seller | Public application form → owner approves → seller goes live |

**Non-goals for Phase 1:** sellers adding their own products (the owner or Cursor adds them), automated bank payouts,
courier API booking, customer accounts.

---

## 1. Single product source with sellers

**Problem:** products exist twice: inline `initialProducts` in `index.html` (26) and `data/products.json` (26). Sellers are
identified by display name only (`seller: "Hasnain Auto Decoration"`).

**Build:**
- `data/sellers.json`, **public fields only**:
  ```json
  [{ "seller_id": "S001", "name": "Hasnain Auto Decoration", "city": "Rawalpindi",
     "area": "Azhar Shaheed Auto Market, Saddar", "status": "active" }]
  ```
  Never put phone numbers, WhatsApp numbers, emails or tokens in public files. They live only in the backend (§2).
- Every product in `data/products.json` gets `"seller_id": "S001"`. Keep `seller` (the display name) derived from `sellers.json`.
- `data/products.json` becomes the **only** source. `index.html` must stop carrying a separate copy. Either:
  - (preferred) `scripts/build-seo-pages.py` also writes the inline catalog into `index.html` between markers
    `<!-- CATALOG:START -->` / `<!-- CATALOG:END -->`, so the page stays one fast request with no runtime fetch; **or**
  - `index.html` fetches `/data/products.json` at load, with a loading skeleton.
- The seller filter (`#sellerFilter`) and the partner pages are generated from `sellers.json`.

**Acceptance:** changing a price in `products.json` and running the build updates the home page, the product page and the category pages. No product
data is hand-edited in `index.html`. All 26 products have a valid `seller_id`.

---

## 2. Backend: sellers and split orders (Apps Script + Sheet)

New tabs in the same Google Sheet:

| Tab | Columns |
|---|---|
| `Sellers` | seller_id, name, whatsapp_e164, email, city, address, status (`active`/`paused`), commission_pct (0), panel_token_hash, created_at |
| `Orders` | (existing 27 columns) **plus** `parent_order_id`, `seller_id`, `seller_status` |
| `Applications` | application_id, created_at, shop_name, contact_phone, city, area, categories, notes, status (`new`/`approved`/`rejected`) |
| `Events` | date, sku, seller_id, views, add_to_cart, checkout_started, orders (one row per sku per day, see §5) |
| `Settlements` | week_start, seller_id, online_orders, gross_paid, refunds, payout_due, paid_on, reference |

**Order split:** `create_order` receives one cart. The backend groups items by `seller_id` (looked up **server-side** from
the SKU; never trust a `seller_id` sent by the browser) and writes **one row per seller**:
- `parent_order_id` = the customer-facing ID (e.g. `CIPK-261117-140539-XHXT`)
- `order_id` = `parent_order_id + "-" + seller_id` (e.g. `…-S001`)
- Each row carries only that seller's items and subtotal. The delivery fee is per seller sub-order (each shop ships separately). Show the
  customer the total delivery fee at checkout **before** they confirm.

**Server-side price check:** the backend recalculates each line from its own price table, not from the browser. If the browser total
differs, reject with `price_changed` and show "Prices updated, please review your cart". (This closes audit item M3.)

**Acceptance:**
- A cart with items from S001 and S002 creates 2 rows with the same `parent_order_id` and correct per-seller items and totals.
- A tampered browser price is rejected.
- Existing protections stay: honeypot, rate limit, lock, unique IDs, formula-injection cleaning, CI-007 email cap.

---

## 3. WhatsApp notifications to sellers

**Use the official WhatsApp Business Platform (Meta Cloud API).** No unofficial or "WhatsApp Web" automation libraries: they break
WhatsApp's terms and get the number banned.

**Owner prerequisites** (Cursor writes these steps into `GO-LIVE-RUNBOOK.md`):
1. Meta Business account, then WhatsApp Business Platform. Add a **dedicated** phone number for CarInterior.pk.
2. Create and get approval for message templates (category **Utility**):
   - `new_order_seller`: "New order {{1}} for {{2}}. Items: {{3}}. Total {{4}} ({{5}}). Deliver to: {{6}}, {{7}}. Customer: {{8}}. Reply CONFIRM or open your panel: {{9}}"
   - `daily_interest_digest` (see §5)
3. Put `WA_PHONE_NUMBER_ID` and `WA_ACCESS_TOKEN` (a permanent system-user token) in **Script Properties**, never in repo files.

**Build:**
- After a sub-order row is saved, call the Cloud API with `UrlFetchApp` using the `new_order_seller` template to the seller's
  `whatsapp_e164`. Log the result in a `notify_status` column (`sent` / `failed: <reason>`).
- **Fallbacks:** if WhatsApp fails, email the seller (if set) and the owner. The order is never lost because a message failed.
- Also notify the owner (one message per parent order, not per sub-order).
- **Customer data shared with the seller:** only what's needed to deliver: name, phone, city, address, items, amount, payment method.

**Acceptance:** a test order sends one template message per seller and records `sent`. With a wrong token, the order is still saved, the
status is `failed: …`, and the email fallback goes out.

---

## 4. Seller panel

`WEB_APP_URL?page=seller`: a separate page from the owner admin.

- **Login:** each seller gets a long random token, generated by the owner in the admin. Only its **SHA-256 hash** is stored in `Sellers`.
  The token is shown once, and the owner can regenerate it.
- **Seller sees:** only rows where `seller_id` is their own. Statuses: `new → confirmed → dispatched → delivered`, or `cancelled` /
  `returned` (with a reason). Each change is time-stamped in `notes`.
- **Seller does not see:** other sellers' orders, the owner admin, settlements of other sellers.
- **Owner admin** (`?page=admin`) gains tabs for all orders (grouped by parent order), Sellers (add/pause/regenerate token),
  Applications (approve/reject), Interest (§5) and Settlements (§6).
- All cell output escaped (as `Admin.html` does today). Every admin/seller action is checked **server-side** (`requireSeller_(token)`
  returns the `seller_id`, and every query filters by it).

**Acceptance:** with seller A's token, requests for seller B's order IDs (including crafted `google.script.run` calls) are refused. A paused
seller can't log in. Tokens never appear in logs or in the Sheet in plain text.

---

## 5. Interest and leads (instead of a message per product view)

**Why not WhatsApp on every view:** a view carries no customer details, so there's nothing the shop can act on. Shops would get dozens
of meaningless messages a day and mute the number. Each business-initiated WhatsApp message is also billed by Meta.

**What to build:**
1. **Tracking (anonymous, no personal data):** `product_view`, `add_to_cart`, `checkout_started` and `order` per SKU. The browser sends
   lightweight events (`navigator.sendBeacon`) to the backend `track` action. The backend **aggregates per day** into `Events`. Don't store
   IP addresses or user agents. Rate-limit per session to stop inflation.
2. **Daily WhatsApp digest** to each seller (time-driven trigger, 9 PM PKT), using the `daily_interest_digest` template:
   "Today on CarInterior.pk: 42 people viewed your products, 6 added to cart, 2 orders. Most viewed: {{sku name}}."
   Send it only if there was activity.
3. **"Ask the shop on WhatsApp" button** on each product (this is the real lead): it opens a chat **from the customer** to the seller's
   number with prefilled text ("Hi, I'm interested in {{product}} ({{sku}}) on CarInterior.pk"). The customer chooses to contact them, so
   no data is shared without consent, and customer-initiated chats are cheap or free.
   - The seller's WhatsApp number is needed in the page for this button. Expose it **only** if the seller agrees to it being public
     (`public_whatsapp` field). Otherwise route through the CarInterior.pk number.
   - Record a `whatsapp_click` event for the digest.

**Acceptance:**
- No personal data in `Events`.
- The digest arrives once a day per active seller.
- The Ask button opens WhatsApp with the right product text.
- Views from one session are counted at most once per product per day.

---

## 6. Online payment (Phase 1b, only after §1–§5 pass QA)

- **Gateway:** Safepay (or an equivalent PK gateway) **merchant account in the owner's business name** (owner prerequisite; check tax and
  record-keeping with an accountant).
- **Flow:** the backend creates the payment session server-side with the amount **recalculated server-side** (10% off), then redirects
  the customer to the gateway. The order is marked `paid` **only** from the gateway's **server webhook** after verifying its
  signature. Never from the browser (audit C2).
- **Discount funded by the seller:** the seller payout = the amount the customer actually paid for that seller's items. The delivery fee is waived for online orders, so
  agree with sellers whether they absorb it.
- **Weekly settlement** (Monday): for each seller, `payout_due` = online-paid sub-orders `delivered` ≥ 7 days ago, not yet settled,
  minus refunds. With `commission_pct = 0`, there's no deduction. The owner marks a row paid with the bank reference. Send the seller a WhatsApp/PDF
  statement.
- **Refunds/returns** on online orders: the owner refunds the customer, and the amount is deducted from that seller's next payout.
- **Acceptance:** a forged "payment success" request without a valid gateway signature doesn't change status. Amounts can't be
  altered from the browser. The settlement report matches a hand calculation for a test week.

---

## 7. "Become a seller"

- The form (`#sellerApplyForm`) posts to the backend `apply_seller` action, which writes to `Applications`. No more `mailto:`.
- Fields: shop name, contact person, mobile (03…, required), city, market/area, categories, optional Instagram/Facebook link,
  and a consent checkbox "I agree to be contacted by CarInterior.pk".
- The owner gets a WhatsApp/email alert. The applicant sees "Application received, we'll contact you within 48 hours".
- Same spam protections as orders: honeypot and rate limit.
- **Approve** in the admin creates the `Sellers` row and token. Products are still added by the owner or Cursor (§1).

**Acceptance:** applications appear in `Applications`, nothing goes through `mailto:`, and duplicate submits within 10 minutes are blocked.

---

## 8. Customer-facing changes

- **Cart:** group items by seller ("Shipped by Hasnain Auto Decoration") with each shop's delivery fee.
- **Product card/page:** "Sold & delivered by {{seller}}" plus the city.
- **Order confirmation:** one parent order ID, plus a list of the shops that will call or deliver.
- **Policies:** update the shipping and returns pages to say each item ships from its listed seller, returns are handled via
  CarInterior.pk within 7 days, and CarInterior.pk is the point of contact for complaints.

---

## 9. Security checklist (QA will test every line)

- [ ] No secrets in repo files: WhatsApp token, admin and seller tokens, sheet ID if possible, gateway keys all live in Script Properties
- [ ] `seller_id` and prices are always resolved server-side
- [ ] Sellers see only their own orders (tested with crafted calls)
- [ ] All HTML output escaped (admin, seller panel, storefront)
- [ ] Spam and rate limits on `create_order`, `apply_seller` and `track`, plus a global cap on notifications (CI-007)
- [ ] No customer personal data in localStorage or `Events`
- [ ] HTTPS, HSTS and CSP live (CI-008). Update CSP for `graph.facebook.com` (server-side only) and `wa.me` links

## 10. QA handoff
After each section, Cursor adds a line to the `BUGS.md` changelog: *"MP-§n ready for QA"*. QA tests against the acceptance criteria
on `http://localhost:8777/` and the deployed Apps Script **test** deployment, then logs results and new bugs as `MP-0xx` in `BUGS.md`.

## Open items for the owner
1. Meta Business and WhatsApp Business Platform setup, plus a dedicated number (§3).
2. Seller agreement: delivery-fee handling on online orders, the 7-day return process, and whether each seller's WhatsApp may be public (§5.3).
3. Payment gateway merchant account in the business name, plus an accountant check (§6), before Phase 1b.
