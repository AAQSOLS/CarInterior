# CarInterior.pk: QA Bug Sheet (ASP.NET backend)

**Builder (from BE-P2):** Claude · **QA:** Claude + owner (Cursor's BE-P1 fixes verified below) · **Behaviour reference (GAS):** `BUGS-ARCHIVE-GAS.md` + `node scripts/test-gas-backend.js`  
**Spec:** `BACKEND-SPEC.md` · **Go-live:** after **BE-P6** (not Apps Script)

### Local paths (this machine)

| Item | Path |
|---|---|
| Repo root | `C:\Users\qasim.faridi\source\repos\CarInterior` |
| This bug sheet | `C:\Users\qasim.faridi\source\repos\CarInterior\BUGS.md` |
| GAS / marketplace archive | `C:\Users\qasim.faridi\source\repos\CarInterior\BUGS-ARCHIVE-GAS.md` |
| Backend verifier | `C:\Users\qasim.faridi\source\repos\CarInterior\scripts\verify-backend.ps1` |
| Solution | `C:\Users\qasim.faridi\source\repos\CarInterior\CarInterior.slnx` |

| Severity | Meaning |
|---|---|
| 🔴 Critical | Blocks phase acceptance |
| 🟠 High | Fix before phase / go-live |
| 🟡 Medium | Fix before production |
| 🟢 Low | Polish / BE-P6 |

---

## Open for launch (cross-cutting)

| ID | Sev | Title | Status |
|---|---|---|---|
| **CI-008** | 🟡 | HTTPS redirect, HSTS, promote CSP from Report-Only on static host | **Ready**: `_headers` for Cloudflare Pages has HSTS + CSP (Report-Only); Cloudflare 'Always Use HTTPS'. Owner promotes the CSP after a clean week (checklist D3) |
| **MP-034** | ✅ | Attention digest re-alerts only for NEW items (`attention_alerted_at`), max 1/h | **Closed in BE-P3** |

**CI-009 (verified partner consent):** **Closed** — written consent from Hasnain Auto Decoration on file (2026-11-17).

---

## BE-P1 ready for QA (2026-11-19)

**Scope:** Solution skeleton, PostgreSQL + EF migrations, catalog import, `/health`, Serilog, Windows-service hosting.

| What | How to verify |
|---|---|
| Solution | `CarInterior.slnx`; projects under `src/` and `tests/CarInterior.Tests` |
| DB tests | User env **`CARINTERIOR_TEST_PG`** + **`CARINTERIOR_REQUIRE_DB=1`** → no silent skips |
| Tests | `.\scripts\verify-backend.ps1` or `dotnet test` with both env vars → **5 passed, 0 skipped** |
| Import | `.\scripts\import-catalog.ps1` → `Catalog matches products.json.` |
| Health | `GET /health` (Healthy); `GET /api/v1/health` → `{"status":"ok"}` when DB up |

### Cursor fix pass (BE-001–BE-004 + BE-005)

| ID | Status | Summary |
|---|---|---|
| **BE-001** | ✅ Fixed | `images` / `specs` compared as string arrays (jsonb-safe), not raw JSON text |
| **BE-002** | ✅ Fixed | `CARINTERIOR_REQUIRE_DB=1` fails if DB missing; `verify-backend.ps1` sets it and requires `CARINTERIOR_TEST_PG` |
| **BE-003** | ✅ Fixed | Import deactivates SKUs removed from `products.json`; verifier ignores inactive extras; test `Import_deactivates_skus_removed_from_json` |
| **BE-004** | ✅ Fixed | `Directory.SetCurrentDirectory(AppContext.BaseDirectory)`; file logs under `%ProgramData%\CarInterior\logs\` by default |
| **BE-005** | ✅ Fixed | Import loads `appsettings.{Environment}.json`; `import-catalog.ps1` maps `CARINTERIOR_TEST_PG` → `ConnectionStrings__Default` |

### Cursor verification (local PG via `CARINTERIOR_TEST_PG`)

- `dotnet test` with `CARINTERIOR_REQUIRE_DB=1`: **5 passed, 0 skipped**
- `import-catalog.ps1`: **Catalog matches products.json.**

### Backend open (not blocking BE-P1)

| ID | Sev | Issue | When |
|---|---|---|---|
| BE-006 | ✅ | Migration test queries `information_schema` + `pg_indexes` | Fixed in BE-P2 |
| BE-007 | 🟢 | Docs reference `.slnx` | ✅ `src/README.md` |
| BE-008 | ✅ | `AllowedHosts` in the production template + host filtering verified (400 for unknown hosts); `Server` header removed; Kestrel limits | Fixed in BE-P6 |

**Out of scope for BE-P1:** logins, seller isolation, duplicate alerts → **BE-P3 / BE-P4**. Re-use scenarios from `BUGS-ARCHIVE-GAS.md` as each phase lands.

---

## Phase roadmap (`BACKEND-SPEC.md` §9)

| Phase | Status |
|---|---|
| **BE-P1** | ✅ **Signed off by QA (2026-11-19 14:45)**: `verify-backend.ps1` passed 3× in a row (incl. piped output) |
| **BE-P2** | ✅ **Built + verified (2026-11-19)**: `POST /api/v1/orders`, storefront `apiBaseUrl`, see section below |
| **BE-P3** | ✅ **Built + verified (2026-11-19)**: notification worker, see section below |
| **BE-P4** | ✅ **API built + verified; panel source written (2026-11-20)**: the panel build needs npm on an unrestricted machine |
| **BE-P5** | ✅ **Built + verified (2026-11-20)**: `/events` + `/seller-applications` (Interest screen comes with the BE-P4 panel) |
| **BE-P6** | ✅ **Built + dry-run verified (2026-11-20)**: scripts + runbook; the on-server walkthrough with the owner is still to do (`ops/GO-LIVE-CHECKLIST.md`) |

---

## QA log: BE-P1

| Date | Verdict | Notes |
|---|---|---|
| 2026-11-19 AM | ❌ Reopened | BE-001–004; see git history / `BUGS-ARCHIVE-GAS.md` tail if needed |
| 2026-11-19 PM | ❌ **Reopened (test harness only)** | Product fixes verified; 2 harness bugs block a repeatable sign-off (BE-009, BE-010). Details below |

### QA re-test BE-P1: 2026-11-19 PM (Claude), real PostgreSQL 17.12 via `CARINTERIOR_TEST_PG`

| Check | Result |
|---|---|
| `dotnet test` + `CARINTERIOR_REQUIRE_DB=1`, **fresh** test DB | ✅ **5 passed, 0 skipped** |
| Same command, **second run** on the same DB | ❌ 4 passed, **1 failed**: `Import_deactivates_skus_removed_from_json` → `23505 duplicate key "PK_products"` (BE-009) |
| `.\scripts\import-catalog.ps1` | ✅ "Imported 1 sellers, 26 products. **Catalog matches products.json.**" (inactive orphan correctly ignored) |
| `.\scripts\verify-backend.ps1` on **Windows PowerShell 5.1** (the only PowerShell on this machine; no pwsh 7) | ❌ aborts with `dotnet : Fatal error.` / `NativeCommandError`, and once with xUnit `[FATAL ERROR] System.OutOfMemoryException` (BE-010) |
| BE-001 jsonb compare | ✅ Verified (import test and script pass) |
| BE-002 require-DB | ✅ Verified (0 skipped with the flag) |
| BE-003 deactivate removed SKUs | ✅ Verified in product behaviour. ❌ Its test isn't repeatable (BE-009) |
| BE-004 log path | ✅ Verified in code: `SetCurrentDirectory(AppContext.BaseDirectory)` + `%ProgramData%\CarInterior\logs` |
| BE-005 import env config | ✅ Verified (import script found the DB via `CARINTERIOR_TEST_PG`) |

| ID | Sev | Issue | Fix |
|---|---|---|---|
| **BE-009** | ✅ Fixed | Dedicated test DB (`*test*` in database name): `TestDatabaseReset` drops/recreates `public` + migrate at fixture start. `Import_deactivates_skus_removed_from_json` deletes `CI-QA-ORPHAN-TEST` in `finally` |
| **BE-010** | 🟢 Fixed (low) | `verify-backend.ps1` sets `$ErrorActionPreference = Continue` around `dotnet test` / import so captured stderr on PS 5.1 does not abort | With `$ErrorActionPreference = "Stop"`, any line `dotnet` writes to stderr (e.g. "Failed to load prune package data…") becomes a terminating `NativeCommandError`, so the script aborts mid-test even when tests would pass | Don't use `Stop` around native calls: set `$ErrorActionPreference = "Continue"` before `dotnet test` / `dotnet run` and rely on `$LASTEXITCODE`. Or add `#Requires -Version 7` and document pwsh 7 |

### Local end-to-end run: 2026-11-19 (Claude)

Storefront `http://127.0.0.1:8778/` (fresh `http.server`; the old **8777** process is hung and returns empty replies, so restart it) +
API `http://127.0.0.1:5077/` (Development, test DB).

| Area | Result |
|---|---|
| API `/health`, `/api/v1/health` | ✅ `Healthy` / `{"status":"ok"}` |
| API DB catalog vs storefront | ✅ 26 active products, 1 seller, price sum Rs 103,750 on both sides |
| All page types (home, product, category, partner, policy, sitemap, robots) | ✅ 200 |
| Search ("Alto" → 5), car filter (Civic → 7), sort low→high | ✅ |
| Product modal: WebP main image, thumbnail switch, add to cart | ✅ |
| Cart: "Shipped by Hasnain Auto Decoration, Rawalpindi", Rs 250 delivery; drawer closes on checkout | ✅ |
| Checkout validation (empty form, short phone blocked) | ✅ |
| Checkout submit with no backend → no request sent, no false success, "Order NOT confirmed" hand-off, cart kept | ✅ |
| Seller application with no backend → "temporarily unavailable" | ✅ |
| Mobile 375 px: no horizontal scroll, Cart on screen; product page WebP hero, `og:image`, no "10%" claims | ✅ |
| Console | ✅ Only the expected dev warning (`ordersWebhookUrl` empty) |

**Not testable end to end yet:** placing a real order, alerts, seller panel and logins. The API has no `/orders` or auth endpoints until **BE-P2–P4**.

### QA re-check BE-P1: 2026-11-19 12:55 (Claude)

No code changed since 10:49 (only this file at 12:50), so BE-009 and BE-010 are **not fixed yet**. `verify-backend.ps1` was run twice in a row,
each in its own Windows PowerShell 5.1 process:

| Run | Result |
|---|---|
| 1 (clean DB) | ✅ exit 0: "Catalog matches products.json. verify-backend: all checks passed." |
| 2 (same DB) | ❌ exit 1: `23505 duplicate key "PK_products"`, and the `CI-QA-ORPHAN-TEST` row is left behind again → **BE-009 confirmed** |

**BE-010 correction → 🟢 Low:** the script passes when run normally in a console. It only aborts when its output is **captured or piped**
(`2>&1`, `| Tee-Object`, CI runners), because Windows PowerShell 5.1 turns the redirected native stderr into a terminating error under
`$ErrorActionPreference = "Stop"`. Still worth the one-line fix before CI.

The test DB was cleaned again after the run.

**To sign off BE-P1:** QA runs `.\scripts\verify-backend.ps1` **twice in a row** in Windows PowerShell 5.1; both runs must end with "verify-backend: all checks passed." (BE-009 + BE-010 addressed in code 2026-11-19 PM.)
### ✅ QA sign-off BE-P1: 2026-11-19 14:45 (Claude)

Cursor's BE-009 / BE-010 fixes (12:59) were verified on real PostgreSQL 17.12, with `verify-backend.ps1` run **3 times in a row** in
Windows PowerShell 5.1:

| Run | Result |
|---|---|
| 1 | ✅ exit 0: **5 passed, 0 skipped**; "Catalog matches products.json."; "all checks passed" |
| 2 (same DB) | ✅ exit 0: identical, so **BE-009 fixed** (fixture reset + test cleans up) |
| 3 (output piped/captured) | ✅ exit 0: identical, so **BE-010 fixed** |
| DB after runs | ✅ 0 leftover `CI-QA-%` rows, 26 active products |

**BE-P1 accepted.** Recommendations for later (not blocking):

| ID | Sev | Note |
|---|---|---|
| BE-011 | 🟢 | `TestDatabaseReset` wipes any DB whose **name contains** "test" (e.g. `carinterior_latest` would match). Make it stricter before more people or servers run tests: require the name to **end with** `_test`, the host to be `localhost`/`127.0.0.1`, **and** an explicit `CARINTERIOR_ALLOW_DB_RESET=1` |
| BE-012 | 🟢 | The reset re-grants `ALL ON SCHEMA public TO public`, broader than PostgreSQL 15+ defaults. It's fine for a throwaway test DB, but don't copy it into production setup scripts |
| BE-006, BE-008 | 🟢 | Still open as planned (migration test via `information_schema` in BE-P2; host and header hardening in BE-P6) |

---

## BE-P2: orders API (2026-11-19, built by Claude)

**What shipped**
- `POST /api/v1/orders` (`src/CarInterior.Infrastructure/Orders/OrderService.cs`, `src/CarInterior.Api/Endpoints/OrderEndpoints.cs`)
  - Server re-prices from `products`. A stale item price or total gets `409 {error:"price_changed", prices, delivery_fee_per_seller, total}`.
  - Split per seller, with `Orders:DeliveryFeePerSeller` (250) per sub-order.
  - Idempotency key = client `order_id` + phone, so a retry gets the original `200` (`duplicate_retry:true`). A concurrent identical retry is caught by the unique index and answered the same way.
  - The same `order_id` from another phone gets a new server id `CIPK-yyMMdd-HHmmss-XXXX`.
  - Caps: 30 lines; qty 1–20 per merged SKU (fractional rejected); `unknown_sku: X` / `seller_unavailable: X`.
  - Validation with the storefront's known messages; single-line cleaning (control characters and newlines stripped, length-capped); email format check.
  - Honeypots `website` / `hp_website` / `company` reject the request.
  - Limits are counted from the DB: per phone 3 / 10 min; global `Orders:GlobalPerHour` (60) is logged as a WARNING (the owner alert is wired in BE-P3). Per-IP limiter `RateLimits:OrdersPerIpPerMinute` (10).
  - Order, sub-orders, items and outbox rows (`wa_seller` per sub-order, `wa_owner` per order) are written in **one** `SaveChanges` transaction.
- **Cloudflare Turnstile:** verified server-side when `Turnstile:SecretKey` is set; fails closed.
- **Client IP:** `CF-Connecting-IP` is trusted only from loopback (cloudflared).
- **CORS:** only `Cors:AllowedOrigins` (Production: carinterior.pk + www; Development: localhost/127.0.0.1 on 8777/8778).
- **Errors:** unknown errors return `500 {error:"server_error", correlation_id}`. Every response carries an `X-Correlation-Id` header plus nosniff, no-referrer and DENY; HSTS is on outside Development. The Kestrel `Server` header is removed.
- **Storefront:**
  - `js/config.js` `ordersWebhookUrl` becomes `apiBaseUrl` (+ `turnstileSiteKey`).
  - Checkout posts to `/orders`, seller applications to `/seller-applications`, beacons to `/events`. The JSON is still sent as `text/plain`, so there's no preflight.
  - Optional Turnstile widget. `.htaccess` CSP `connect-src` now `api.carinterior.pk`; Turnstile is allowed.
- **Migration** `OrdersApiIndexes`: (phone, created_at), (created_at), outbox (status, next_attempt_at).
- **Tests:**
  - `tests/…/BeP2/OrderApiTests.cs`: **34 new tests, 40 total, real PostgreSQL**. They cover rollback (a trigger forces the outbox insert to fail, so no order, sub-order or item rows remain and no details leak), concurrency, limits, CORS, Turnstile, and the cases from `test-gas-backend.js`.
  - All DB test classes now share **one** fixture (`[Collection("db")]`); before this they could reset the schema under each other in parallel.
  - **BE-011 fixed:** the reset now needs a `*_test` DB on localhost **and** `CARINTERIOR_ALLOW_DB_RESET=1` (set by `verify-backend.ps1`).

**Verification**
- `verify-backend.ps1` ×2 in a row: ✅ 40 passed, 0 skipped, catalog matches.
- Browser E2E (storefront :8778 → API :5077, test DB):
  - Real UI order → "Order received" `CIPK-261119-193546-T05S`, Rs 10,250. DB: 1 order, 1 sub-order (S001), 2 items at catalog prices, outbox `wa_seller` + `wa_owner` pending.
  - Stale cart price (Rs 999) → 409 → cart corrected to Rs 6,500 + "Prices updated" toast → resubmit → success.
  - Console: only the expected 409 log and `/events` 404s (endpoint arrives in BE-P5).

---

## BE-P3: notification worker (2026-11-19, built by Claude)

**What shipped** (`src/CarInterior.Infrastructure/Notifications/`)
- `NotificationWorker` (hosted service) runs `NotificationProcessor` every `Notifications:PollSeconds` (15).
  - Claims with `UPDATE … WHERE id IN (SELECT … FOR UPDATE SKIP LOCKED) RETURNING *`, then sends **outside** any transaction.
  - `sending` older than 10 min is reclaimed (MP-032). The worker survives DB outages (logs and retries next tick).
- **Seller new order:** WhatsApp template `new_order_seller` (order, items, amount COD, customer, mobile, city + address), else email with the full details + panel link. **Done when either succeeds** (MP-030).
- **Owner:** one summary per parent order (`new_order_owner` WhatsApp, else email) (MP-005).
- **Outcomes:**
  - Permanent problems (channel not configured, no number/email, rejected token/number) on every channel → `needs_manual` (MP-033).
  - Caps (`Notifications:Caps`, per channel, hourly + Pakistan-day) → `failed_retry` at the moment the window frees, **no attempt used** (MP-031).
  - Transient → backoff 2/4/8/16 min; after 5 attempts → `gave_up`.
- **Attention digest:** new `needs_manual` / `gave_up` / stuck (>15 min) rows → one owner message (WhatsApp `owner_attention`, else email "[Action needed]"), max 1/h. Each row is reported once (MP-023/034).
- **Daily digest** at 21:00 Asia/Karachi to active sellers with activity: views, carts, orders, marked approximate. Idempotent through a unique `notification_log.dedupe_key` (MP-008). Sellers that can't be reached on any channel are recorded once, not retried all evening.
- **Global order limit:** the API now queues one `alert_owner` message per hour when it starts refusing orders.
- `notification_log` records every send (used by caps + digests). Template parameters are one line, ≤200 chars, never empty (MP-018).
- **Secrets** come only from env vars / an ACL'd `appsettings.Production.json`: `Notifications__WhatsApp__AccessToken`, `Notifications__Email__Password`.
- **Migration:** `NotificationWorker`.

**Tests:** `tests/…/BeP3/NotificationTests.cs` (14). They use fake senders and a fake clock on real PostgreSQL:
- no duplicates across runs, **3 parallel workers × 25 orders → each row sent exactly once**
- email fallback counts as done
- needs_manual + attention (once, 1/h, only new items), owner email fallback
- backoff → gave_up at 5
- caps don't burn attempts (zero cap and hourly window)
- reclaim after 10 min
- sanitised parameters
- digest before/after 21:00 and idempotent; paused seller excluded
- global-limit owner alert

`verify-backend.ps1` ×2: ✅ **54 passed, 0 skipped**.

**Not testable here (owner inputs):** real WhatsApp Cloud API delivery needs Meta-approved templates `new_order_seller`, `new_order_owner`, `owner_attention`, `daily_interest_seller`, plus a phone number ID and token. Real email needs the `orders@carinterior.pk` SMTP account. Both are on the go-live checklist.

---

## BE-P5: events + seller applications (2026-11-20, built by Claude)

**What shipped**
- `POST /api/v1/events` (`EventCounter`, `EventFlushWorker`) always answers `204`. The request path is **memory only** (no DB call), so a flood can't slow `/orders` (MP-006).
  - Only the 4 known events and active SKUs count (MP-013).
  - Counted once per tab id per event/SKU/day.
  - Ceilings: 150 events per session per 6 h, 1,500/h globally, 500 per SKU per day (all in `Events` config).
  - Counts are flushed every 60 s to `event_daily` with one upsert statement per key; a failed flush keeps the counts for the next one, and the last minute is flushed on shutdown.
  - Orders are counted per SKU when an order is saved.
  - No IP, user agent or customer data is stored; the tab id lives only in memory.
- `POST /api/v1/seller-applications`
  - Ports the GAS validation: required fields, 03 mobile, `https://` Facebook/Instagram only (lookalike domains rejected), consent, honeypot.
  - Turnstile; 1 per phone per 10 min, 50 per Pakistan day (MP-020).
  - Returns `201 {ok, application_id:"APP-yyMMdd-NNNN"}` and queues **one** owner alert (`alert_owner` through the BE-P3 worker).
- The storefront needs no further change (BE-P2 already points beacons and the form at these endpoints).

**Tests:** `tests/…/BeP5/EventsAndApplicationsTests.cs`, 16 new:
- dedupe, junk ignored, ceilings, order counting, flush failure → retry
- **event flood (8 parallel loops, hundreds of beacons) while placing orders: every order 201 and < 2 s**
- application validation/limits/owner alert

`verify-backend.ps1` ×2: ✅ **70 passed, 0 skipped**.

**Browser E2E (storefront :8778 → API :5077):**
- 3 beacons → `204`, flushed to `event_daily` (CI-HL-005: 1 view, 1 cart, 1 WhatsApp click).
- "Become a seller" form → `201` "Application received" with ref **APP-261120-0003**, plus a pending owner alert in the outbox.

**Moved to BE-P4:** the "approve application → create seller" action (atomic, MP-011) and the Interest screen, because both need logins.

---

## BE-P4 (part 1): logins + panel API (2026-11-20, built by Claude)

**What shipped** (`src/CarInterior.Api/Auth/`)
- **Logins:** ASP.NET Core Identity, cookie `ci_panel` (HttpOnly, SameSite=Strict, Secure outside Development, 12 h sliding).
  - Antiforgery header `X-CSRF-TOKEN` (from `GET /api/v1/auth/csrf`) is required on **every** POST/PUT.
  - Lockout: 5 failures / 15 min **per account**; wrong 2FA codes count too. Unknown email and wrong password give the same answer.
  - Passwords: 12+ characters.
- **Owner 2FA is mandatory:**
  - Owner screens need role `owner` **and** `amr=mfa`. An owner without 2FA can sign in only to enrol (`/auth/2fa/setup` → QR/`otpauth://` URI → `/auth/2fa/enable`), which also issues 8 one-time recovery codes.
  - **Bug found and fixed while testing:** Identity's periodic security-stamp check dropped `amr=mfa`, which would have locked the owner out of owner screens about 5 minutes after every login. The claim is now carried across the refresh, and the invite test exercises it (stamp checked on every request).
- **Owner bootstrap:** `CarInterior.Api.exe create-owner <email>` prints a one-time link to set the password (no password on the command line or in logs).
- **Seller users:**
  - The owner invites by email and gets a link (3 days, single use, token in the URL fragment so it never reaches server logs) to send by WhatsApp.
  - Disable ends existing sessions (security stamp, checked every 5 min).
- **Owner API** `/api/v1/owner/*`:
  - dashboard
  - orders (filters, detail with history + notifications), any-status change
  - **CSV for couriers** (formula-injection safe)
  - sellers (status, private WhatsApp/email, public WhatsApp, address, hours), invite/re-invite/disable/enable users
  - applications: **approve atomically** (row lock; double click → 409; creates the seller `S00N` with WhatsApp `92…`) / reject
  - products, catalog sync, interest
  - notifications list / retry / mark handled
- **Seller API** `/api/v1/seller/*`:
  - Scoped by the `seller_id` **claim** only; query parameters are ignored. Other sellers' orders return 404, identical to missing ones.
  - Orders (new first), detail with customer contact, status flow `new→confirmed→dispatched→delivered`, cancel/return with a reason, interest, profile.
- **Audit log:** every status change, approval, seller edit, user invite/disable, catalog sync and notification action, written as `role:userId` with IDs only (no phone or email values).
- **Panel hosting:** `/panel/` is served from `wwwroot/panel` with a strict CSP (no inline scripts, `frame-ancestors 'none'`); hashed assets cached, `index.html` no-cache. A placeholder page shows until the React build is copied in.

**Tests:** `tests/…/BeP4/PanelAuthTests.cs`, 12 new:
- anonymous 401
- lockout + no enumeration
- full owner 2FA enrolment + code required + recovery code single-use
- CSRF refused
- **cross-seller list/detail/status attempts → 404, seller on owner endpoints → 403**
- status flow + audit (no PII)
- owner sees all
- **6 parallel approve clicks → exactly 1 seller created**
- invite (weak/forged/reused token refused) → login → disable ends the live session
- CSV formula neutralised
- notification retry/resolve
- panel CSP + cookie flags

`dotnet test`: ✅ **82 passed, 0 skipped**. `create-owner` smoke-tested (exit 0, link shape correct).

---

## BE-P6: deployment (2026-11-20, built by Claude)

**What shipped**
- `scripts/deploy/`:
  - `publish.ps1`: package `app/data/deploy`; no dev settings; warns if the panel isn't built.
  - `install-service.ps1`: Windows service as the virtual account `NT SERVICE\CarInteriorApi`, delayed auto-start, depends on PostgreSQL, restart on failure, least-privilege ACLs, config readable only by Administrators, SYSTEM and the service.
  - `setup-database.ps1`:
    - `carinterior_app` (no superuser/createdb) owns the DB; `carinterior_restore` (CREATEDB only).
    - Random passwords go only into ACL'd files, sent on stdin, never on a command line. It warns if PostgreSQL listens beyond localhost.
  - `update-service.ps1`: backup, rollback copy, migrate, health check, **automatic rollback**.
  - `backup.ps1`: `pg_dump` + verify + 30-day retention + rclone (crypt) off-site.
  - `restore-test.ps1`: restores into a scratch DB, checks it, drops it.
  - `register-tasks.ps1`: 02:30 nightly backup, Sunday 04:00 restore test.
  - `build-storefront.ps1`: public files only, sets `apiBaseUrl` / Turnstile site key in the copy; fails if any source/doc file would ship.
- **API:**
  - `migrate` and `reset-2fa <email>` commands.
  - Kestrel limits.
  - `X-Forwarded-Proto` trusted from loopback only.
  - CLI commands default to Production like the service.
- `_headers` for Cloudflare Pages (HSTS + CSP Report-Only). Docs: `ops/WINDOWS-SERVER-RUNBOOK.md`, `ops/GO-LIVE-CHECKLIST.md`. The old runbooks now point to these.

**Bugs found by the production dry run (all fixed + regression-tested):**

| ID | Sev | Bug | Fix |
|---|---|---|---|
| BE-013 | 🔴 | Behind Cloudflare Tunnel, Kestrel sees plain HTTP, so Secure-only antiforgery threw on **every** panel request (`GET /auth/csrf` → 500). Nobody could have logged in | `UseForwardedHeaders(XForwardedProto)` trusting loopback only. Tests: forwarded HTTPS from loopback → 200 + `secure; samesite=strict` cookie; the same header from a non-local peer is ignored |
| BE-014 | 🟠 | `import-catalog` CLI defaulted to the *Development* environment, so on the server it would read the wrong settings | Defaults to Production (the dev script still sets Development explicitly) |
| BE-015 | 🟠 | The old docs said "publish the repository root" to Pages, which would publish backend source, tests and `BUGS.md` | `build-storefront.ps1` + docs updated; the script refuses to output `.cs/.ps1/.md/appsettings*` |
| BE-016 | 🟡 | A lost authenticator with no recovery codes had no way back in | `reset-2fa <email>` (server admin only); 2FA is required again on next sign-in |
| BE-017 | 🟢 | Windows PowerShell 5.1 reads BOM-less scripts as ANSI, which garbled non-ASCII characters in log lines | All deploy scripts are ASCII-only; all 8 parse with zero errors on PS 5.1 |

**Verification on this machine**
- `dotnet test`: ✅ **85 passed, 0 skipped**, including 3 production-mode tests.
- The published build ran from a server-style folder in Production mode against PostgreSQL:
  - `migrate`, `import-catalog` ("Catalog matches products.json") and health all OK.
  - HSTS present, no `Server` header, unknown Host → 400, CORS allows only `https://carinterior.pk`, panel CSP strict.
  - Data-protection keys DPAPI-encrypted; logs in the configured folder.
- `backup.ps1` → "Backup OK" (verified listing). `restore-test.ps1` → "RESTORE TEST OK: products=26 sellers=5 orders=85 migrations=3", scratch DB dropped; with no backups → exit 1.
- `build-storefront.ps1` → 476 public files, `apiBaseUrl` set in the copy only.
- `reset-2fa` → exit 0 for a known user, 2 for an unknown one.

**Not verifiable here (needs the owner / server):** service install + scheduled tasks (admin rights), Cloudflare Tunnel/DNS/Pages/Turnstile, real WhatsApp/SMTP, reboot and power-cut drills, the panel `npm run build`. All of these are on `ops/GO-LIVE-CHECKLIST.md`.

---

## End-to-end review: 2026-11-20 (7 parallel reviewers + spot checks), high + medium fixed

34 findings: 6 high, 13 medium, 15 low. The 10 most serious were checked against the code before fixing; all were real.
Every fix below is done, with a regression test where it can be tested here. `verify-backend.ps1` ×2: ✅ **94 passed, 0 skipped**.

| ID | Sev | Issue | Fix | Test |
|---|---|---|---|---|
| RV-01 | 🟠 High | Storefront made a new `order_id` on every click: a lost reply + retry created a **duplicate order** | One id per checkout attempt (sessionStorage, survives reload); new id only on cart/phone change or after success | Browser check: same id on retry/reload; new on cart change, phone change and after success |
| RV-02 | 🟠 High | `update-service.ps1` copied `appsettings.Production.json` (all secrets) into an **unprotected** `releases\` folder | Rollback copy excludes the config; `releases\` is Administrators + SYSTEM only | Parse check (needs a server to run) |
| RV-03 | 🟠 High | `C:\CarInterior` kept the inherited `C:\` ACL, so on Windows 11 any signed-in user could **replace the service binaries** | `install-service.ps1` resets the tree to Administrators + SYSTEM first, then grants the service only what it needs | Parse check |
| RV-04 | 🟠 High | `setup-database.ps1 -RotatePasswords` changed the DB password but left the running API on the old one, so it **broke later** | Restarts the service when it is running | Parse check |
| RV-05 | 🟠 High | `/2fa/setup` replaced the **live** authenticator key before the new one was confirmed (phone switch could lock the owner out) | New key kept as *pending*; the old key works until a code from the new key is confirmed in `/2fa/enable` | `Switching_phones_keeps_the_old_authenticator_until_the_new_one_is_confirmed` |
| RV-06 | 🟠 High | A notification reported as "stuck" was **never re-reported** when it finally gave up | Moving to `gave_up` / `needs_manual` re-queues it for the owner's attention digest | `A_row_reported_as_stuck_is_reported_again_when_it_finally_gives_up` |
| RV-07 | 🟡 Med | SMTP servers that drop the line on QUIT turned a **delivered** email into a retry (duplicates) | Delivered = done; disconnect errors ignored; every SMTP error classified (sender rejected → needs_manual) | Code review |
| RV-08 | 🟡 Med | Rows stuck in `sending` were reclaimed without using an attempt, so a crash loop was **re-sent forever** | Reclaim counts an attempt; at the max it becomes `gave_up` and the owner is told | `Reclaimed_rows_use_an_attempt_and_a_crash_looping_row_gives_up` |
| RV-09 | 🟡 Med | A failed `notification_log` write after a delivered message caused a resend and poisoned the rest of the batch | Failure is logged, the row is detached, the send still counts as delivered | Code review |
| RV-10 | 🟡 Med | Anyone could **lock the owner out** with 5 wrong passwords, and the 429 revealed that the account exists | 2FA accounts don't lock on wrong passwords (the code is still required; wrong codes do count); locked = same 401 as a wrong password | `Wrong_password_spam_cannot_lock_out_an_owner_with_2fa`, lockout test updated |
| RV-11 | 🟡 Med | Wrong current passwords on `/auth/password` weren't counted; wrong codes on `/2fa/enable` ignored the lockout | Both count towards the lockout and respect it | `Wrong_current_password_on_change_counts_towards_lockout` |
| RV-12 | 🟡 Med | Courier CSV over 5,000 rows dropped the **newest** orders silently | Newest 5,000 kept, with a note row + `X-CarInterior-Truncated` header | Code review |
| RV-13 | 🟡 Med | Per-phone and global order limits were check-then-insert: parallel requests exceeded them | Limits + insert run under a PostgreSQL advisory lock in one transaction | `Parallel_orders_from_one_phone_cannot_exceed_the_per_phone_limit` |
| RV-14 | 🟡 Med | With Turnstile on, a resend of a **saved** order got "Verification failed" (token already spent) | Saved-order replay is checked before bot verification | `A_resent_order_gets_its_saved_answer_even_after_the_turnstile_token_was_spent` |
| RV-15 | 🟡 Med | Seller application and its owner alert were two separate saves; a double click made two | One transaction under an advisory lock | `Double_clicked_seller_application_is_saved_once_with_one_owner_alert` |
| RV-16 | 🟡 Med | Duplicate beacons used up the hourly event budget; random tab ids grew memory without limit | Duplicates dropped before any counter; global cap checked first; session table capped at 50,000; flush keeps counts on any error | `Duplicate_beacons_do_not_use_up_the_hourly_event_budget` |
| RV-17 | 🟡 Med | Panel: no paging past 50 seller orders; errors hidden behind the reason dialog; failed sign-out silently went back in; specific 403 messages masked | Paging, errors shown inside the dialog, sign-out failure shown, specific messages first | Not compiled here (npm blocked) |
| RV-18 | 🟢 Low | 5 id collisions ended in a non-JSON 500 | JSON 503 the storefront understands | Code review |

**Low findings still open (polish):**
- raw error codes on the seller application form
- the invite text hard-codes "3 days"
- the order search box drifts from the URL
- reinvite isn't audited
- `create-owner` on a seller email makes a dual-role user
- the digest has no catch-up after downtime between 21:00 and midnight
- some Meta 400 codes are classified as transient
- no global 401 redirect in the panel
