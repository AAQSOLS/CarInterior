# CarInterior.pk — Apps Script & marketplace QA archive

**Superseded by:** `BACKEND-SPEC.md` (ASP.NET + PostgreSQL).  
**Purpose:** behaviour reference only — expected rules for checkout, notify, panels, events.  
**Regression:** `node scripts/test-gas-backend.js` (**91/91** as of MP-032/033).

**Not for go-live:** deploy path is **BE-P6**. Do not follow Apps Script deployment steps in this file.

---
## Changelog: Marketplace Phase 1 (`MARKETPLACE-PHASE1.md`), 2026-11-17

How it was verified: `node scripts/test-gas-backend.js` runs the real `.gs` files against in-memory fakes of Sheets, Cache,
Properties, Mail and UrlFetch (73 checks, all pass; also run by `scripts/verify-go-live.ps1`). Storefront checks ran in the browser
on `http://localhost:8777/` with a mocked backend response. **Not yet done: a live Apps Script test deployment and a real
WhatsApp send.** Those need the owner steps in `GO-LIVE-RUNBOOK.md` A1, M1 and M2.

- **MP-§1 ready for QA:** `data/sellers.json` added. Products carry only `seller_id`, and the build fails if a product still has `seller`.
  The home-page catalog, SEO pages, partner pages and `google-apps-script/Catalog.gs` are all generated from `data/*.json`.
  A price change in `products.json` reaches every page plus the backend after one build.
- **MP-§2 ready for QA:** `create_order` re-prices each line from `Catalog.gs`, ignores any browser `seller_id`, caps lines and quantities,
  and returns `price_changed` with the server's prices on any price or total mismatch.
  A cart with items from 2 shops writes 2 rows sharing `parent_order_id`, each with Rs 250 delivery.
  `setupSheets()` creates the Orders, Sellers, Applications, Events and Settlements tabs. It is non-destructive and replaces
  `setupOrdersSheet()` (CI-004 still holds). `SHEET_ID` is now read from Script Properties.
  `OrdersWebhook.gs` (a duplicate `doPost`) was deleted.
- **MP-§3 ready for QA:** `Notify.gs` sends one `new_order_seller` template per sub-order through the Cloud API, plus one alert to the owner.
  `notify_status` records `sent` or `failed: â€¦`. On failure it falls back to email to the seller and owner, and the order is always saved.
  The token lives only in Script Properties and is sent only in the Authorization header. Daily caps apply to WhatsApp (300) and email (80).
- **MP-§4 ready for QA:** seller panel at `?page=seller`. Only the SHA-256 hash of the token is stored, and the token is shown once.
  Sellers see only their own orders, and crafted calls on another seller's order return "Order not found".
  The status flow is new â†’ confirmed â†’ dispatched â†’ delivered, with cancel and return requiring a reason.
  The owner admin has Orders (grouped by parent order), Sellers, Applications, Interest and Settlements tabs.
  Editor utilities (`setupSheets`, `installDigestTrigger`, `testWhatsAppToOwner`) refuse anonymous `google.script.run` calls.
- **MP-§5 ready for QA:** anonymous `track` beacons for product_view, add_to_cart, checkout_started and whatsapp_click. They use a
  random per-tab id, are deduplicated per product per day on the client and server, and store no personal data, IP or user agent.
  Counts are per day, SKU and seller in `Events`.
  `sendDailyDigests()` runs at 9 PM PKT, only for sellers with activity, once per day, with email fallback; calls before 9 PM do nothing.
  The "Ask the shop on WhatsApp" button uses `public_whatsapp`, then `whatsappE164` in config, and is hidden while both are empty (current state).
- **MP-§7 ready for QA:** the "Become a seller" form posts `apply_seller` (no mailto). It validates the 03 mobile, accepts only an
  https Facebook or Instagram link, requires consent, and has a honeypot. It is rate-limited per phone and per day and emails the owner.
  Approving in the admin creates the seller and a one-time token.
- **MP-§8 ready for QA:** the cart is grouped as "Shipped by {shop}, {city}" with Rs 250 delivery per shop. Checkout shows the
  shop breakdown and total delivery before confirming. The confirmation shows one parent ID plus each shop's sub-order and amount.
  The shipping, returns and privacy pages now cover the marketplace (listed seller ships, returns go through CarInterior.pk
  within 7 days, CarInterior.pk handles complaints, and what is shared with the shop). The FAQ says "per shop".
- **§9 (applied throughout):** HTML is escaped in the storefront, admin and seller panel (tested with injected `<img onerror>`; nothing
  ran). The admin links an application's social link only if it is https. `.htaccess` gains Permissions-Policy and
  **CSP in Report-Only** mode; HSTS stays commented out until SSL (CI-008 still partly open).
- **§6 not started** (Phase 1b, after §1â€“§5 pass QA).

## Changelog: six go-live blockers fixed (2026-11-18)

Verified with **`node scripts/test-gas-backend.js`** (**91/91** pass as of MP-032/033; was 79/79 for MP-004â€“MP-010).

**MP-BLOCKERS ready for QA** â€” Re-test offline with `node scripts/test-gas-backend.js` and on the **Apps Script test deployment** after re-pasting all `google-apps-script/*` files and running **`installDigestTrigger()`** once (adds the 5-minute background worker).

