# CarInterior.pk: test server on your home PC

Run the real backend on your **home PC** for Phase 1 testing with **Hasnain Auto Decoration** as the only shop.
Everything stays private behind **test addresses** until you decide to go live, so real customers never see the test system.

| What | Test address |
|---|---|
| Storefront (test copy of the website) | `https://test.carinterior.pk` |
| API (orders, panel data) | `https://test-api.carinterior.pk` |
| Panel (you + Hasnain) | `https://test-panel.carinterior.pk/panel/` |

```
Phone / browser ──HTTPS──► Cloudflare ──Tunnel (outbound only, no router changes)──► your home PC
                                                                                      ├─ CarInteriorApi (Windows service, port 5077)
                                                                                      └─ PostgreSQL 17 (local only)
test.carinterior.pk = static storefront on Cloudflare Pages (calls test-api.carinterior.pk)
```

**Time needed:** about 2 hours the first time. **Cost:** free (Cloudflare free plan, Zoho Mail free, Meta test number).

> **Do this on your home PC, not the bank laptop.** The bank firewall blocks npm, and running a public server on a bank device
> is a policy risk.

---

## 0. Before you start

| You need | Notes |
|---|---|
| Windows 10/11 PC, 8 GB RAM, ~10 GB free disk | It must stay **on** while you test (see §10 for sleep and power) |
| Admin rights on the PC | Every install command runs in **PowerShell as Administrator** |
| The `carinterior.pk` domain added to **Cloudflare** (free) | Dashboard → *Add site* → change the nameservers at your registrar. This can take a few hours, so do it first |
| GitHub access to `AAQSOLS/CarInterior` | Push the latest commits from the office laptop first (`git push` there), so the home PC gets the latest fixes |
| A password manager | Every password below goes **only** there |

## 1. Install the tools (once)

Open **PowerShell as Administrator** and run these one at a time:

```powershell
winget install --id Git.Git -e
```

```powershell
winget install --id Microsoft.DotNet.SDK.10 -e
```

```powershell
winget install --id OpenJS.NodeJS.LTS -e
```

```powershell
winget install --id PostgreSQL.PostgreSQL.17 -e
```

```powershell
winget install --id Cloudflare.cloudflared -e
```

- **PostgreSQL** asks for a password for the `postgres` user: make a long random one and **save it in the password manager**.
  Keep port **5432**.
- **Close and reopen** PowerShell (as Administrator) so the new tools are on the PATH, then check:

```powershell
git --version; dotnet --version; node --version; psql --version; cloudflared --version
```

### Lock PostgreSQL to this PC only

1. Open `C:\Program Files\PostgreSQL\17\data\postgresql.conf` in Notepad (as Administrator) and set `listen_addresses = 'localhost'`.
2. Restart it:

```powershell
Restart-Service postgresql-x64-17
```

## 2. Get the code

```powershell
cd C:\
```

```powershell
git clone https://github.com/AAQSOLS/CarInterior.git C:\src\CarInterior
```

A browser window asks you to sign in to GitHub. Use the account that can see `AAQSOLS/CarInterior`.

Optional, to check everything works on this PC (takes 1 to 2 minutes; uses a separate throwaway test database):
see `BUGS.md` → "BE-P1 ready for QA" for the `CARINTERIOR_TEST_PG` setup, then run `.\scripts\verify-backend.ps1`.

## 3. Build the panel and the package

```powershell
cd C:\src\CarInterior\panel
```

```powershell
npm install
```

```powershell
npm run build
```

- `npm run build` first type-checks the panel. The panel was written on the office laptop without npm, so **this is its first
  compile**. If it prints TypeScript errors, copy them to Claude and they'll be fixed.
- Success puts the panel into `src\CarInterior.Api\wwwroot\panel\`.

Then build the server package:

```powershell
cd C:\src\CarInterior
```

```powershell
.\scripts\deploy\publish.ps1
```

It prints `Package ready: C:\src\CarInterior\out\carinterior-<date>`. If PowerShell refuses to run scripts, run this once and repeat:

```powershell
Set-ExecutionPolicy -Scope CurrentUser RemoteSigned
```

## 4. Install the API as a Windows service

```powershell
cd C:\src\CarInterior\out\carinterior-<date>
```

```powershell
.\deploy\install-service.ps1
```

```powershell
.\deploy\setup-database.ps1
```

- `install-service.ps1` creates `C:\CarInterior\…` and the **CarInteriorApi** service (low-privilege account, starts with Windows,
  restarts on crash).
- `setup-database.ps1` asks for the **postgres password** from §1. It creates the database and a limited app user, applies the
  schema, imports Hasnain + the 26 products, starts the service and checks it is healthy.

Check:

```powershell
Invoke-WebRequest http://127.0.0.1:5077/api/v1/health -UseBasicParsing | Select-Object -ExpandProperty Content
```

It must print `{"status":"ok"}`.

## 5. Point the API at the test addresses

Open **Notepad as Administrator** → `C:\CarInterior\app\appsettings.Production.json` and change these keys.
Leave `ConnectionStrings` exactly as the script wrote it.

```json
"AllowedHosts": "test-api.carinterior.pk;test-panel.carinterior.pk;localhost;127.0.0.1",

