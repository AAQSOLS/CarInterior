// Storefront delivery-fee checks (owner decision 5), without a browser: node scripts/test-storefront.js
// The API (OrderService.DeliveryFeeFor, tests/CarInterior.Tests/BeP2/DeliveryFeeRuleTests.cs), index.html and
// scripts/build-seo-pages.py each apply the rule. If the storefront's copy drifts, the API answers price_changed to
// every affected cart, so this runs index.html's own functions on the same cases as the API tests.
const fs = require("fs");
const path = require("path");
const vm = require("vm");

const ROOT = path.join(__dirname, "..");
const html = fs.readFileSync(path.join(ROOT, "index.html"), "utf8");
const configJs = fs.readFileSync(path.join(ROOT, "js", "config.js"), "utf8");

let passes = 0, failures = 0;
function check(name, ok, detail) {
  if (ok) passes++; else failures++;
  console.log(`${ok ? "PASS" : "FAIL"}  ${name}${!ok && detail !== undefined ? "\n      " + detail : ""}`);
}

// The page's main script, and one function from it by name (brace matching; these functions have no braces in strings).
const mainScript = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(m => m[1]).find(s => s.includes("function cartTotals("));
function extract(name) {
  const start = mainScript.indexOf(`function ${name}(`);
  if (start < 0) throw new Error(`index.html has no function ${name}()`);
  let i = mainScript.indexOf("{", mainScript.indexOf(")", start)), depth = 0;
  for (; i < mainScript.length; i++) {
    if (mainScript[i] === "{") depth++;
    else if (mainScript[i] === "}" && --depth === 0) break;
  }
  return mainScript.slice(start, i + 1);
}

const cfgContext = { window: {} };
vm.runInNewContext(configJs, cfgContext);
const cfg = cfgContext.window.CarInteriorConfig;
const ctx = vm.createContext({ cart: [], storeSettings: {} });
vm.runInContext(["numberOr", "cartGroups", "deliveryFeeFor", "cartTotals", "formatRs", "deliveryRuleText"].map(extract).join("\n"), ctx);
// The same settings the page builds from js/config.js (storeSettings in index.html).
ctx.storeSettings = { codDeliveryFee: ctx.numberOr(cfg.codDeliveryFee, 250), freeDeliveryFromPerSeller: ctx.numberOr(cfg.freeDeliveryFromPerSeller, 3000) };
check("js/config.js: Rs 250 per shop, free from Rs 3,000 (decision 5)",
  ctx.storeSettings.codDeliveryFee === 250 && ctx.storeSettings.freeDeliveryFromPerSeller === 3000, JSON.stringify(ctx.storeSettings));

const line = (sku, price, qty, seller_id) => ({ sku, name: sku, price, qty, seller_id, seller: seller_id, seller_city: "" });
const totals = items => ctx.cartTotals(items);
for (const [price, fee] of [[650, 250], [2999, 250], [3000, 0], [3001, 0], [18000, 0]]) {
  const t = totals([line("a", price, 1, "S1")]);
  check(`one shop, Rs ${price} -> delivery ${fee}`, t.delivery === fee && t.total === price + fee, JSON.stringify(t));
}
check("quantity counts: 2 x 1,600 -> free", totals([line("a", 1600, 2, "S1")]).delivery === 0);
check("two lines of one shop: 1,600 + 1,399 -> 250", totals([line("a", 1600, 1, "S1"), line("b", 1399, 1, "S1")]).delivery === 250);
const two = totals([line("a", 4500, 1, "S1"), line("b", 900, 1, "S2")]);
check("two shops: 4,500 (free) + 900 (250) -> delivery 250, total 5,650",
  two.delivery === 250 && two.total === 5650 && two.groups.map(g => g.delivery).join() === "0,250", JSON.stringify(two.groups));
