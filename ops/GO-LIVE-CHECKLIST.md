# CarInterior.pk: go-live checklist (owner)

The code is built and tested (BE-P1…P6; see `BUGS.md`). What remains needs **your** accounts, server or money, so only you can do it.
Step-by-step details for each line: `ops/WINDOWS-SERVER-RUNBOOK.md` (section numbers in brackets).

**Testing first on your home PC?** Follow `ops/HOME-PC-TEST-SERVER.md` (test addresses `test.`, `test-api.`, `test-panel.carinterior.pk`).

## A. Accounts and secrets (do first, they take days)

| # | Step | Done |
|---|---|:-:|
| A1 | Password manager set up; every secret below goes there | ☐ |
| A2 | **Meta WhatsApp Business**: verify the business, add a number, get **Phone number ID** + **permanent access token** (System user) | ☐ |
| A3 | Submit the 4 WhatsApp templates exactly as in [§10] and wait for approval (usually same day) | ☐ |
| A4 | **SMTP**: create `orders@carinterior.pk` (Zoho Mail free / Google Workspace / Brevo); note host, port, username, password | ☐ |
| A5 | **Cloudflare** account; add `carinterior.pk`; change nameservers at the registrar [§7.1] | ☐ |
| A6 | **Backblaze B2** (or OneDrive/S3) bucket + app key for backups [§8] | ☐ |

## B. Server

| # | Step | Done |
|---|---|:-:|
| B1 | Server on a UPS; BIOS "power on after AC loss"; no sleep; Windows Update outside active hours; BitLocker [§1] | ☐ |
| B2 | ASP.NET Core Runtime 10 + PostgreSQL 17 (localhost only, strong `postgres` password) [§1–2] | ☐ |
| B3 | On a PC with normal internet: `npm install` + `npm run build` in `panel\`, then `scripts\deploy\publish.ps1` [§3] | ☐ |
| B4 | On the server (admin): `install-service.ps1` → `setup-database.ps1` → `register-tasks.ps1` [§4] | ☐ |
| B5 | Fill `C:\CarInterior\app\appsettings.Production.json`: Turnstile secret, WhatsApp, SMTP, your WhatsApp + email; restart service [§5] | ☐ |
| B6 | Cloudflare Tunnel: `api.carinterior.pk` + `panel.carinterior.pk` → `http://127.0.0.1:5077` [§7.2] | ☐ |
| B7 | `create-owner` → set password → **scan 2FA QR** → save recovery codes offline [§6] | ☐ |
| B8 | Panel → Sellers → Hasnain: private WhatsApp/email for alerts, **Invite** a user, send the link to the shop [§6] | ☐ |

## C. Storefront and protection

| # | Step | Done |
|---|---|:-:|
| C1 | Turnstile site for `carinterior.pk` (site key → storefront, secret → API) [§7.4] | ☐ |
| C2 | `scripts\deploy\build-storefront.ps1 -TurnstileSiteKey <site key>` → upload `out\storefront` to Cloudflare Pages; domains `carinterior.pk` + `www` [§7.3] | ☐ |
| C3 | Cloudflare: Always Use HTTPS, TLS ≥ 1.2, HSTS; rate-limit rule on `/api/v1/auth/` [§7.1, §7.5] | ☐ |
| C4 | Off-site encrypted backups via rclone; "Off-site copy OK" + "RESTORE TEST OK" in `backup.log` [§8] | ☐ |
| C5 | UptimeRobot keyword monitor on `https://api.carinterior.pk/health` + the storefront [§9] | ☐ |

## D. Drills with QA, then launch

| # | Step | Done |
|---|---|:-:|
| D1 | Reboot drill, power-cut drill, internet-down drill, update/rollback drill [§11] | ☐ |
| D2 | Real COD order on carinterior.pk: shop gets WhatsApp → confirms → dispatches → delivers in the panel; you get the summary | ☐ |
| D3 | A week later with no CSP violations in the browser console: rename the CSP header in `_headers` from `-Report-Only` to enforced (CI-008) | ☐ |
| D4 | After launch: delete `google-apps-script/` (deprecated; spec §8) | ☐ |

## What is already verified (no action needed)

| Area | Evidence |
|---|---|
| Orders, notifications, events, applications, logins, panel API | 85 automated tests on real PostgreSQL; `scripts\verify-backend.ps1` passes twice in a row |
| Storefront ↔ API | Real orders, price-changed correction, beacons and seller applications placed through the browser against the local API |
| Production mode | Published build run from a server-style folder: migrate, catalog import, health, HSTS, host filtering, CORS, strict panel CSP, DPAPI-protected keys, Secure cookies behind the tunnel |
| Backups | `backup.ps1` + `restore-test.ps1` run against real PostgreSQL: dump verified, restored into a scratch DB, counts checked, scratch dropped; failure path exits 1 |
| **Not verified here** | The React panel build (npm blocked on the bank network: B3), real WhatsApp/SMTP delivery (A2–A4), Windows service install + scheduled tasks (need admin on the server: B4), Cloudflare (A5, B6, C1–C3) |