| ID | Fix |
|---|---|
| **MP-004** | Separate notification daily caps (`wa_seller`, `wa_owner`, `mail_seller`, `mail_owner`), hourly notify cap (45/h), global orders capped at **30/hour**, and one owner email per day when a cap is hit. |
| **MP-005** | Owner summary email is **skipped** when owner WhatsApp returns `sent`. |
| **MP-006** | `track` and order counters buffer in Script Properties (no Sheet lock); **`runBackgroundJobs`** every 5 min flushes Events + drains the notify queue. |
| **MP-008** | `sendDailyDigests` only runs from a valid time trigger, editor session, or `authMode: FULL`; wrapped in lock; failed WhatsApp digests are **not** marked sent (email success still marks). Anonymous `google.script.run` no-op. |
| **MP-009** | `ADMIN_TOKEN` must be **â‰¥ 32** characters; **20** failed attempts/hour â†’ 1 h lockout (CacheService). |
| **MP-010** | Same `order_id` + phone returns the original success payload (`duplicate_retry`); new orders **queue** notifications instead of blocking the HTTP response on WhatsApp/Mail. |

Still open for go-live: **CI-008** (enable HTTPS redirect + HSTS after SSL; promote CSP from Report-Only), owner Meta WhatsApp setup, and live E2E on test `/exec`.

## Changelog: MP-021â€“MP-028 queue regression fixes (2026-11-18)

Verified with **`node scripts/test-gas-backend.js`** (**85/85 pass**).

**MP-021â€“MP-031 ready for QA** â€” After redeploy, run **`setupSheets()`** once (adds `notify_attempts` column) and **`installDigestTrigger()`**.

## Changelog: MP-029â€“MP-031 notify lock + retry (2026-11-18)

Verified **`node scripts/test-gas-backend.js`** (**88/88 pass**), including mid-notify `create_order` (MP-029), no triple email (MP-030), cap no give-up (MP-031).

| ID | Fix |
|---|---|
| **MP-029** | Background worker no longer holds script lock during sends. **`runBackgroundJobs`**: lock only for event flush + heartbeat; `claimNotifyWork_` / `finalizeNotifyAttempt_` use short locks around Sheet updates only. |
| **MP-030** | Seller alert is **done** when WhatsApp `sent` **or** seller email delivered (`sent Â· emailed seller`); no further retries. |
| **MP-031** | Cap/limit/unconfigured WA failures **don't** increment `notify_attempts` or trigger gave-up. Stale alert email lists **gave up** parents too. |

**Backend ready for live Google test** after owner pastes `.gs` files, Script Properties, `setupSheets()`, `installDigestTrigger()`, test `/exec` URL in `ordersWebhookUrl`. CI-008 remains post-SSL.

| ID | Fix |
|---|---|
| **MP-021 / MP-022** | Removed `notify_queue` Script Property. Rows with `notify_status = pending` (or retriable `failed:`) **are** the queue. `processPendingNotifications_` processes **all** pending parents per run (~4 min budget), nothing dropped. |
| **MP-023** | Admin shows **Pending alerts** + **Worker last ran**; `last_worker_run` heartbeat each 5 min; stale pending >15 min emails owner once/day. |
| **MP-024 / MP-025** | Event counters moved to **CacheService** with day index; flush processes **all active days** (handles midnight). `SHEET_ID` cached 10 min. `EVENTS_GLOBAL_PER_HOUR` = 1500. |
| **MP-026** | Admin abuse â†’ **60 s cooldown** (not 1 h global lockout). |
| **MP-027** | Rate limits run **after** idempotent duplicate check (MP-010). |
| **MP-028** | Removed `e.authMode === FULL` from `backgroundJobAuthorized_`. |

## Changelog (2026-11-17 PM session)

- **CI-001:** Success only on `{ ok: true }`; failure keeps cart + email hand-off; production blocks checkout without webhook.
- **CI-002:** Timestamp+random IDs; backend re-issues duplicate `order_id`.
- **CI-003:** No PII in localStorage; receipt IDs only; privacy policy updated; legacy keys purged on boot.
- **CI-004:** `setupOrdersSheet()` refuses when data rows exist (no `clear()`).
- **CI-005:** `robots.txt` â†’ `Disallow: /ops/`; ops page marked dev-only.
- **CI-006:** Index meta/FAQ/JSON-LD COD-only; `build-seo-pages.py` + regeneration (ENABLE_ONLINE_PREPAY=false).
- **CI-007:** Honeypot, phone rate limit, LockService, duplicate ID handling in backend.
- **CI-010 / CI-011:** `logOrder` stub; no WhatsApp number fallback.
- **CI-012 / CI-013 / ENV-1:** Backend header fixed; canonical preview port **8777**.

---

| Severity | Meaning |
|---|---|
| ðŸ”´ Critical | Loses orders or money, or exposes data. Blocks go-live. |
| ðŸŸ  High | Data integrity or privacy problem. Fix before go-live. |
| ðŸŸ¡ Medium | Security hardening, misleading content, or abuse risk. |
| ðŸŸ¢ Low | Cleanup and consistency. |

## Summary

| ID | Sev | Area | Title | Status |
|---|---|---|---|---|
| CI-001 | ðŸ”´ | Checkout | Orders silently lost when backend URL empty/fails | **Fixed** |
| CI-002 | ðŸŸ  | Checkout / Admin | Order IDs collide across customers | **Fixed** |
| CI-003 | ðŸŸ  | Privacy | Customer PII in browser localStorage | **Fixed** |
| CI-004 | ðŸŸ  | Backend | `setupOrdersSheet()` wipes orders if run again | **Fixed** |
| CI-005 | ðŸŸ¡ | Ops | `ops/pending-orders.html` misleading | **Partly fixed** â€” robots disallow; omit from Nexus upload |
| CI-006 | ðŸŸ¡ | Content / SEO | 10% / Safepay advertised while COD-only | **Partly fixed** â€” static pages + index meta; hidden pay UI remains for future Safepay |
| CI-007 | ðŸŸ¡ | Backend | `create_order` spam / email quota | **Reopened (partial)**. Per-phone limit is bypassed by rotating numbers; see QA re-test |
| CI-008 | ðŸŸ¡ | Security headers | HTTPS, HSTS, CSP in `.htaccess` | **Partly fixed** |
| CI-009 | ðŸŸ¡ | Legal / Trust | Partner â€œverifiedâ€ claims need written consent | **Closed**: owner confirmed consent from Hasnain Auto Decoration (2026-11-17). Keep the written consent on file |
| CI-010 | ðŸŸ¢ | Dead code | `tracking.js` duplicate order path | **Fixed** |
| CI-011 | ðŸŸ¢ | Config | Placeholder WhatsApp `923001234567` | **Fixed** |
| CI-012 | ðŸŸ¢ | Docs | Backend header vs 27 columns | **Fixed** |
| CI-013 | ðŸŸ¢ | Tooling | Preview port mismatch | **Fixed** â€” **8777** (`preview.ps1`, README, GO-LIVE-RUNBOOK) |
| ENV-1 | âšª | Environment | Broken local preview server | **Fixed** â€” use `.\scripts\preview.ps1` on 8777 |

