// Builds the PUBLIC storefront folder (out/storefront) on any OS. Same rules as build-storefront.ps1, which stays
// for Windows use; keep the two in step. Cloudflare's Git build runs this one (see wrangler.jsonc).
//   node scripts/deploy/build-storefront.mjs --no-api
//   node scripts/deploy/build-storefront.mjs --api-base-url https://api.carinterior.pk/api/v1 --turnstile-site-key 0x4AAAA...
// Only site files are copied: never src/, tests/, docs, data/, ops/ or scripts.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const out = path.join(repo, 'out', 'storefront');

const argv = process.argv.slice(2);
const flag = (name) => argv.includes(name);
const value = (name) => { const i = argv.indexOf(name); return i >= 0 ? argv[i + 1] : undefined; };
const fail = (msg) => { console.error('build-storefront: ' + msg); process.exit(1); };

const noApi = flag('--no-api');
let apiBaseUrl = value('--api-base-url');
const turnstileSiteKey = value('--turnstile-site-key') || '';
if (noApi && apiBaseUrl !== undefined) fail('Use either --no-api or --api-base-url, not both.');
if (!noApi && apiBaseUrl === undefined) fail('Say --no-api (no backend yet) or --api-base-url https://api.carinterior.pk/api/v1');
if (noApi) apiBaseUrl = '';
else if (!/^https:\/\/[a-z0-9.-]+\/api\/v1$/.test(apiBaseUrl)) fail('--api-base-url must look like https://api.carinterior.pk/api/v1');
if (turnstileSiteKey && !/^[0-9A-Za-z_-]{10,100}$/.test(turnstileSiteKey)) fail('--turnstile-site-key looks wrong (use the SITE key, never the secret).');

// Exactly the public site. Never data/ (sellers.json holds shop details), fitment/ or partners/ (old URLs), or .htaccess.
const dirs = ['assets', 'css', 'js', 'images', 'images-opt', 'p', 'categories', 'cars', 'shops', 'policies', 'about', 'guides', '.well-known'];
const files = ['index.html', '404.html', 'sitemap.xml', 'sitemap-images.xml', 'google-merchant-feed.xml', 'robots.txt', 'llms.txt', '_headers', 'favicon.ico', 'site.webmanifest'];
const required = ['index.html', '404.html', 'js', 'css', 'p', 'categories', 'cars', 'shops', 'policies', 'sitemap.xml', 'sitemap-images.xml', 'robots.txt', '_headers'];
const exists = (name) => fs.existsSync(path.join(repo, name));
const missing = [...dirs, ...files].filter((n) => !exists(n));
const fatal = missing.filter((n) => required.includes(n));
if (fatal.length) fail(`Missing from the repo: ${fatal.join(', ')}. Run python scripts/build-seo-pages.py first.`);

fs.rmSync(out, { recursive: true, force: true });
fs.mkdirSync(out, { recursive: true });
for (const d of dirs) if (exists(d)) fs.cpSync(path.join(repo, d), path.join(out, d), { recursive: true });
for (const f of files) if (exists(f)) fs.copyFileSync(path.join(repo, f), path.join(out, f));
const skipped = missing.filter((n) => !required.includes(n));
if (skipped.length) console.warn(`Not in the repo, so not deployed: ${skipped.join(', ')}.`);

const cfgPath = path.join(out, 'js', 'config.js');
let cfg = fs.readFileSync(cfgPath, 'utf8');
if (!/apiBaseUrl:\s*"[^"]*"/.test(cfg)) fail(`No apiBaseUrl setting in ${cfgPath}`);
cfg = cfg.replace(/apiBaseUrl:\s*"[^"]*"/, () => `apiBaseUrl: "${apiBaseUrl}"`);
cfg = cfg.replace(/turnstileSiteKey:\s*"[^"]*"/, () => `turnstileSiteKey: "${turnstileSiteKey}"`);
fs.writeFileSync(cfgPath, cfg, 'utf8');
// With no backend, customers order on WhatsApp, so the business number must be set.
if (noApi && !/whatsappE164:\s*"92\d{10}"/.test(cfg)) fail('--no-api needs whatsappE164 (92XXXXXXXXXX) in js/config.js for WhatsApp orders.');

const all = [];
(function walk(dir) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) walk(p); else all.push(p);
  }
})(out);

const leakExt = new Set(['.cs', '.csproj', '.ps1', '.gs', '.md', '.slnx', '.mjs', '.py', '.sql', '.env']);
const leaks = all.filter((p) => leakExt.has(path.extname(p).toLowerCase()) || path.basename(p).toLowerCase().startsWith('appsettings'));
if (leaks.length) fail(`Non-site files in the storefront output: ${leaks.join(', ')}`);

// Cloudflare refuses any single file over 25 MB.
const big = all.filter((p) => fs.statSync(p).size > 25 * 1024 * 1024);
if (big.length) fail(`Files over 25 MB: ${big.join(', ')}`);

// data/ is not deployed, so nothing may read it at runtime; old URLs must not be linked.
const dataRead = /(?<![\w.-])\/data\/|["']data\//;
const oldLink = /\/(fitment|partners)\/|\/categories\/[a-z0-9-]+-pakistan\//;
const badData = [], badOld = [];
for (const p of all) {
  if (!/\.(html|js|xml)$/i.test(p)) continue;
  const text = fs.readFileSync(p, 'utf8');
  if (dataRead.test(text)) badData.push(p);
  if (oldLink.test(text)) badOld.push(p);
}
if (badData.length) fail(`These files read /data/, which is not deployed: ${badData.join(', ')}`);
if (badOld.length) fail(`Old URLs still linked in ${badOld.length} file(s), e.g. ${badOld[0]}. Re-run python scripts/build-seo-pages.py.`);

if (!noApi && !turnstileSiteKey) console.warn('No Turnstile site key: bot protection on checkout is off until you set one.');
console.log(`Storefront ready: ${out} (${all.length} files, ${noApi ? 'no backend: WhatsApp orders' : 'apiBaseUrl=' + apiBaseUrl})`);
