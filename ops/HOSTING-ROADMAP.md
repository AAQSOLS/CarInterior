# CarInterior.pk hosting roadmap (free start)

**Written:** 2026-11-26. **Goal:** carinterior.pk live on free services, using the domain bought from **Nexus.pk** (domain only, no hosting).
`carinterior.aaqtechnologies.com` stays a dev/test server only; nothing in this plan depends on it.
Details for the backend steps are in `ops/WINDOWS-SERVER-RUNBOOK.md` and `ops/GO-LIVE-CHECKLIST.md`; this file sets the order and the hosting choices.

## Where things stand

| Item | Status |
|---|---|
| Domain `carinterior.pk` | Registered at Nexus.pk. Its nameservers now point to Cloudflare (`jihoon` and `leia`, changed through a Nexus support ticket, confirmed 2026-11-26). There is no website record yet, so nothing opens until Phase 2. |
| Website code | Ready (pre-launch fixes built and checked on 2026-11-27). `scripts/deploy/build-storefront.ps1 -NoApi` builds a clean public folder: 479 files, about 260 MB, largest file 3.3 MB (the Pages limit is 25 MB per file). |
| Backend (API + PostgreSQL + seller panel) | Built and tested; runs today only on the dev server. |
| Config | WhatsApp `923120506070` and Meta Pixel `2181646119125332` are in `js/config.js` (pushed). GA4 ID still empty. |
| Hosting, as set up on 2026-11-27 | A Cloudflare **Worker** named `carinterior` (static files), not a Pages project. Cloudflare builds it from GitHub `main` on every push and `carinterior.pk` is attached to it. `wrangler.jsonc` makes it publish only `out/storefront`; the Worker's build command must be `node scripts/test-storefront.js && node scripts/deploy/build-storefront.mjs --no-api`. Where this file says "Pages" or "upload", read "push to `main`". |
| Checkout | With no backend, the cart offers **"Order on WhatsApp"** to 0312 0506070 (built 2026-11-27). With a backend (Phase 5) it places a real cash-on-delivery order. |

## Target setup (all free)

```
Customer ─► carinterior.pk / www ─► Cloudflare (DNS, HTTPS, CDN) ─► Cloudflare Pages (website files)
                                         │
             info@ / orders@ email ─────►│ Email Routing ─► your Gmail
                                         │
             api. / panel. (Phase 5) ───►│ Cloudflare Tunnel ─► backend server (Docker: API + PostgreSQL + panel)
```

| Piece | Service | Cost |
|---|---|---|
| Domain | Nexus.pk (registrar) | yearly renewal only |
| DNS, HTTPS certificate, CDN, firewall | Cloudflare Free | free |
| Website | Cloudflare Pages (direct upload; unlimited bandwidth, 20,000 files, 25 MB per file) | free |
| Receive email at info@ / orders@ | Cloudflare Email Routing → Gmail | free |
| Send email from the API (order alerts) | Brevo free SMTP (300 emails/day) | free |
| Bot check on checkout | Cloudflare Turnstile | free |
| Backend (Phase 5) | Oracle Cloud Always Free VM, or your own Windows PC + Cloudflare Tunnel | free |
| Backups (Phase 5) | Backblaze B2 (first 10 GB free) | free |
| Uptime alerts | UptimeRobot free | free |

## Phase 0 — Accounts (you, 1 day)

1. **Nexus.pk client area:** log in, open carinterior.pk and check:
   - status is *Active*;
   - the registrant is you or your business;
   - note the expiry date and turn on auto-renew. A lapsed .pk domain is hard to get back.
2. **Cloudflare account** on an email you control long term, with 2FA on.
3. **Gmail** (or existing mailbox) that will receive info@ and orders@ mail.
4. Put every login in a password manager (go-live checklist A1).

**Done when:** you can log in to Nexus and Cloudflare and know the domain's expiry date.

## Phase 1 — Move DNS to Cloudflare (you, 30 min + waiting up to 24–48 h)

1. Cloudflare → **Add a domain** → `carinterior.pk` → **Free** plan. The scan finds no records; that is expected.
2. Cloudflare shows two nameservers (like `xxx.ns.cloudflare.com`). Copy both.
3. Nexus client area → carinterior.pk → **Nameservers** → use custom nameservers. Replace all the old ones with the two Cloudflare ones and save.
   - Nexus sends the change to PKNIC. For .pk this can take from a few hours up to 1–2 days.
4. Wait for Cloudflare's "carinterior.pk is now active" email.
5. Cloudflare → SSL/TLS:
   - turn on **Always Use HTTPS**;
   - set the minimum TLS version to **1.2**;
   - leave HSTS off until the site has worked for a week (Phase 4).

**Done when:** Cloudflare shows the domain as **Active**.

## Phase 2 — Website live (me first, then you; about 1 day)

**My code tasks (before you upload):**
1. `build-storefront.ps1`: add a "no backend yet" mode. **Done (S1):** `-NoApi` writes `apiBaseUrl: ""` into the built `js/config.js` and skips the API address check; it refuses to build if `whatsappE164` is empty.
2. **Checkout fallback. Done (S1):** when there's no backend, the cart offers **"Order on WhatsApp"**. It opens WhatsApp with the items, quantities, delivery fee, total, name, phone, city and address as a message to 0312 0506070. Nothing is sent until the customer presses send.
   - Meta records it as a lead (*Contact* event), not a Purchase.
   - The message is editable text, so check each WhatsApp order against the site on the confirmation call.