"Cors": { "AllowedOrigins": [ "https://test.carinterior.pk" ] },

"Auth": {
  "KeysDirectory": "C:\\CarInterior\\keys",
  "PanelUrl": "https://test-panel.carinterior.pk/panel/"
},

"Notifications": {
  "PanelUrl": "https://test-panel.carinterior.pk/panel/",
  "WhatsApp": { "PhoneNumberId": "", "AccessToken": "" },
  "Email": { "Host": "smtp.zoho.com", "Port": 587, "Security": "StartTls", "Username": "orders@carinterior.pk", "Password": "<from password manager>", "From": "orders@carinterior.pk" },
  "Owner": { "WhatsappE164": "92XXXXXXXXXX", "Email": "you@example.com" }
}
```

| Setting | What to put |
|---|---|
| `Owner.WhatsappE164` / `Owner.Email` | **Your** WhatsApp (92…, no `+` or spaces) and email: order summaries and "action needed" alerts go here |
| `Email.*` | Your SMTP mailbox (Zoho: `smtp.zoho.com`, 587, StartTls). Leave `Host` empty if it isn't ready yet |
| `WhatsApp.*` | Fill in later (§8). Empty is fine: alerts then go by email, or show under **Alerts** in the panel |
| `Turnstile.SecretKey` | Fill in at §7.3 |

Save, then restart the service:

```powershell
Restart-Service CarInteriorApi
```

## 6. Cloudflare Tunnel (puts the API online, no router or port changes)

1. Cloudflare dashboard → **Zero Trust** → *Networks* → **Tunnels** → *Create a tunnel* → **Cloudflared** → name it `carinterior-home`.
2. Choose **Windows**. Copy the command it shows (`cloudflared.exe service install <long token>`) and run it in **admin PowerShell**.
   The token is a secret: don't paste it anywhere else.
3. In the tunnel → **Public Hostnames** → add two:

| Subdomain | Domain | Service |
|---|---|---|
| `test-api` | `carinterior.pk` | **HTTP** → `127.0.0.1:5077` |
| `test-panel` | `carinterior.pk` | **HTTP** → `127.0.0.1:5077` |

4. From your **phone (mobile data, not Wi-Fi)**:
   - `https://test-api.carinterior.pk/api/v1/health` should show `{"status":"ok"}`;
   - `https://test-panel.carinterior.pk/panel/` should show the sign-in page.

## 7. Test storefront on Cloudflare Pages

### 7.1 Build the storefront

```powershell
cd C:\src\CarInterior
```

```powershell
.\scripts\deploy\build-storefront.ps1 -ApiBaseUrl https://test-api.carinterior.pk/api/v1
```

This creates `out\storefront` (public files only, with the test API address filled in). The repo's own `js/config.js` stays empty.

### 7.2 Upload

1. Cloudflare → **Workers & Pages** → *Create* → **Pages** → *Upload assets*.
2. Project name `carinterior-test`, and upload the **`out\storefront`** folder.
3. Then *Custom domains* → add **`test.carinterior.pk`**.
4. Open `https://test.carinterior.pk`: the site loads, and *Add to cart → Checkout* shows the order form.

To update it later: run §7.1 again, then *Create new deployment* in the same Pages project.

### 7.3 Bot protection (Turnstile)

1. Cloudflare → **Turnstile** → *Add widget* → hostname `test.carinterior.pk` → mode **Managed**.
2. Put the **secret key** into `Turnstile.SecretKey` in `appsettings.Production.json`, then run `Restart-Service CarInteriorApi`.
3. Rebuild the storefront with the **site key** and upload it again (§7.2):

```powershell
.\scripts\deploy\build-storefront.ps1 -ApiBaseUrl https://test-api.carinterior.pk/api/v1 -TurnstileSiteKey <SITE key>
```

## 8. WhatsApp (Meta test number)

For testing you don't need business verification:

1. Go to `developers.facebook.com` → *Create app* → **Business** → add **WhatsApp**. You get a free **test phone number** and a
   temporary token (valid 24 h).
2. Under *API Setup* → *To*, add the numbers allowed to receive messages: **yours and Hasnain's** (up to 5).
3. Create the 4 templates (category **Utility**, language **English**) with the exact text in `ops/WINDOWS-SERVER-RUNBOOK.md` §10:
   `new_order_seller`, `new_order_owner`, `owner_attention`, `daily_interest_seller`.
4. Put **Phone number ID** and the **token** into `Notifications.WhatsApp` in `appsettings.Production.json`, then run
   `Restart-Service CarInteriorApi`.

The temporary token expires daily. For longer tests create a **System user** token in Meta Business Settings, which doesn't
expire. Until WhatsApp works, alerts go by email.

## 9. Your login, Hasnain's login, first test order

