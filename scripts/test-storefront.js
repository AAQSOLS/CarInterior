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

// CAR PICKS (owner, 25 Dec 2026: the KTM kit is listed for every car). A visitor picks a car with the car buttons,
// the "Shop By Car" list or a ?car= link; all three set selectedCar to a word such as "Corolla". A kit sold per bulb
// socket ("fits_by_socket" in data/products.json, fit "socket" in the catalogue) must then be in the list, with a
// card note that names its sockets. The first version of this change sat in the make / model finder, whose form
// has not been in the page since 30 Nov 2026, and its checks passed although no visitor could ever see it. So
// these checks take the picks from the page's own markup, start from the page's own state, and go in through the
// page's own entry points (quickFilterCar, the list's change listener, applyDeepLinkParams) on a small stand-in for
// the page. No check asks for a kit to be on sale: taking one off sale must not stop the build.
const markup = html.replace(/<script\b[\s\S]*?<\/script>/g, "");
const buttonPicks = [...markup.matchAll(/onclick="quickFilterCar\('([^']+)'\)"/g)].map(m => m[1]);
const listPicks = [...((/<select[^>]*id="carModelFilter"[\s\S]*?<\/select>/.exec(markup) || [""])[0]).matchAll(/<option value="([^"]+)"/g)].map(m => m[1]);
const picks = [...new Set([...buttonPicks, ...listPicks])];
const pillCalls = [...markup.matchAll(/<button class="car-pill-btn" onclick="([^"]*)"/g)].map(m => m[1]);
check(`car picks in the page: ${buttonPicks.length} car buttons and ${listPicks.length} choices in the Shop By Car list, and every car button calls quickFilterCar`,
  buttonPicks.length > 0 && listPicks.length > 0 && pillCalls.length > 0 && pillCalls.every(c => /^quickFilterCar\('[^']+'\)$/.test(c)),
  `${picks.join(", ")}; buttons: ${pillCalls.join(" | ")}`);

const FITS = ["listed", "universal", "socket", "other"]; // FIT_CLASSES in scripts/build-seo-pages.py: keep both the same
const cars = catalog.cars || [];
check(`catalogue: ${cars.length} cars, and every product has a known fit (${FITS.join(", ")})`,
  cars.length > 0 && catalog.products.every(p => FITS.includes(p.fit)),
  catalog.products.filter(p => !FITS.includes(p.fit)).map(p => `${p.sku}: ${p.fit}`).join("; "));
const perSocket = catalog.products.filter(p => p.fit === "socket");
const sourceProducts = JSON.parse(fs.readFileSync(path.join(ROOT, "data", "products.json"), "utf8").replace(/^\uFEFF/, ""));
const marked = sourceProducts.filter(p => p.status === "active" && p.fits_by_socket === true).map(p => p.sku).sort();
check(`fit "socket" in the catalogue = the active products marked fits_by_socket in data/products.json (${marked.length})`,
  perSocket.map(p => p.sku).sort().join() === marked.join(), `catalogue: ${perSocket.map(p => p.sku)}; data: ${marked}`);
const socketsOf = p => String(p.socket || "").split("/").map(s => s.trim()).filter(Boolean);
// The card sentence of a kit sold per socket. Typed here on purpose, as the expected words: cardFitNote() in
// index.html and card_fit_note() in scripts/build-seo-pages.py must say the same. Change all three together.
const noteFor = p => { const s = socketsOf(p); return `Sold in ${s.slice(0, -1).join(", ")} or ${s[s.length - 1]} only: check your bulb socket`; };
check("a kit sold per socket is sold in two or more different sockets (one socket must never be shown for every car)",
  perSocket.every(p => new Set(socketsOf(p).map(s => s.toLowerCase())).size >= 2), perSocket.map(p => `${p.sku}: ${p.socket}`).join("; "));

// The stand-in. Only the element ids the markup really has (any other id gives null, as in a browser); the page's
// own starting state, word for word from its script; then the page's own functions.
const markupIds = new Set([...markup.matchAll(/\sid="([^"]+)"/g)].map(m => m[1]));
const elements = {};
const el = id => markupIds.has(id) ? (elements[id] = elements[id] || { id, innerHTML: "", textContent: "", hidden: false, value: "", listeners: {},
  addEventListener(type, fn) { (this.listeners[type] = this.listeners[type] || []).push(fn); }, scrollIntoView() {}, focus() {} }) : null;
const pageWindow = { CI_CATALOG: catalog, location: { search: "" } };
const page = vm.createContext({ window: pageWindow, document: { getElementById: el }, storeSettings: ctx.storeSettings, URLSearchParams,
  localStorage: { getItem() { return null; }, setItem() {}, removeItem() {} } });
const declared = name => {
  const m = new RegExp(`^[ \\t]*(?:let|var|const) ${name} = [^\\n]*;`, "m").exec(mainScript);
  if (!m) throw new Error(`index.html: no one-line declaration of ${name}`);
  return m[0];
};
vm.runInContext(["initialProducts", "sellers", "products", "CATALOG_CAP", "catalogExpanded", "currentCategory", "searchQuery", "selectedCar",
  "selectedSeller", "selectedPrice", "selectedSockets", "currentSort", "finderCars", "finderCar"].map(declared).join("\n"), page);
// shownForFinderCar and finderStatusText belong to the make / model finder, which no visitor reaches: they are loaded
// only when the page still has them, so removing that code one day does not stop the build.
const finderOnly = ["shownForFinderCar", "finderStatusText"].filter(name => mainScript.includes(`function ${name}(`));
vm.runInContext(["esc", "numberOr", "deliveryFeeFor", "formatRs", "imgVariant", "imgFallback", "photoAlt", "sellerById", "pickIsKnownCar",
  "shownForPickedCar", "socketList", "cardFitNote", "listedForFinderCar", "setFinderCar", "updateFinderStatus", "cardHtml",
  "renderProducts", "quickFilterCar", "applyDeepLinkParams", ...finderOnly].map(extract).join("\n"), page);
const START_STATE = JSON.parse(vm.runInContext("JSON.stringify({ selectedCar, currentCategory, currentSort, searchQuery, selectedSeller, selectedPrice, selectedSockets, finderCar, catalogExpanded })", page));
const CAP = vm.runInContext("CATALOG_CAP", page);
const setState = state => vm.runInContext(Object.entries(state).map(([k, v]) => `${k} = ${JSON.stringify(v)};`).join(" "), page);
const decode = s => s.replace(/&(amp|lt|gt|quot|#39|#x27);/g, (m, e) => ({ amp: "&", lt: "<", gt: ">", quot: '"', "#39": "'", "#x27": "'" }[e]));
const noteIn = card => decode((/class="card-fitment"><span>([^<]*)</.exec(card) || [])[1] || "");
const shownNow = () => ({ counter: Number(el("productsCount").textContent),
  cards: el("productGrid").innerHTML.split('<div class="product-card">').slice(1)
    .map(card => ({ p: byUrl.get((/<a href="([^"]+)"/.exec(card) || [])[1]), note: noteIn(card) })) });
const render = state => { setState(Object.assign({}, START_STATE, state)); vm.runInContext("renderProducts()", page); return shownNow(); };
const cardFitNote = vm.runInContext("cardFitNote", page), shownFor = vm.runInContext("shownForPickedCar", page);
const bootAt = mainScript.search(/^ {4}render(?:Featured|Products)\(\);/m);
check("the page starts with no car picked, and the car-pick rule is declared before the page's first render",
  START_STATE.selectedCar === "" && START_STATE.finderCar === null && START_STATE.catalogExpanded === false && bootAt > 0 &&
  ["const finderCars", "function pickIsKnownCar(", "function shownForPickedCar(", "function cardFitNote("].every(s => { const i = mainScript.indexOf(s); return i >= 0 && i < bootAt; }),
  JSON.stringify(START_STATE));

// 1. No car picked: the first view shows the first cards, "Show all" shows every product once.
const firstView = render({}), open = render({ catalogExpanded: true });
check(`no car picked: the first view shows ${Math.min(CAP, catalog.products.length)} cards, and all ${catalog.products.length} products once after "Show all"`,
  firstView.cards.length === Math.min(CAP, catalog.products.length) && firstView.counter === catalog.products.length &&
  open.cards.length === catalog.products.length && new Set(open.cards.map(c => c.p && c.p.id)).size === catalog.products.length && open.cards.every(c => c.p));
// 2. The pre-rendered cards (scripts/build-seo-pages.py, card_fit_note) say the same as the page's own cardFitNote.
const noteWrong = [];
for (const card of cards) {
  const p = byUrl.get((/<a href="([^"]+)"/.exec(card) || [])[1]);
  if (!p || noteIn(card) !== cardFitNote(p)) noteWrong.push(`${p ? p.sku : "unknown card"}: "${noteIn(card)}"`);
}
check("pre-rendered cards: the fit note of every card is what the page's cardFitNote gives", noteWrong.length === 0, noteWrong.slice(0, 3).join("; "));
check("a kit sold per socket names every one of its sockets on its card, and is never called universal",
  perSocket.every(p => cardFitNote(p) === noteFor(p) && !/universal/i.test(cardFitNote(p)) && open.cards.some(c => c.p === p && c.note === noteFor(p))),
  perSocket.map(p => `${p.sku}: "${cardFitNote(p)}"`).join("; "));

// 3. Every pick in the markup, in every sort, with and without a category, a socket chip and a price range. The
//    list must be exactly: the products whose fitment note has the picked word (the rule before this change), plus
//    the kits sold per socket when the pick is one of the site's car models. Each product once.
const named = (p, pick) => p.cars.toLowerCase().includes(pick.toLowerCase());
const isCarPick = pick => cars.some(c => `${c.make} ${c.model}`.toLowerCase().includes(pick.toLowerCase()));
const inPrice = (p, r) => r === "all" || (r === "under1500" ? p.price < 1500 : r === "1500to5000" ? p.price >= 1500 && p.price <= 5000 : p.price > 5000);
const hasWord = (p, q) => q === "" || [p.name, p.brand, p.category.replace("_", " "), p.socket, p.cars, ...(p.specs || [])].some(t => t.toLowerCase().includes(q));
// In catalogue order, which is also the order of "Featured First": a picked car does not reorder the list.
const expected = (pick, s) => catalog.products.filter(p => (s.currentCategory === "all" || p.category === s.currentCategory) &&
  (s.selectedSockets.length === 0 || s.selectedSockets.some(x => p.socket.toUpperCase().includes(x.toUpperCase()))) && inPrice(p, s.selectedPrice) &&
  hasWord(p, s.searchQuery) && (s.selectedSeller === "" || p.seller_id === s.selectedSeller || p.seller === s.selectedSeller) &&
  (named(p, pick) || (p.fit === "socket" && isCarPick(pick)))).map(p => p.id);
const sameList = (ids, want, s) => s.currentSort === "featured" ? ids.join() === want.join() : [...ids].sort().join() === [...want].sort().join();
const carPicks = picks.filter(isCarPick), otherPicks = picks.filter(pick => !isCarPick(pick));
const filterStates = [];
for (const currentSort of ["featured", "priceLow", "priceHigh", "nameAsc"]) for (const currentCategory of ["all", ...new Set(perSocket.map(p => p.category))])
  for (const selectedSockets of [[], ["H4"], ["T10"]]) for (const selectedPrice of ["all", "above5000", "under1500"])
    filterStates.push({ currentSort, currentCategory, selectedSockets, selectedPrice });
for (const searchQuery of ["led", "bluetooth", "cover"]) filterStates.push({ searchQuery });
for (const selectedSeller of [...new Set(catalog.products.map(p => p.seller_id))].slice(0, 3)) filterStates.push({ selectedSeller });
const pickProblems = [];
for (const pick of picks) for (const filters of filterStates) {
  const s = Object.assign({}, START_STATE, filters, { selectedCar: pick });
  const shown = render(s), ids = shown.cards.map(c => c.p && c.p.id);
  const where = `${pick} / ${JSON.stringify(filters)}`;
  if (ids.includes(undefined) || new Set(ids).size !== ids.length || shown.counter !== ids.length) pickProblems.push(`${where}: counter ${shown.counter}, cards ${ids.length}`);
  else if (!sameList(ids, expected(pick, s), s)) pickProblems.push(`${where}: shown ${ids.join()}`);
  for (const c of shown.cards) if (c.p && c.p.fit === "socket" && c.note !== noteFor(c.p)) pickProblems.push(`${where}: ${c.p.sku} note "${c.note}"`);
}
check(`car picks: for each of the ${carPicks.length} car choices (${carPicks.join(", ")}) the list is the products that name the car plus the kits sold per socket, in the catalogue's order, with every sort and filter (${picks.length * filterStates.length} lists)`,
  carPicks.length > 0 && pickProblems.length === 0, pickProblems.slice(0, 5).join("; "));
// A choice that is not one of the site's car models never gets a kit sold per socket. Today only the Motorcycles
// choice is like that. A new choice outside data/car-models.json would lose the kit without any other check
// failing, so it must be named here on purpose.
const NOT_CARS = ["Bike"];
check(`car picks: every choice is one of the site's car models, except ${NOT_CARS.join(", ")}`,
  otherPicks.every(pick => NOT_CARS.includes(pick)),
  `add the car to data/car-models.json, or name the choice in NOT_CARS in this file: ${otherPicks.filter(pick => !NOT_CARS.includes(pick)).join(", ")}`);
check("car picks: a ?car= word that is one of the site's cars gets the kit, also inside a longer word; an unknown word does not",
  perSocket.every(p => cars.every(c => shownFor(p, c.model) && shownFor(p, `${c.model} Grande`)) && shownFor(p, "") &&
    (named(p, "zzz-not-a-car") || !shownFor(p, "zzz-not-a-car")) && NOT_CARS.every(w => named(p, w) || !shownFor(p, w))));

// 4. The same through the page's own entry points, each starting from the page's own state: what a visitor triggers.
const entryProblems = [];
const arrived = (pick, how) => {
  const now = vm.runInContext("selectedCar", page), shown = shownNow();
  if (now !== pick) entryProblems.push(`${how} ${pick}: selectedCar is "${now}"`);
  else if (shown.cards.map(c => c.p && c.p.id).join() !== expected(pick, START_STATE).join()) entryProblems.push(`${how} ${pick}: wrong list (${shown.cards.length} cards)`);
};
for (const pick of buttonPicks) { setState(START_STATE); vm.runInContext(`quickFilterCar(${JSON.stringify(pick)})`, page); arrived(pick, "button"); }
const listenerLine = /^[ \t]*document\.getElementById\('carModelFilter'\)\.addEventListener\('change',[^\n]*$/m.exec(mainScript);
if (listenerLine) vm.runInContext(listenerLine[0], page);
const listChanged = (el("carModelFilter") && el("carModelFilter").listeners.change) || [];
if (listChanged.length !== 1) entryProblems.push("the Shop By Car list has no change listener (or more than one)");
for (const pick of listPicks) { setState(START_STATE); el("carModelFilter").value = pick; listChanged.forEach(fn => fn({ target: el("carModelFilter") })); arrived(pick, "list"); }
for (const pick of picks) { setState(START_STATE); pageWindow.location.search = "?car=" + encodeURIComponent(pick); vm.runInContext("applyDeepLinkParams()", page); arrived(pick, "?car="); }
pageWindow.location.search = "";
check(`car picks through the page's own entry points: ${buttonPicks.length} buttons, ${listPicks.length} list choices and ${picks.length} ?car= links each show the right list`,
  entryProblems.length === 0, entryProblems.slice(0, 5).join("; "));
// For the record (not a check): what a visitor who picks a car does NOT see.
const hiddenForAll = catalog.products.filter(p => !carPicks.some(pick => shownFor(p, pick)));
console.log(`INFO  shown for none of the ${carPicks.length} car choices: ${hiddenForAll.map(p => `${p.id} (${p.fit})`).join(", ") || "none"}`);

// 5. The make / model finder. Its form is not in the page (since 30 Nov 2026), so no visitor reaches this code; it
//    is checked only so that it is right on the day the form returns.
const finderFormInPage = ["carFinder", "finderMake", "finderModel"].every(id => markupIds.has(id));
console.log(`INFO  make / model finder form in the page: ${finderFormInPage ? "yes" : "no (its code runs for no visitor)"}`);
const finderProblems = [];
for (const car of finderOnly.length === 2 ? cars : []) {
  page.finderCar = car;
  const shown = catalog.products.filter(p => page.shownForFinderCar(p));
  const want = catalog.products.filter(p => p.car_slugs.includes(car.slug) || p.fit === "universal" || p.fit === "socket");
  if (shown.map(p => p.id).join() !== want.map(p => p.id).join()) finderProblems.push(`${car.slug}: wrong list`);
  for (const list of [shown, shown.filter(p => p.category === "headlights"), shown.filter(p => p.car_slugs.includes(car.slug)), []]) {
    const listed = list.filter(p => p.car_slugs.includes(car.slug)).length;
    const bySocket = list.filter(p => !p.car_slugs.includes(car.slug) && p.fit === "socket").length;
    const universal = list.filter(p => !p.car_slugs.includes(car.slug) && p.fit === "universal").length;
    const text = `${listed} listed for this car` + (bySocket ? `, ${bySocket} sold by bulb socket` : "") +
      (universal ? `, ${universal} universal fit` : "") + (bySocket || universal ? " (check your bulb socket)" : "");
    if (page.finderStatusText(list) !== text) finderProblems.push(`${car.slug}: status "${page.finderStatusText(list)}", expected "${text}"`);
  }
}
page.finderCar = null;
check(finderOnly.length === 2 ? `make / model finder (not reachable today): for each of the ${cars.length} cars the list and the status line are right`
  : "make / model finder: its code is no longer in the page, nothing to check", finderProblems.length === 0, finderProblems.slice(0, 3).join("; "));

console.log(`\n${passes} passed, ${failures} failed`);
process.exit(failures ? 1 : 0);