check("threshold 0 means never free (as the API)", ctx.deliveryFeeFor(18000, { codDeliveryFee: 250, freeDeliveryFromPerSeller: 0 }) === 250);
check("fee 0 means always free", ctx.deliveryFeeFor(100, { codDeliveryFee: 0, freeDeliveryFromPerSeller: 3000 }) === 0);
check("numberOr keeps 0 and falls back on a missing value",
  ctx.numberOr(0, 3000) === 0 && ctx.numberOr(undefined, 3000) === 3000 && ctx.numberOr("", 3000) === 3000);

// The 409 handler: an API that leaves out free_delivery_from_per_seller has no free-delivery rule (never free).
check("price_changed without free_delivery_from_per_seller falls back to 0 (never free)",
  /freeDeliveryFromPerSeller\s*=\s*numberOr\(data\.free_delivery_from_per_seller,\s*0\)/.test(mainScript));

// The pre-rendered cards (scripts/build-seo-pages.py) must show the same delivery note as the page's own rule.
const catalog = JSON.parse(/window\.CI_CATALOG = (\{[\s\S]*?\});<\/script>/.exec(html)[1].replace(/<\\\//g, "</"));
const byUrl = new Map(catalog.products.map(p => [p.url, p]));
const cards = /<!-- CARDS:START[^>]*-->([\s\S]*?)<!-- CARDS:END -->/.exec(html)[1].split('<div class="product-card">').slice(1);
const wrong = [];
for (const card of cards) {
  const p = byUrl.get((/<a href="([^"]+)"/.exec(card) || [])[1]);
  const note = (/class="price-note-online">([^<]*)</.exec(card) || [])[1];
  const fee = p ? ctx.deliveryFeeFor(p.price) : -1;
  const expected = fee === 0 ? "Free delivery" : `+ ${ctx.formatRs(fee)} COD delivery`;
  if (!p || note !== expected) wrong.push(`${p ? p.sku : "unknown card"}: "${note}" (expected "${expected}")`);
}
check(`pre-rendered cards: ${cards.length} cards for ${catalog.products.length} products, delivery notes match the rule`,
  cards.length === catalog.products.length && wrong.length === 0, wrong.join("; "));

// Stock counting (owner panel): purchase rates and supplier names live only in the backend database. They must never be in
// data/ (it is in git and in the API image) or in anything the site publishes. See StockService and StockLeakGuardTests.
const costKey = /^(cost|cost_price|unit_cost|purchase_rate|purchase_price|supplier|supplier_name|stock_value|margin)$/i;
const badKeys = new Set();
for (const f of fs.readdirSync(path.join(ROOT, "data")).filter(n => n.endsWith(".json"))) {
  (function walk(v) {
    if (Array.isArray(v)) v.forEach(walk);
    else if (v && typeof v === "object") {
      for (const [k, x] of Object.entries(v)) {
        if (costKey.test(k)) badKeys.add(`${f}: "${k}"`);
        walk(x);
      }
    }
  })(JSON.parse(fs.readFileSync(path.join(ROOT, "data", f), "utf8").replace(/^\uFEFF/, "")));
}
check("data/*.json: no cost, purchase rate or supplier fields (stock data stays in the database)",
  badKeys.size === 0, [...badKeys].slice(0, 5).join("; "));

const costText = /unit_cost|purchase_rate|purchase_price|cost_price|cost_of_goods|stock_value|supplier_name/i;
const leaky = [];
const scan = p => {
  if (!fs.existsSync(p)) return;
  if (fs.statSync(p).isDirectory()) { for (const n of fs.readdirSync(p)) scan(path.join(p, n)); return; }
  if (/\.(html|js|xml|json|txt)$/i.test(p) && costText.test(fs.readFileSync(p, "utf8"))) leaky.push(path.relative(ROOT, p));
};
for (const n of ["index.html", "404.html", "google-merchant-feed.xml", "sitemap.xml", "llms.txt", "js", "p", "categories", "cars", "shops", "guides", "about", "policies"])
  scan(path.join(ROOT, n));
check("published pages and the product feed: no cost or supplier fields", leaky.length === 0, leaky.slice(0, 5).join("; "));

console.log(`\n${passes} passed, ${failures} failed`);
process.exit(failures ? 1 : 0);