---

## CI-001 (Fixed)

- **Change:** Submit requires webhook on production; success modal only after `{ ok: true }`; failures show hand-off panel + mailto; local dev without webhook never shows fake success.
- **Verify:** Empty `ordersWebhookUrl` on localhost â†’ hand-off, cart kept. With live webhook â†’ success + Sheet row.

## CI-002 (Fixed)

- **Change:** `newOrderId()` uses timestamp + random only; `ensureUniqueOrderId_()` in Apps Script.
- **Verify:** Two browsers â†’ distinct IDs; duplicate POST â†’ new server ID.

## CI-003 (Fixed)

- **Change:** Removed `cipk_incoming_orders` PII queue; `cipk_receipt_ids` stores `{ order_id, at }` only after confirmed submit; boot purges legacy keys; privacy policy updated.

## CI-004 (Fixed)

- **Change:** `setupOrdersSheet()` throws if `getLastRow() > 1`; no `sheet.clear()`.

## CI-005 (Partly fixed)

- **Change:** `Disallow: /ops/` in robots.txt; deprecation notice on page.
- **Remaining:** Do not upload `ops/` to `public_html`, or delete `pending-orders.html` before go-live.

## CI-006 (Partly fixed)

- **Change:** Index meta/og/FAQ JSON-LD COD-only; regenerated 37 SEO pages via `build-seo-pages.py` (`ENABLE_ONLINE_PREPAY = False`).
- **Remaining:** Hidden payment-card markup in `index.html` (not shown when `enableOnlinePay` is false); toggle copy when Safepay goes live.

## CI-007 (Fixed)

- **Change:** Honeypot field; rate limit 3/phone/10min; `LockService` on append; honeypot reject in backend.
- **Redeploy:** Replace Apps Script project with updated `CarInteriorBackend.gs`.

## CI-008 (Partly fixed)

- **Present:** `X-Content-Type-Options`, `Referrer-Policy`, `X-Frame-Options`.
- **After SSL:** Uncomment HTTPS redirect; add HSTS + CSP-Report-Only (see original spec in audit).

## CI-009 (Open)

- **Action:** Written OK from Hasnain Auto Decoration before marketing â€œverified partnerâ€ at scale; tracked in `GO-LIVE-RUNBOOK.md`.

## CI-010 / CI-011 / CI-012 / CI-013 / ENV-1

- Addressed as per changelog above.

---

## Verified still OK

- No public admin PIN or Safepay secrets in client files.
- COD-only checkout path; phone `03XXXXXXXXX` required.
- Admin via Apps Script `?page=admin`; WebP image pipeline intact.

## Re-test plan (after Apps Script redeploy)

1. Production hostname + empty webhook â†’ Place order disabled.
2. Live webhook + valid form â†’ success, Sheet row, email optional.
3. Failed POST â†’ cart retained, hand-off visible.
4. `localStorage` â†’ no `customer_*` keys; only `cipk_receipt_ids` after success.
5. `grep -i safepay` on `/p/` and `/categories/` â†’ no misleading customer copy.
6. Mobile 375px header; no console errors on checkout.
---

## QA re-test: 2026-11-17 14:05 (Claude) on http://localhost:8777/

Run against the current `index.html`, `js/tracking.js`, `CarInteriorBackend.gs` and regenerated pages. `fetch` and `alert` were stubbed,
so no real order or email was sent.

| Step | Check | Result |
|---|---|---|
| 1 | `ordersWebhookUrl` empty â†’ place order | âœ… No network call, no success modal. Red hand-off panel: "Your order is NOT confirmed until you email usâ€¦". Cart and form kept. |
| 1b | Backend returns `{ ok:false }` | âœ… No success modal, hand-off shown, cart kept |
| 1c | Honeypot `custWebsite` filled | âœ… Submit dropped, 0 network calls |
| 2 | Two orders with backend `{ ok:true }` | âœ… Distinct IDs (`CIPK-261117-140539-XHXT`, `CIPK-261117-140540-LFTZ`). Success modal shown, cart cleared |
| 3 | localStorage after orders | âœ… Only `cipk_receipt_ids` (order_id + timestamp). **No name, phone or address.** Legacy keys purged on boot |
| 4 | `setupOrdersSheet()` on a sheet with rows | âœ… (code) throws "Sheet already has order data", with no `clear()`. Not executed, because Apps Script isn't deployed |
| 5 | "10%" / Safepay in static pages | âœ… 0 of 37+ pages. In `index.html` it's only behind `enableOnlinePay` or in the hidden payment card |
| 6 | Mobile 375 px, images, console | âœ… Cart (x 242â€“355) and search on screen, no horizontal scroll. 13 images all WebP (393 KB), 0 original JPGs, 0 broken. No console errors except the deliberate stub rejection |

### Verdicts

