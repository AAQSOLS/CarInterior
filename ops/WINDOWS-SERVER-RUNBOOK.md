# CarInterior.pk: Windows server runbook (BE-P6)

**Who:** the owner (Qasam), with QA walking through it on the real server (`BACKEND-SPEC.md` §9 BE-P6).
**What runs where:**

```
Customer ──► carinterior.pk (Cloudflare Pages: static storefront, always up)
                 │ HTTPS fetch / beacon
                 ▼
Cloudflare edge (TLS, WAF, rate limit, Turnstile) ──► Cloudflare Tunnel (outbound only, no open ports)
                 ▼
Windows server:  cloudflared (service) ──► http://127.0.0.1:5077  CarInteriorApi (service, NT SERVICE\CarInteriorApi)
                                               ├─ /api/v1/*      orders, events, applications, auth, owner, seller
                                               ├─ /panel/        React panel (owner + shops)
                                               └─ PostgreSQL 17 on 127.0.0.1:5432 (service)
                 Nightly 02:30 backup → C:\CarInterior\backups + rclone (encrypted) off-site; Sunday 04:00 restore test
```

All scripts are in the package's `deploy\` folder (from `scripts\deploy\`). Run them in **Windows PowerShell as Administrator**.
Nothing secret is ever typed on a command line or stored in the repo.

---

## 0. Before you start (have these ready)

| Item | Where it goes |
|---|---|
| Server: Windows 11 Pro / Windows Server 2022+, 4 cores, 8 GB RAM, SSD, **UPS ≥ 30 min** | — |
| A password manager (Bitwarden / 1Password / KeePass) | Store every secret below **there**, nowhere else |
| Cloudflare account (free) + access to the `carinterior.pk` registrar | DNS + Tunnel + Pages + Turnstile |
| Meta WhatsApp Business: phone number ID + permanent token, 4 approved templates (§10) | API config |
| SMTP mailbox `orders@carinterior.pk` (Zoho Mail / Google Workspace / Brevo …) | API config |
| Off-site storage for backups (Backblaze B2 recommended) | rclone |

## 1. Prepare Windows (once)

1. **BIOS:** "Restore on AC power loss" = **Power On** (the server restarts by itself after load-shedding).
2. **Never sleep:** `powercfg /change standby-timeout-ac 0` and `powercfg /change hibernate-timeout-ac 0`.
3. **Windows Update:** Settings → Windows Update → Advanced → Active hours 08:00–23:59. Updates install and restart automatically
   outside those hours, which should be around 04:00. Every service below starts by itself after a restart.
4. Install the **ASP.NET Core Runtime 10.x (x64)** from `https://dotnet.microsoft.com/download/dotnet/10.0` (the "Hosting Bundle" also works).
5. Turn on BitLocker for the system disk (protects the DB and backups if the machine is stolen).

## 2. PostgreSQL 17 (once)

1. Install: `winget install PostgreSQL.PostgreSQL.17` (or the EDB installer). Set a **long random** password for `postgres` and save it
   in the password manager. Port 5432, service auto-start.
2. In `C:\Program Files\PostgreSQL\17\data\postgresql.conf` set `listen_addresses = 'localhost'`.
3. In `pg_hba.conf` keep **only** `host all all 127.0.0.1/32 scram-sha-256` and `host all all ::1/128 scram-sha-256` (plus the local line).
4. `Restart-Service postgresql-x64-17`. Windows Firewall must **not** allow inbound 5432 (the default).

## 3. Build the package (on a PC with normal internet, not the bank network)

```powershell
cd CarInterior\panel
npm install
npm run build                # puts the panel into src\CarInterior.Api\wwwroot\panel
cd ..
.\scripts\deploy\publish.ps1 # → out\carinterior-<date>\ {app, data, deploy, VERSION.txt}
```

Copy `out\carinterior-<date>` to the server (USB / OneDrive), e.g. `D:\deploy\carinterior-<date>`.
`publish.ps1` warns if the panel was not built.

## 4. Install the API (first time)

```powershell
cd D:\deploy\carinterior-<date>
.\deploy\install-service.ps1     # C:\CarInterior\{app,data,logs,keys,backups,config}, service "CarInteriorApi"
.\deploy\setup-database.ps1      # asks for the postgres password once; creates DB + least-privilege users, migrates, imports catalog, starts
.\deploy\register-tasks.ps1      # nightly backup 02:30 + Sunday restore test 04:00
```