### 9.1 Your owner account

```powershell
& 'C:\CarInterior\app\CarInterior.Api.exe' create-owner you@example.com
```

1. Open the printed link and set a password of 12 or more characters.
2. Sign in at `https://test-panel.carinterior.pk/panel/` and scan the QR code with Google or Microsoft Authenticator.
3. Save the 8 recovery codes offline.

### 9.2 Set up Hasnain

Panel → **Sellers** → *Hasnain Auto Decoration* → **Edit contact**:

- **Private WhatsApp** = Hasnain's number (`92…`); this is where new-order alerts go.
- **Email** (optional).
- **Invite** → his email → copy the link and send it to him on WhatsApp. He sets a password and sees only his own orders.

### 9.3 Test plan (tick them off)

| # | Test | Expected |
|---|---|---|
| 1 | Place a COD order on `https://test.carinterior.pk` | "Order received" with an order number |
| 2 | Hasnain's phone | WhatsApp "New CarInterior.pk order …" (or an email if WhatsApp isn't set up yet) |
| 3 | Your phone | Order summary (WhatsApp or email) |
| 4 | Hasnain's panel | Order under *My orders* → he presses **Confirmed → Dispatched → Delivered** |
| 5 | Your panel → Orders | Status updates appear; **CSV for courier** downloads |
| 6 | Turn the PC's Wi-Fi off, place an order, turn it on | The storefront still loads and shows "Order NOT confirmed" + the email hand-off; no fake success |
| 7 | Restart the PC | After login: the API, PostgreSQL and the tunnel all start by themselves; health OK from your phone |
| 8 | After 21:00 PKT, with some product views that day | Hasnain gets the daily interest message |
| 9 | Backups (optional for testing) | `.\deploy\register-tasks.ps1` (from the package folder), then `Start-ScheduledTask 'CarInterior nightly backup'` → "Backup OK" in `C:\CarInterior\logs\backup.log` |

Delete test orders before going live: just reset the database, or ask Claude for a cleanup script.

## 10. Home-PC rules while it acts as a server

- **No sleep:**

```powershell
powercfg /change standby-timeout-ac 0; powercfg /change hibernate-timeout-ac 0
```

- **Load-shedding:** put it on a **UPS**, and in the BIOS set *Restore on AC power loss* to **Power On**.
- **Windows Update:** set *Active hours* to 08:00–23:59, so restarts happen at night. All services start by themselves.
- **Don't** open any ports on your router. The tunnel needs none.
- Turn on **BitLocker** (Settings → Privacy & security → Device encryption) if the PC has customer data on it.

## 11. Updating to a newer version

On the home PC:

```powershell
cd C:\src\CarInterior; git pull
```

```powershell
cd panel; npm install; npm run build; cd ..
```

```powershell
.\scripts\deploy\publish.ps1
```

```powershell
cd .\out\carinterior-<new date>; .\deploy\update-service.ps1
```

`update-service.ps1` backs up the database, keeps the old version, updates, checks health, and **rolls back by itself** if the new
version doesn't start.

## 12. Going live later (same machine or a real server)

Once the test plan passes:

1. **Addresses:** in `appsettings.Production.json` replace the test addresses with `api.carinterior.pk`, `panel.carinterior.pk` and
   CORS `https://carinterior.pk`, `https://www.carinterior.pk`.
2. **Tunnel:** add the hostnames `api` and `panel` (same `127.0.0.1:5077`).
3. **Storefront:** rebuild with `-ApiBaseUrl https://api.carinterior.pk/api/v1` and a production Turnstile site key, and upload it
   to the **production** Pages project on `carinterior.pk`.
4. **WhatsApp:** use the real business number with a permanent token; business verification is needed for messaging any customer
   or shop number.
5. Follow `ops/GO-LIVE-CHECKLIST.md` for the rest (off-site backups, uptime monitor, drills).

## If something goes wrong

| Problem | Check |
|---|---|
| Health check fails locally | `Get-Service CarInteriorApi,postgresql-x64-17`; then `Get-Content C:\CarInterior\logs\carinterior-*.log -Tail 50` |
| Works locally, not from your phone | Zero Trust → Tunnels: the tunnel must be **Healthy**; `Get-Service cloudflared`; the hostname must be **HTTP** `127.0.0.1:5077` |
| `400 Bad Request` on test-api / test-panel | That host is missing from `AllowedHosts` (§5) |
| Checkout says "Order NOT confirmed" while the API is up | Browser console: a CORS error means `Cors.AllowedOrigins` must be exactly `https://test.carinterior.pk` (no trailing `/`) |
| "Verification failed" on checkout | The Turnstile site key on the storefront and the secret key in the API config come from different widgets |
| Panel shows "panel has not been built" | §3 `npm run build` didn't run before `publish.ps1`; rebuild and publish again, then run `update-service.ps1` |
| WhatsApp not arriving | Panel → **Alerts**: the reason is shown (template not approved, number not on the test allow-list, token expired) |