| ID | QA verdict | Note |
|---|---|---|
| CI-001 | âœ… **Verified** | Steps 1, 1b. In production with no webhook, checkout is blocked with "Checkout is unavailable" (code; can't test on localhost) |
| CI-002 | âœ… **Verified** | Step 2. Backend re-issues duplicates (`ensureUniqueOrderId_`) |
| CI-003 | âœ… **Verified** | Step 3. Privacy page updated |
| CI-004 | âœ… **Verified (code)** | |
| CI-005 | âœ… Accepted as partial | `Disallow: /ops/`. The page still reads `cipk_incoming_orders`, which is now always purged, so it shows nothing. DEPLOY.md excludes `ops/`. Deleting it is still cleaner |
| CI-006 | âœ… **Verified** | Step 5 |
| CI-007 | ðŸ” **Reopened (partial)** | Honeypot âœ…, LockService âœ…, duplicate IDs âœ…. **But** the rate limit is per phone only, so a script rotating numbers still adds unlimited rows and sends unlimited notification emails, exhausting the ~100/day `MailApp` quota so real-order emails stop. **Fix:** in `notifyNewOrder_`, check `MailApp.getRemainingDailyQuota()` and keep a global counter in `CacheService` (e.g. max 30 orders/hour site-wide; above that, store the row but skip the email and flag `notes = "rate-capped"`). |
| CI-008 | â³ Open (partial) | `.htaccess` unchanged since the last review. HTTPS redirect, HSTS and CSP are still missing |
| CI-009 | â³ Open | Needs written consent from the shop owner (business, not code) |
| CI-010 | âœ… Verified | `logOrder` no longer sends or stores orders |
| CI-011 | âœ… Verified | No `923001234567` fallback in `tracking.js` |
| CI-012 | âœ… Verified | |
| CI-013 / ENV-1 | âœ… Verified | 8777 serves HTML (HTTP 200, 102 KB) |

### New findings from the re-test

| ID | Sev | Area | Issue | Fix |
|---|---|---|---|---|
| CI-014 | ðŸŸ¢ | Backend | `rateLimitPhone_()` and `ensureUniqueOrderId_()` run **before** the script lock, so two simultaneous orders can both pass the duplicate-ID check, and a lock timeout still uses up one of the customer's 3 attempts. Low impact because the client IDs have a random suffix. | Move both calls inside the `tryLock` block |
| CI-015 | ðŸŸ¢ | Backend perf | `orderIdExists_()` reads the whole `order_id` column on every order (and up to 9 times on collision). Fine now, but slow after a few thousand rows. | Use `TextFinder` (`sheet.getRange("A:A").createTextFinder(id).matchEntireCell(true).findNext()`), or keep IDs in `CacheService` |
| CI-016 | ðŸŸ¢ | UX | When the backend rejects an order (e.g. rate limit), the customer sees only the generic email hand-off, not the reason ("try again in 10 minutes"). | Show `data.error` in `orderHandoffLead` when present (as text, not HTML) |

### Go-live blockers remaining
1. **CI-007** global email cap (code, Cursor).
2. **CI-008** HTTPS, HSTS and CSP once SSL is live (code + hosting).
3. **CI-009** written consent from Hasnain Auto Decoration (owner).
4. Owner steps: deploy Apps Script, set `SHEET_ID` and `ADMIN_TOKEN`, put the `/exec` URL in `ordersWebhookUrl`, place **one real test order** end to end, then upload (excluding `ops/` and `scripts/`).

---

## QA: Marketplace Phase 1 (2026-11-17 15:20, Claude) on http://localhost:8777/

Method: ran `node scripts/test-gas-backend.js` myself (**73/73 pass**). Ran storefront tests in the browser with `fetch`,
`sendBeacon` and `alert` stubbed. A second in-memory shop (S002) was added for the split-order test, and no files were changed.
Ran a secrets and price-sync sweep across all public files. An independent line-by-line review of the Apps Script code is running,
and its findings will be added as `MP-0xx` below.

| § | Check | Result |
|---|---|---|
| §1 | 26/26 products have `seller_id`, no legacy `seller` field. Page, `products.json` and `Catalog.gs` agree on price, name and seller for all 26 | âœ… |
| §1 | No private seller fields (WhatsApp, email, token, phone) in page data or `sellers.json` | âœ… |
| §2 | Order payload sends only `sku/qty/price` (no `seller_id`); delivery Rs 500 for 2 shops; total 10,500 | âœ… |
| §2 | `price_changed` response: no success, cart kept, price updated (4500â†’4600), clear toast | âœ… |
| §5 | Beacons: product_view / add_to_cart / checkout_started; random tab id only; **no PII keys**; repeat view deduped (1 beacon) | âœ… |
| §5 | "Ask on WhatsApp" hidden with no number; with a number, opens `wa.me` with the product name and SKU prefilled | âœ… |
| §7 | Apply form: bad phone, `http://` link, `javascript:` link, no consent and honeypot all **blocked before sending**. Valid payload correct; rate-limit message shown | âœ… |
| §8 | 2-shop cart â†’ 2 groups; confirmation lists parent ID + each sub-order with the shop name (from `seller_name`) and total, escaped | âœ… |
| §9 | Injected `<img onerror>` / `<svg onload>` into name, specs and cars â†’ rendered in grid, modal and cart: **0 executions** | âœ… |
| §9 | Secrets sweep of 54 public files: no tokens, `sec_` keys or phone numbers (hits were only URL slugs) | âœ… |
| §9 | `.htaccess`: Permissions-Policy âœ…; CSP in **Report-Only** âœ… (connect-src covers script.google.com / googleusercontent); HTTPS redirect and HSTS still commented out until SSL | â³ CI-008 |

### New findings (storefront and data)

| ID | Sev | Issue | Fix |
|---|---|---|---|
| MP-001 | ðŸŸ¢ | `data/sellers.json` has `consent_on_file: false` for S001, but the owner confirmed consent on 2026-11-17 (CI-009 closed) | Set it to `true` and rebuild |
| MP-002 | ðŸŸ¢ | `js/config.js` L18 comment still says "If emptyâ€¦ checkout falls back to opening a pre-filled email". Production now blocks checkout instead (CI-001) | Update the comment |
| MP-003 | ðŸŸ¢ | `js/config.js` still carries `primarySeller*` fields (name, address, hours, Facebook) that duplicate `data/sellers.json`, so they can drift | Remove them, or generate them from `sellers.json` in the build |

**Not testable yet (owner steps):** live Apps Script deployment, a real WhatsApp template send, the 9 PM digest trigger, and the
seller and admin panels in a real Google session. QA will repeat §2â€“§5 and §7 end to end once the **test** deployment URL exists.

### Backend code review (independent line-by-line review of `google-apps-script/*`; key claims spot-checked by QA)

**No Critical issues.** Verified correct:
- **Seller isolation:** sellers see only their own orders, a seller token can't call admin functions, and paused sellers are refused.
- **Guarded functions:** every callable function is guarded except `sendDailyDigests` (MP-008).
- **Tokens:** 2Ã— `Utilities.getUuid()` (64 hex characters), only the SHA-256 is stored, and the plain token is never logged.
- **Server-side pricing:** price and `seller_id` come only from `CATALOG`.
- **Order writes:** all sub-orders are written in one lock, with no partial writes.
- **Formula injection:** `clean_` covers all free-text fields.
- **HTML escaping:** `esc()` covers all 5 characters in Admin.html and Seller.html.
- **WhatsApp:** template parameters are correct and secrets come only from Script Properties.
- **Timezone:** `Asia/Karachi` is used throughout.

| ID | Sev | Area | Issue | Fix |
|---|---|---|---|---|
| MP-004 | ðŸŸ  | Abuse / notifications | ~~Fake orders exhaust channels~~ | **Fixed** â€” separate caps + 30 orders/h + hourly notify cap + cap alert email |
| MP-005 | ðŸŸ¡ | Notifications | ~~Owner summary email on every order~~ | **Fixed** â€” skip summary email when owner WA `sent` |
| MP-006 | ðŸŸ¡ | Availability | ~~`track` held order lock~~ | **Fixed** â€” buffered events + `runBackgroundJobs` every 5 min |
| MP-007 | ðŸŸ¡ | Data quality | Inflated views via rotated `sid` | **Mitigated** â€” 500 views/sku/day ceiling; digests labelled **approximate** |
| MP-008 | ðŸŸ¡ | Authorization | ~~Public `sendDailyDigests`~~ | **Fixed** â€” trigger/editor auth, lock, no `failed` digest marker |
| MP-009 | ðŸŸ¡ | Authorization | ~~Weak admin token~~ | **Fixed** â€” `ADMIN_TOKEN` â‰¥ 32, 20 fails/h lockout |
| MP-010 | ðŸŸ¡ | Order integrity | ~~Duplicate orders on retry~~ | **Fixed** â€” idempotent by `order_id` + phone; async notify queue |
| MP-011 | ðŸŸ¢ | Admin | Approving an application isn't atomic: the check and write happen outside the lock and the button isn't disabled, so a double-click creates two sellers. A failure halfway leaves the application "approved" with no seller (Panels.gs:153â€“163) | Do the check, create the seller, write the token and set `approved` last, all in one `withLock_` using internal helpers. Disable the button while saving |
| MP-012 | ðŸŸ¢ | Abuse | Rate-limit and cap counters do read-modify-write outside the lock (CarInteriorBackend.gs:205â€“210, Notify.gs:27â€“37). Parallel requests overshoot the limits | Do the check-and-increment inside a short lock, or document the overshoot |
| MP-013 | ðŸŸ¢ | Validation | `CATALOG[sku]` matches built-in object names: `sku:"constructor"` passes and returns `{ok:true, total:0, sub_orders:[]}` with no row written; `track` with `"toString"` adds junk Events rows (CarInteriorBackend.gs:271/280, Events.gs:17â€“19) | Use `Object.prototype.hasOwnProperty.call(...)` for CATALOG, EVENT_COLUMNS and SELLER_FLOW. Reject when there are no seller groups |
| MP-014 | ðŸŸ¢ | Validation | Merged duplicate lines are **silently clamped** to 20 (`Math.min`, line 281). The client gets `price_changed` in a loop, or fewer items are ordered than requested | Throw "Invalid quantity" when the merged quantity is over `MAX_LINE_QTY` |
| MP-015 | ðŸŸ¢ | Data integrity | `appendObjects_` silently drops fields with no header (line 110). Unless `setupSheets` is re-run on an old Orders tab, rows lose `parent_order_id`/`seller_id`, so sellers never see those orders | Throw if any object key is missing from the headers |
| MP-016 | ðŸŸ¢ | Data integrity | `setupSheets` appends missing headers at `have.length + 1`, so a blank header cell mid-row means it overwrites existing columns (lines 156â€“159) | Append at `getLastColumn() + 1` |
| MP-017 | ðŸŸ¢ | Input | `clean_` keeps `\r\n` in single-line fields (name, city), which then appear in the email subject (line 184 â†’ Notify.gs:154) | Strip `[\r\n]` in single-line fields |
| MP-018 | ðŸŸ¢ | WhatsApp | Template body may exceed Meta's 1024-character limit (each parameter is capped at 900; address 400 + items + name) and fall back to email (Notify.gs:42) (unverified) | Cap the address and items parameters at about 150â€“200 characters |
| MP-019 | ðŸŸ¢ | Info leak | Internal errors ("Set the SHEET_ID script property", "Tab not foundâ€¦") are returned to anonymous callers (line 236) | Return a generic error unless it's a known validation message |
| MP-020 | ðŸŸ¢ | Abuse | The `apply_seller` "daily" global cap is a 6 h cache TTL refreshed on each put, so 100â€“200+ a day are possible, each emailing the owner (Applications.gs:29) | Keep the daily counter in Script Properties, like `underDailyCap_` |

### QA verdict: Marketplace Phase 1
- **§1, §2, §4, §7, §8:** âœ… Pass on functionality. Fix MP-010, MP-011, MP-013 and MP-014 before go-live.
- **§3 (WhatsApp):** âœ… Conditional on owner Meta setup; **MP-004 / MP-005 fixed** in code.
- **§5 (interest/digest):** âœ… **MP-006 / MP-008 / MP-007 mitigation fixed**; redeploy + `installDigestTrigger()` for the 5 min worker.
- **§9:** âœ… **MP-009 fixed** (use a 32+ char `ADMIN_TOKEN` in Script Properties).
- **Go-live blockers (code):** âœ… **MP-004â€“MP-010** â€” **MP-BLOCKERS ready for QA** (see changelog 2026-11-18). Remaining: **CI-008** after SSL, owner WhatsApp + test deployment E2E.

---

## QA re-test: go-live blockers (2026-11-18 12:45, Claude)

Method: ran `node scripts/test-gas-backend.js` myself (**79/79 pass**), then read every changed function in `Notify.gs`, `Events.gs`,
`Panels.gs` and `CarInteriorBackend.gs`. The offline fakes **don't model Apps Script quotas, Script Properties limits (~9 KB per value,
~500 KB total store, daily read/write quota) or concurrent executions**, so a green suite doesn't cover the issues below.
Storefront unchanged since the last pass (`index.html` not modified), so no UI regression run was needed.

