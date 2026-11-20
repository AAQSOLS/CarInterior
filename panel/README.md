# CarInterior.pk panel (owner + seller)

Vite + React + TypeScript + TanStack Query + React Router (hash routing). It talks only to the same-origin API
(`/api/v1/...`) with an HttpOnly session cookie and an `X-CSRF-TOKEN` header. No tokens are kept in localStorage.

## Build (needs npm access)

The office network blocks `registry.npmjs.org`, so build on the Windows server or any machine with normal internet:

```powershell
cd panel
npm install
npm run build
```

- `npm run build` type-checks (`tsc --noEmit`) and writes the site to `../src/CarInterior.Api/wwwroot/panel/`,
  replacing the placeholder page.
- The API serves it at `/panel/` with a strict CSP (`script-src 'self'`), so nothing may be inlined. `vite.config.ts` already
  turns off the inline module-preload polyfill.
- Commit `package-lock.json` after the first `npm install`, and use `npm ci` from then on.

## Develop

Start the API on `http://127.0.0.1:5077` (Development), then:

```powershell
npm run dev   # http://localhost:5173/panel/  (proxies /api to :5077)
```

## Screens

| Who | Screens |
|---|---|
| Owner (2FA required) | Dashboard · Orders (filters, CSV for courier) · Order detail (status, history, notifications) · Sellers (contacts, pause, invite users, disable) · Applications (approve/reject) · Alerts (retry / mark handled) · Interest · Products (sync catalog) |
| Seller | My orders (new first) · Order detail (call/WhatsApp customer, confirm → dispatch → delivered, cancel/return with reason) · My interest |
| Everyone | Sign in (code / recovery code) · Set password from invite link · 2FA setup (owner) · Account (change password) |

## First owner login

On the server: `CarInterior.Api.exe create-owner you@example.com` prints a one-time link. Open it, set a password,
sign in, and scan the QR code with an authenticator app. Keep the 8 recovery codes offline.