- The service runs as the virtual account **`NT SERVICE\CarInteriorApi`**: no password, not an administrator, and it can only write
  `C:\CarInterior\logs` and `keys`.
- Startup is delayed-automatic, it depends on PostgreSQL, and it restarts after 10 s / 30 s / 60 s if it crashes.
- Check: `Invoke-WebRequest http://127.0.0.1:5077/api/v1/health -UseBasicParsing` → `{"status":"ok"}`.

## 5. Fill in the production settings

Open **Notepad as Administrator** → `C:\CarInterior\app\appsettings.Production.json` (only Administrators, SYSTEM and the service can read it):

| Setting | Value |
|---|---|
| `Turnstile:SecretKey` | Cloudflare Turnstile **secret** key (§7.4) |
| `Notifications:WhatsApp:PhoneNumberId`, `AccessToken` | From Meta (§10) |
| `Notifications:Email:Host/Port/Username/Password/From` | Your SMTP provider (`Security`: `StartTls` for 587, `SslOnConnect` for 465) |
| `Notifications:Owner:WhatsappE164` / `Email` | Your own WhatsApp (`92…`) and email for order summaries + alerts |

Then `Restart-Service CarInteriorApi`. Leave anything you don't have yet empty: the API still takes orders, and alerts it can't send
show as **Alerts → Needs action** in the panel.

## 6. First owner login

```powershell
& 'C:\CarInterior\app\CarInterior.Api.exe' create-owner you@example.com
```

1. It prints a one-time link (valid 3 days). Open it **after** the tunnel is up (§7), or on the server itself with
   `http://127.0.0.1:5077/panel/#/invite?...` (replace the host part).
2. Set a password of 12+ characters.
3. Sign in, then scan the QR code with an authenticator app. Save the 8 recovery codes offline.
4. **Sellers:** for Hasnain Auto Decoration, enter the private WhatsApp/email for order alerts, then **Invite** a user and send the link
   to the shop on WhatsApp.

## 7. Cloudflare (DNS, Tunnel, storefront, Turnstile, WAF)

1. **DNS:** add `carinterior.pk` to Cloudflare (free plan) and change the nameservers at the registrar.
   Then turn on SSL/TLS → Edge Certificates → **Always Use HTTPS**, set minimum TLS to 1.2, and enable **HSTS** (max-age 12 months).
2. **Tunnel:**
   - Zero Trust → Networks → Tunnels → *Create* (Cloudflared) → name `carinterior-server`.
   - Choose Windows, and run the shown `cloudflared.exe service install <token>` in an admin PowerShell. The token is a secret; don't paste it anywhere else.
   - Public hostnames:
     - `api.carinterior.pk` → **HTTP** `127.0.0.1:5077`
     - `panel.carinterior.pk` → **HTTP** `127.0.0.1:5077`
   - Check from your phone: `https://api.carinterior.pk/api/v1/health` → `{"status":"ok"}`, and `https://panel.carinterior.pk/` opens the panel.
3. **Storefront on Cloudflare Pages:**
   ```powershell
   .\scripts\deploy\build-storefront.ps1 -ApiBaseUrl https://api.carinterior.pk/api/v1 -TurnstileSiteKey <SITE key>
   ```
   Upload `out\storefront` in Pages → *Create* → **Direct upload**, then add the custom domains `carinterior.pk` and `www.carinterior.pk`.
   **Never** point Pages at the repository root: that would publish the backend source and notes.
4. **Turnstile:** Turnstile → *Add site* → domain `carinterior.pk`, mode *Managed*. Put the **site** key in the command above and the
   **secret** key in `appsettings.Production.json` (§5).
5. **Rate limiting** (Security → WAF → Rate limiting rules; the free plan allows 1 rule):
   URI path starts with `/api/v1/auth/` → 10 requests / 1 minute per IP → Block 10 minutes. The API also limits per account and per IP.
6. Optional: Security → Bots → *Bot Fight Mode* on.

## 8. Backups off-site (encrypted)

1. Download the rclone Windows zip from `https://rclone.org/downloads/` and unzip `rclone.exe` to `C:\CarInterior\tools\rclone.exe`.
   Don't use winget here: it installs per user, and the backup task runs as SYSTEM.
2. Run `C:\CarInterior\tools\rclone.exe config --config C:\CarInterior\config\rclone.conf`:
   - Remote `b2`: type *b2*, using a B2 application key restricted to one bucket.
   - Remote `b2crypt`: type *crypt*, remote `b2:carinterior-backups`, password = a long random passphrase **saved in the password manager**.
     Without it, backups can't be restored.