### Verdicts on the 6 blockers

| ID | Verdict | Notes |
|---|---|---|
| MP-004 | âœ… **Verified** | Separate caps (wa_seller 240, wa_owner 40, mail_seller 50, mail_owner 15), 45/h notify cap, 30 orders/h, one cap-alert email per day. *Info:* 30 orders/h will also turn away **real** customers in a promo hour. Make it a Script Property and alert the owner when it's hit |
| MP-005 | âœ… **Verified** | Owner email only when the owner WhatsApp isn't `sent` (Notify.gs:205) |
| MP-006 | ðŸ” **Reopened** | Lock contention is fixed, but `track` now does ~5 Script Properties reads/writes per counted event, allowed up to 5000 events/h. A flood can exhaust the **daily Properties quota**. After that, `prop_("SHEET_ID")` (read on every request, uncached) fails, so **create_order fails for everyone**, and caps and the queue break too. See MP-025 |
| MP-008 | âœ… **Verified** | Anonymous `google.script.run` can't pass a valid `triggerUid`. Lock, plus `failed:` sends aren't marked done. See MP-028 (cleanup) |
| MP-009 | âœ… **Verified** | `ADMIN_TOKEN` â‰¥ 32 is enforced. See MP-026: the global lockout lets anyone lock the owner out |
| MP-010 | âœ… **Verified (idempotency)** | Same `order_id` + phone returns the original response, checked again inside the lock. **But** the new notification queue adds 2 High bugs (MP-021, MP-022) |