3. `_headers` for Pages. **Done (S1):** the `pages.dev` copies of the site are kept out of Google. **Still to decide before the first upload:** `_headers` also sends HSTS from day one, while Phase 1 step 5 says to wait a week. Recommended: remove that line and switch HSTS on in Cloudflare in Phase 4.
   - www to carinterior.pk is a Cloudflare redirect rule, added with the custom domains (your step 3 below).

**Your steps:**
1. Run `python scripts\build-seo-pages.py`, then `.\scripts\deploy\build-storefront.ps1 -NoApi`. It creates `out\storefront`.
2. Cloudflare → **Workers & Pages** → Create → **Pages** → **Upload assets**. Name the project `carinterior` and upload the **`out\storefront`** folder.
   - Never upload the repository root: it holds the backend code and private notes.
3. In the Pages project → **Custom domains**: add `carinterior.pk` and `www.carinterior.pk`. Cloudflare creates the DNS records itself.
4. Check on your phone:
   - https://carinterior.pk opens with the padlock, and www goes to the same site;
   - a product page and `/sitemap.xml` open;
   - the WhatsApp button and the WhatsApp order work;
   - Meta Events Manager → **Test events** shows PageView and ViewContent.

**Updating the site later:** rebuild, then upload a new deployment in the same Pages project (about a minute). Pages keeps old deployments, so you can roll back with one click.

**Done when:** carinterior.pk is live and a test WhatsApp order arrives.

## Phase 3 — Email (you, 30 min)

1. Cloudflare → **Email** → **Email Routing** → enable it (Cloudflare adds the MX and SPF records).
2. Add the addresses `info@carinterior.pk` and `orders@carinterior.pk`, both forwarding to your Gmail. Confirm the verification email.
3. Send a test email to info@ from another account.
4. Optional: reply *as* info@ from Gmail (Gmail → Settings → "Send mail as", using Brevo SMTP). Needed later anyway for the API's order emails.

**Done when:** mail to info@carinterior.pk lands in your Gmail.

## Phase 4 — Search, ads and analytics (you, 1 hour)

1. **Google Search Console:**
   - add a *Domain* property for carinterior.pk and verify it with the TXT record in Cloudflare DNS;
   - submit `https://carinterior.pk/sitemap.xml`.
2. **Meta:**
   - Business settings → Brand safety → **Domains** → add carinterior.pk and verify it with the TXT record in Cloudflare;
   - check Test events again.
3. **GA4:** create the property and send me the `G-...` ID; I add it and you re-upload.
4. **Google Business Profile:** set the website to https://carinterior.pk.
5. After a week with no problems: turn on **HSTS** in Cloudflare (12 months), the last step of go-live checklist C3.

## Phase 5 — Backend, still free (when you want real cart checkout and the seller panel)

This brings back COD checkout with order numbers, shop alerts on WhatsApp and email, and the owner and seller panel. Pick one option:

**Option A — Oracle Cloud Always Free (recommended free option)**
- It's an ARM virtual machine (Ampere A1, up to 4 cores and 24 GB RAM in the free tier) running the same Docker setup as the dev server.
- **Card:** the signup needs a card for identity checks; it isn't charged while you stay in the free limits.
- **Idle reclaim:** Oracle can take back *idle* Always Free machines. To avoid that, upgrade the account to Pay-As-You-Go. It still costs $0 inside the free limits; set a $1 budget alert.
- **My tasks:**
  - build the Docker images for ARM (arm64);
  - write a production `docker-compose` with secrets in a `.env` file kept only on the server;
  - set up the backups to Backblaze B2.

**Option B — your own Windows PC + Cloudflare Tunnel**
- This is the existing runbook (`ops/WINDOWS-SERVER-RUNBOOK.md`). It costs nothing, but the PC must stay on, on a UPS, with stable internet. If it's off, checkout is off.

**Both options:**
1. Cloudflare Tunnel publishes `api.carinterior.pk` and `panel.carinterior.pk`, with no open ports on the server.
2. Rebuild the website with `-ApiBaseUrl https://api.carinterior.pk/api/v1 -TurnstileSiteKey <site key>` and upload it. Checkout then switches from the WhatsApp fallback to real COD orders, and Meta gets *Purchase* events.
3. Finish the rest of `ops/GO-LIVE-CHECKLIST.md`: WhatsApp Business number and templates, Brevo SMTP, owner login with 2FA, invite Hasnain, backups, and the reboot and power-cut drills.

**Done when:** a real COD order goes from carinterior.pk to Hasnain's WhatsApp, gets confirmed in the panel, and appears in your summary.

## Phase 6 — When to start paying

Move the backend to a small paid server (about $5–12 a month, any Linux VPS) if any of these happens:
- Oracle reclaims or limits the free VM;
- the home PC (Option B) causes missed orders;
- orders grow to the point where an hour of downtime costs real money.

The Docker setup is the same, so the move is: back up → restore on the new server → point the Tunnel at it. The website stays on Cloudflare Pages either way.

## Running costs

| Phase | Monthly cost |
|---|---|
| 0–5 | **Rs 0** (only the yearly domain renewal at Nexus) |
| 6 | about Rs 1,500–3,500 a month for a VPS, only when needed |

## Who does what

| Step | You | Claude (code) |
|---|---|---|
| Phase 0, 1, 3, 4 | ✔ (accounts, DNS, email, verifications) | answer questions, check DNS |
| Phase 2 | build + upload | no-backend build switch, WhatsApp order fallback, header check |
| Phase 5 | Oracle or PC account, Tunnel, secrets | ARM images, production compose, backup setup, re-check |