3. Create `C:\CarInterior\config\backup.json`:
   ```json
   { "RcloneRemote": "b2crypt:", "RcloneExe": "C:\\CarInterior\\tools\\rclone.exe", "RcloneConfig": "C:\\CarInterior\\config\\rclone.conf" }
   ```
   (`C:\CarInterior\config` is readable only by Administrators and SYSTEM.)
4. Run `Start-ScheduledTask 'CarInterior nightly backup'` and read `C:\CarInterior\logs\backup.log`. You should see
   **"Backup OK"** and **"Off-site copy OK"**.
5. Run `Start-ScheduledTask 'CarInterior restore test'`. You should see **"RESTORE TEST OK"** in the same log.
6. Also keep an encrypted copy of `C:\CarInterior\app\appsettings.Production.json` in the password manager (as an attachment).

## 9. Uptime monitor

UptimeRobot (free) → *Keyword* monitor on `https://api.carinterior.pk/health`, keyword **Healthy**, every 5 min,
alert after 3 failures to your email + the UptimeRobot mobile app (or Telegram). Also add a monitor for `https://carinterior.pk/`.

## 10. WhatsApp templates (Meta → WhatsApp Manager → Message templates, category **Utility**, language **English**)

The parameters must be in exactly this order (the API sends them that way):

| Template name | Body text (example) |
|---|---|
| `new_order_seller` | New CarInterior.pk order {{1}}: {{2}}. Collect {{3}} on delivery. Customer: {{4}}, {{5}}. Address: {{6}}. Please call the customer to confirm, then update the order in your panel. |
| `new_order_owner` | New order {{1}}: {{2}} COD. Shops: {{3}}. City: {{4}}. |
| `owner_attention` | Action needed on CarInterior.pk: {{1}} |
| `daily_interest_seller` | Your CarInterior.pk products today ({{1}}, approximate): {{2}} views, {{3}} added to cart, {{4}} orders. |

If a template is missing or rejected, the API falls back to email and, failing that, shows the message under **Alerts → Needs action**.

## 11. Drills (QA + owner do these before go-live)

| Drill | Pass when |
|---|---|
| **Reboot:** `Restart-Computer` | Within 5 min of login screen: `Get-Service CarInteriorApi,cloudflared,postgresql-x64-17` all *Running*; `https://api.carinterior.pk/api/v1/health` OK from a phone |
| **Power cut:** pull the UPS input for 2 min, then the server plug (with UPS off) once | Server boots by itself on power return; same checks as above; no data lost (place a test order before, find it after) |
| **Internet down:** unplug the WAN | Storefront still loads; checkout shows "Order NOT confirmed" + email hand-off; UptimeRobot alerts within ~15 min |
| **Backup restore:** restore test task | "RESTORE TEST OK" in `backup.log` |
| **Update + rollback:** deploy the same package again with `update-service.ps1` | "Update OK; API healthy." in `logs\deploy.log` |
| **COD order end to end** | Order on carinterior.pk → shop gets WhatsApp → shop confirms/dispatches/delivers in panel → you see it in Orders |

## 12. Day-to-day

| Task | How |
|---|---|
| Deploy a new version | Build a package (§3), then on the server `.\deploy\update-service.ps1`: it takes a backup, keeps the old app, migrates, health-checks and rolls back automatically if unhealthy |
| Change prices / products | Edit `data/products.json`, rebuild + upload the storefront (§7.3), copy the JSON to `C:\CarInterior\data\`, press **Sync catalog** in the panel |
| Logs | `C:\CarInterior\logs\carinterior-*.log` (14 days), `backup.log`, `deploy.log` |
| A shop can't log in | Panel → Sellers → **New link** (re-invite) or **Enable** |
| Lost authenticator | Sign in with a recovery code. No codes left → on the server (as admin): `& 'C:\CarInterior\app\CarInterior.Api.exe' reset-2fa you@example.com`, then sign in with your password and scan a new QR code (2FA is required again at once) |
| Rotate the DB password | `.\deploy\setup-database.ps1 -RotatePasswords` |
| API down | `Get-Service CarInteriorApi`; `Get-Content C:\CarInterior\logs\carinterior-<today>.log -Tail 50`; `Restart-Service CarInteriorApi` |