### New findings

| ID | Sev | Issue | Fix |
|---|---|---|---|
| **MP-021** | ðŸŸ  | **Notification queue drains ONE order per 5-minute run** (`processNotifyQueue_` does a single `q.shift()`, Notify.gs:222â€“232), which is max **12 orders/hour**, while 30 orders/hour are accepted. The backlog and alert delay grow without limit. The queue is trimmed to the last 80 (`q.slice(-80)`, line 218), so **the oldest orders' alerts are silently dropped**. Items are removed *before* sending, and errors are swallowed, so there's no retry | Drop the Properties queue. Use the Orders sheet as the queue: rows with `notify_status = "pending"`. The worker processes **all** pending parents (loop until ~4 min elapsed) and sets `sent`/`failed: â€¦` per row. Failed rows are retried with a max attempt count. Nothing is ever dropped |
| **MP-022** | ðŸŸ  | **Enqueue race:** `queueOrderNotify_` is a read-modify-write of one property **outside the lock** (called after `withLock_` returns, CarInteriorBackend.gs:419). Two concurrent orders, or an order racing the worker's `shift`, overwrite each other, so **an order's alert is lost permanently**, and the `try {} catch` hides it | Fixed by the MP-021 approach: the row written inside the lock *is* the queue entry. If a queue is kept at all, enqueue inside the same `withLock_` as `appendObjects_` |
| **MP-023** | ðŸŸ¡ | **No health signal:** if `installDigestTrigger()` wasn't run, or the trigger is disabled or erroring, **no alerts are ever sent** and nobody notices (orders sit at `notify_status: pending`) | Admin dashboard shows "Pending alerts: N Â· Background worker last ran: hh:mm". Record `last_worker_run` at the end of `runBackgroundJobs`. Email the owner once if any order is pending for more than 15 min. Add the check to `verify-go-live.ps1` and the runbook |
| **MP-024** | ðŸŸ¡ | **Script Properties grow forever:** `evsku|day|sku` and `evmeta|day|sku` are never deleted. `flushEventBufferCore_` only flushes **today's** `evbuf|` keys, so buffers left at midnight (up to 5 min of events) are **never flushed or deleted**. That's about 52+ keys per day, permanently. Once the ~500 KB store is full, **every `setProperty` fails**: caps, queue, digests and rate state | Flush all `evbuf|*` keys regardless of day. Delete `evsku|`, `evmeta|` and `evbuf|` keys older than today in the worker. Better: keep these counters in CacheService (MP-025) |
| **MP-025** | ðŸŸ¡ | (Detail of MP-006 reopened.) `bumpEventBuffer_` does 3 reads + 2â€“3 writes, plus `eventSkuDayTotal_` a 4th read, per event. Properties quota is shared with everything else (`SHEET_ID`, caps, queue) | Count events in **CacheService** (a separate quota), with keys per day+sku+event, and flush to the sheet every 5 min. Also cache `SHEET_ID`/config reads (e.g. `CacheService` 10 min or a script-level constant). Lower `EVENTS_GLOBAL_PER_HOUR` to ~1500 |
| MP-026 | ðŸŸ¢ | Admin lockout is **global**: 20 wrong tokens per hour from anyone locks out the **real** owner for 1 h, and can be repeated forever (admin DoS). With a â‰¥32-character random token, brute force is already infeasible | Replace the 1 h lockout with a short throttle (e.g. 60 s after 20 fails). Keep the â‰¥32 rule, and optionally require mixed characters |
| MP-027 | ðŸŸ¢ | Rate limits run **before** the duplicate-retry check (CarInteriorBackend.gs:370â€“386). A customer retrying a timed-out order uses up their 3/10-min slots and can get "Too many orders" instead of their original success | Call `findExistingParentOrder_` before `rateLimit_` |
| MP-028 | ðŸŸ¢ | `backgroundJobAuthorized_` also accepts `e.authMode === FULL` from an argument the **client** passes via `google.script.run`. It isn't exploitable today (an enum can't be sent through JSON), but it's a fragile trust of client input | Remove the `authMode` branch. Real triggers always carry `triggerUid`; the editor is covered by the active==effective check |

