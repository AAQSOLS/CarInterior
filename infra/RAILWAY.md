# Backend on Railway (API + owner panel + PostgreSQL)

Since 22 Dec 2026 the backend runs in the Railway project `carinterior` (workspace of the owner's Railway account).
It serves the owner panel only. The storefront is still built and served by Vercel, and website orders still go to the
order-email worker at `api.carinterior.pk`; nothing on the website calls this backend yet.

## What is there

| Thing | Value |
|---|---|
| Service `Postgres` | Railway's PostgreSQL template, with its own volume |
| Service `api` | Built from `infra/Dockerfile.api`; serves `/api/v1/*` and the panel at `/panel/` |
| Volume `api-data` | Mounted on `api` at `/var/lib/carinterior` (login keys and log files) |
| Address | The Railway domain of the `api` service (`railway domain list --service api`) |

## Service settings (set on the service, not in a file)

Railway's `railway.toml` / `railway.json` (Config as Code) is deprecated and stops working on 1 Jan 2027, so these are
service settings (dashboard: service, Settings; or the `update-service` tool):

- Dockerfile path: `infra/Dockerfile.api`
- Pre-deploy command (runs once per deploy, before the new version starts):
  `/bin/sh -c 'dotnet CarInterior.Api.dll migrate && (dotnet CarInterior.Api.dll import-catalog || true)'`
  It applies database migrations and syncs the catalogue from `data/`. A failed migration stops the deploy.
- Start command:
  `/bin/sh -c 'if [ -n "$BOOTSTRAP_OWNER_EMAIL" ]; then dotnet CarInterior.Api.dll create-owner "$BOOTSTRAP_OWNER_EMAIL" || true; fi; exec dotnet CarInterior.Api.dll'`
  (`infra/entrypoint.sh` is not used here: it waits for a Docker Compose host called `db`, which does not exist on Railway.)
- Health check: `/api/v1/health`, timeout 180 s
- Restart policy: on failure, 5 retries
- Serverless (app sleeping): on. The API sleeps when nobody uses it and wakes on the next request, which keeps the
  cost low. Only the API start runs on wake-up, so it is quick.

## Variables on `api` (names only; never put values in the repo)

- `ConnectionStrings__Default`: built from the Postgres service's reference variables (`${{Postgres.PGHOST}}` and so on)
- `PORT=8080` (the image listens on 8080)
- `Auth__KeysDirectory=/var/lib/carinterior/keys`, `CarInterior__LogDirectory=/var/lib/carinterior/logs` (on the volume)
- `Auth__PanelUrl`, `Notifications__PanelUrl`: `https://${{RAILWAY_PUBLIC_DOMAIN}}/panel/`
- `Notifications__WorkerEnabled=false` (no WhatsApp or email sender is configured here)
- `Auth__RememberSignIn=true` and `Auth__SessionHours=720`: the owner stays signed in on a browser for 30 days, renewed on
  each visit (owner's wish, 26 Dec 2026). Sign out in the panel ends it; a password or 2FA change ends it everywhere.
- `RateList__Hosts__0`: the customers' host name for the rate list (for example `rates.carinterior.pk`). On that host the
  front page is the rate list; on every other host it leads to the panel. Add the same name as a custom domain of the service.
- `RateList__PublicUrl`: the full address customers are given (for example `https://rates.carinterior.pk/`). The owner's Stock
  page shows and copies it. Optional: `RateList__Brand`, `RateList__OrderUrl`, `RateList__OrderText` change the heading and the button.
- `Network__TrustedProxies__0..4`: Railway's internal ranges, so the API believes `X-Forwarded-Proto: https` from
  Railway's edge. Without them the panel's Secure-only cookies and antiforgery refuse every write.

On Windows, set path-like values from PowerShell, or from Git Bash with `MSYS_NO_PATHCONV=1`: Git Bash rewrites
`/var/lib/...` into `C:/Program Files/Git/var/lib/...`.

## Deploy

From the repo root, on the commit you want live:

```
railway up --service api --detach -m "what changed"
railway deployment list --service api --json
```

`.railwayignore` keeps the upload to `src/`, `panel/`, `data/`, `infra/` and the solution file. Every start applies
pending database migrations and syncs the catalogue from `data/products.json`, so a catalogue change reaches the
backend by redeploying.

## Owner login (first time, or a new one-time link)

1. Set the variable `BOOTSTRAP_OWNER_EMAIL` on the `api` service to the owner's email. Railway restarts the service.
2. Read the service log: it prints "Owner account ready" and a one-time link (valid 3 days).
3. Delete the variable again, so later restarts do not print new links.
4. The owner opens the link, sets a password, then sets up the 2FA code.

`railway ssh` would also work, but it needs an SSH key registered on the Railway account.