### Go-live blockers now
1. ~~**MP-021 + MP-022**~~ **Fixed** â€” sheet-based notify queue (see changelog 2026-11-18).
2. ~~**MP-006 / MP-025 / MP-024**~~ **Fixed** â€” CacheService buffers + `setupSheets()` for `notify_attempts`.
3. ~~**MP-023**~~ **Fixed** â€” admin worker stats + stale alert email.
4. ~~**MP-026 / MP-027 / MP-028**~~ **Fixed**.
5. **CI-008:** HTTPS redirect and HSTS once SSL is live; promote CSP from Report-Only.
6. **Owner:** Meta WhatsApp, test deployment E2E, confirm admin **Pending alerts** goes to 0 within 5 min of a test order.

**Ask for the offline tests:** model a ~9 KB per-value limit and a Properties op counter in the fakes, and add tests for
(a) 100 orders queued â†’ all notified, none dropped; (b) 2 interleaved `create_order` calls â†’ both notified;
(c) midnight rollover â†’ yesterday's buffers flushed and cleaned.

---

## QA re-test: MP-021 to MP-028 (2026-11-18 13:05, Claude)

Method: `node scripts/test-gas-backend.js` run by QA (**85/85 pass**), plus a full read of `Notify.gs`, `Events.gs`, `Panels.gs`,
`CarInteriorBackend.gs` and the lock usage across all of them. As before, the fakes don't model lock contention between concurrent
executions or real UrlFetch/MailApp latency, and that's where the two new issues are.

| ID | Verdict | Notes |
|---|---|---|
| MP-021 | âœ… **Verified** | Pending rows in Orders are the queue. Every run processes all pending parents (4 min budget), and nothing is trimmed or dropped |
| MP-022 | âœ… **Verified** | `notify_status: "pending"` is written in the same locked `appendObjects_` as the order, so there's no separate enqueue to race |
| MP-023 | âœ… **Verified** | `last_worker_run` heartbeat, admin pending count, and one owner email per day if anything has been pending more than 15 min |
| MP-024 | âœ… **Verified** | Event counters no longer use Script Properties; the flush walks a day index, including yesterday |
| MP-025 / MP-006 | âœ… **Verified** | `track` uses CacheService only (3 cache ops), the global cap is 1500/h, and `SHEET_ID` is cached for 10 min. *Accepted:* counts are approximate (cache eviction and read-modify-write races), and digests are labelled "(approx.)" |
| MP-026 | âœ… **Accepted (residual Low)** | A 60 s cooldown replaces the 1 h lockout. `admin_fail` isn't reset when the cooldown starts, so 1 wrong guess a minute keeps the owner locked out. It's cheap for an attacker but needs constant traffic. Suggest `cache.remove("admin_fail")` when setting the cooldown |
| MP-027 | âœ… **Verified** | The idempotent duplicate check runs before both rate limits (CarInteriorBackend.gs:376â€“382) |
| MP-028 | âœ… **Verified** | `authMode` branch removed; only `triggerUid` or the editor session is accepted |
| MP-014 | âœ… **Verified** | Merged quantity over 20 throws instead of clamping |

### New findings

| ID | Sev | Issue | Fix |
|---|---|---|---|
| **MP-029** | ðŸŸ  | **The background worker holds the global script lock for up to 4 minutes while sending.** `runBackgroundJobs` wraps `processPendingNotifications_(240000)` in `withLock_` (Events.gs:206â€“210). Each parent does WhatsApp UrlFetch, MailApp and 4+ full reads of the Orders sheet (`readObjects_` Ã—3 plus `findOrderRow_` per row), all under the lock. Meanwhile `create_order`, `apply_seller` and every admin or seller action use `tryLock(15000)`, so they fail with **"Server busy; please retry"**. That error isn't in the storefront's handled list, so the customer sees **"Order NOT confirmed"**. It happens whenever there's a backlog (a WhatsApp outage or slowness, caps hit, or the first run after downtime), possibly for minutes at a time, every 5 minutes. This is the MP-006 failure mode again | **Claim, send outside the lock, then record:**<br>1. Short lock: mark up to N pending rows `notify_status = "sending"` and `notify_claimed_at = now`, then release.<br>2. Send WhatsApp/email **without** the lock.<br>3. Short lock: write results.<br>4. Reclaim `sending` rows older than 10 min as `pending`.<br>Also read Orders **once** per run and pass row numbers (no `findOrderRow_` re-read per row). Add an offline test with a fake lock that asserts `create_order` succeeds while the worker is sending |
| **MP-030** | ðŸŸ¡ | **Duplicate emails on every order while WhatsApp isn't set up (the current state)** or when a seller has no WhatsApp number. `waSendSeller_` returns `failed: whatsapp not configured` / `failed: no whatsapp number`. The email fallback succeeds, but the status still starts with `failed:`, so `orderNeedsNotify_` retries it **3 times**. The seller gets the same order email 3Ã— and the owner gets 3Ã— "[Action needed]". That burns `mail_seller` (50/day), so mail stops after about 16 orders/day | Treat a successful fallback as delivered: e.g. status `sent (email)`, which `orderNotifySent_` accepts. Retry only when **no** channel reached the seller. Don't retry permanent errors (`not configured`, `no whatsapp number`) via WhatsApp at all |
| **MP-031** | ðŸŸ¡ | **Cap failures use up retries.** When a daily or hourly cap is hit (`failed: hourly notification cap reached`, `daily seller whatsapp cap reached`), each 5-minute run increments `notify_attempts`. After 3 runs (~15 min) the order becomes `failed: gave up`, although the cap resets within the hour or day, so **that seller is never notified**. "Gave up" doesn't trigger a dedicated owner alert either (the stale check only looks at `pending`) | On cap failures, keep `pending` without incrementing attempts (optionally store `next_try_at` = next hour or day). Include `failed: gave up` rows in the owner's stale-alert email and in the admin "needs attention" count |

### Go-live blockers now
1. **MP-029** worker lock scope (orders fail during alert backlogs).
2. **MP-030** duplicate emails while WhatsApp is unconfigured. This will happen from day one, until the Meta setup is done.
3. **MP-031** alerts given up permanently after a cap.
4. **CI-008** HTTPS and HSTS after SSL; promote CSP from Report-Only.

All other MP items are verified or accepted. After these three, the backend is in good shape for a live test deployment.

---

## QA re-test: MP-029 to MP-031 (2026-11-18 14:15, Claude)

Method: `node scripts/test-gas-backend.js` run by QA (**88/88 pass**, including the new MP-029/030/031 regressions), plus a full read of
`Notify.gs` (claim/send/finalize) and `runBackgroundJobs`.

| ID | Verdict | Notes |
|---|---|---|
| MP-029 | âœ… **Verified** | `runBackgroundJobs` holds no lock across sends. Locks are short: event flush, `claimNotifyWork_` (marks rows `notifying`), `finalizeNotifyAttempt_` per sub-order, the owner-alert key and the heartbeat. WhatsApp and MailApp run outside the lock, so `create_order` is no longer blocked by alert backlogs |
| MP-030 | âœ… **Verified** | A successful seller email gives `sent Â· emailed seller` and counts as done (`sellerNotifyDone_`), so there are no repeats. The owner "[Action needed]" email is sent only when the seller email also failed |
| MP-031 | âœ… **Verified** | Cap and limit failures don't increment `notify_attempts` or lead to "gave up". Gave-up orders are included in the owner's attention email |

### New findings â†’ **MP-032 / MP-033 ready for QA** (2026-11-18, Cursor)

`node scripts/test-gas-backend.js` â€” **91/91 pass** (includes MP-032 and MP-033 regressions).

| ID | Verdict | Notes |
|---|---|---|
| **MP-032** | âœ… **Ready for QA** | `notify_claimed_at` on claim; `notifying` rows are not re-queued until the claim is **10 min** stale. `runBackgroundJobs` skips when `worker_running` is set (6 min TTL). Notification budget default **3.5 min** (`NOTIFY_WORK_BUDGET_MS`). |
| **MP-033** | âœ… **Ready for QA** | WhatsApp config / missing number is permanent (no WA retry). Owner `[Action needed]` at most **once** per order (`owner_act_<orderId>`). Status `failed: needs manual: â€¦`; included in pending-attention counts and stale alert. Caps still retry without burning attempts. **Still recommended before go-live:** fill seller emails in **Sellers** so shops get mail when Meta isn't wired yet. |
| MP-034 | ðŸŸ¢ open | Daily stale-alert hash for new stuck IDs same day â€” optional polish. |

### Status
- **All go-live blockers through MP-033 are fixed in code** (offline verified).
- **CI-008** (HTTPS and HSTS) stays open until SSL is on the host.
- **Backend ready for live test deployment** â€” owner pastes `google-apps-script/*`, runs `setupSheets()` (adds `notify_claimed_at`), `installDigestTrigger()`, deploy `/exec` â†’ `js/config.js` `ordersWebhookUrl`, **seller emails on Sellers tab**. QA runs the live E2E checklist below.

### Live E2E checklist (QA, on the test `/exec`)
1. Place a COD order with 1 shop â†’ Orders row `pending`. Within 5 min it's `sent` or `sent Â· emailed seller`, and admin shows Pending alerts 0 and Worker last ran updated.
2. Place a 2-shop cart â†’ 2 rows with the same parent. Each shop gets exactly **one** alert and the owner gets one summary.
3. Retry the same order (same ID and phone) â†’ original response, no new rows.
4. Seller panel: log in with a seller token â†’ only that seller's orders. Move status new â†’ confirmed â†’ dispatched â†’ delivered.
5. Admin: wrong token Ã—20 â†’ 60 s cooldown. Correct token afterwards works.
6. Become-a-seller application â†’ appears in Applications. Approve â†’ seller created, token shown once.
7. After 9 PM PKT: digest arrives once per active seller ("approx.").
8. Storefront on the test URL: mobile header, WebP images, no console errors.

