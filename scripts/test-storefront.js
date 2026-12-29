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
vm.runInContext(["initialProducts", "sellers", "products", "CATALOG_CAP", "catalogExpanded", "SEARCH_SUGGESTIONS", "currentCategory", "searchQuery", "selectedCar",
  "selectedSeller", "selectedPrice", "selectedSockets", "currentSort", "finderCars", "finderCar"].map(declared).join("\n"), page);
// shownForFinderCar and finderStatusText belong to the make / model finder, which no visitor reaches: they are loaded
// only when the page still has them, so removing that code one day does not stop the build.
const finderOnly = ["shownForFinderCar", "finderStatusText"].filter(name => mainScript.includes(`function ${name}(`));
vm.runInContext(["esc", "numberOr", "deliveryFeeFor", "formatRs", "imgVariant", "imgFallback", "photoAlt", "sellerById", "pickIsKnownCar",
  "shownForPickedCar", "socketList", "cardFitNote", "searchText", "searchWords", "listedForFinderCar", "setFinderCar", "updateFinderStatus", "cardHtml",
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
// The search box: every word typed must be in the item, in any order, and a hyphen counts as a space.
{
  const found = q => render({ searchQuery: q, catalogExpanded: true }).cards.map(c => String(c.p && c.p.id));
  const hjg = found("hjg");
  if (!hjg.includes("1052")) throw new Error(`search "hjg" does not find the LIU HJG light: ${hjg}`);
  for (const q of ["fog light hjg", "hjg 4 lens", "4 lens fog"]) {
    if (!found(q).includes("1052")) throw new Error(`search "${q}" does not find the LIU HJG light`);
  }
  if (!found("m8 pro").includes("1053")) throw new Error(`search "m8 pro" does not find the M8 Pro kit`);
  if (found("zzzz nothing").length) throw new Error("a search for nonsense words shows products");
  console.log("PASS  search: words in any order find the item, nonsense finds nothing");
  // The "no results" box offers the page's own suggested searches; each must find something, and the box must
  // show the typed words escaped.
  const suggestions = vm.runInContext("SEARCH_SUGGESTIONS", page);
  const emptyBox = (render({ searchQuery: "zzzz <b>" }), el("productGrid").innerHTML);
  const chips = [...emptyBox.matchAll(/class="suggest-chip"[^>]*>([^<]*)</g)].map(m => decode(m[1]));
  check(`search with no results: the typed words are shown escaped, with ${suggestions.length} suggested searches that each find a product (${suggestions.join(", ")})`,
    suggestions.length >= 4 && suggestions.length <= 6 && chips.join() === suggestions.join() && emptyBox.includes("zzzz &lt;b&gt;") && !emptyBox.includes("<b>") &&
    suggestions.every(q => found(q.toLowerCase()).length > 0), suggestions.map(q => `${q}: ${found(q.toLowerCase()).length}`).join("; "));
  // The results line: "N results for “words”" (one result: "result") with Clear search; without a search, as before.
  const line = q => (render({ searchQuery: q, catalogExpanded: true }), { tail: el("countTail").innerHTML, lead: el("countLead").hidden, clear: el("clearSearchBtn").hidden,
    n: Number(el("productsCount").textContent), few: el("productGrid").className });
  const one = line("volcano"), many = line("led"), none = line("");
  check("results line: singular and plural, the typed words, Clear search only while searching, full-width cards for one or two results",
    one.n === 1 && /^result for <span class="search-term">&ldquo;volcano&rdquo;<\/span>$/.test(one.tail) && one.lead && !one.clear && one.few === "product-grid is-few" &&
    many.n > 2 && many.tail.startsWith("results for ") && many.few === "product-grid" &&
    none.tail === "products" && !none.lead && none.clear && none.few === "product-grid", JSON.stringify({ one, many, none }));
}
// The phone preload in the head must be the photo that renderFeatured() draws first; otherwise phones download a photo for nothing.
{
  const picks = /const FEATURED_CATEGORIES = \[[\s\S]*?\];/.exec(mainScript);
  vm.runInContext(`${picks[0]}\n${extract("renderFeatured")}\nrenderFeatured();`, page);
  const imgs = [...el("featuredRail").innerHTML.matchAll(/<img src="([^"]+)"[^>]*? loading="(\w+)"/g)];
  const preload = (/<link rel="preload" href="([^"]+)" as="image"/.exec(html) || [])[1] || "none";
  check("featured row: the photo preloaded for phones is the first photo of the row, and only the first two photos load at once",
    imgs.length > 2 && decodeURI(preload).slice(1) === decode(imgs[0][1]) && imgs.every((m, i) => m[2] === (i < 2 ? "eager" : "lazy")),
    `preload ${preload}, first photo ${imgs[0] && imgs[0][1]}, ${imgs.map(m => m[2]).join()}`);
}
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
  const shown = render(s), ids = shown.cards.map(c => String(c.p && c.p.id));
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

// PAGES OUTSIDE THE HOME PAGE (26 Dec 2026). These read the committed pages as Vercel will publish them, so a page
// that was not rebuilt after a change to scripts/build-seo-pages.py stops the build.
const SITE = (/<link rel="canonical" href="(https:\/\/[^"\/]+)\/">/.exec(html) || [])[1];
const read = rel => fs.readFileSync(path.join(ROOT, rel), "utf8");
const pagesUnder = dir => fs.existsSync(path.join(ROOT, dir)) ? fs.readdirSync(path.join(ROOT, dir), { withFileTypes: true }).flatMap(e =>
  e.isDirectory() ? pagesUnder(`${dir}/${e.name}`) : e.name === "index.html" ? [`${dir}/index.html`] : []) : [];
const ldNodes = text => [...text.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].flatMap(m => { const b = JSON.parse(m[1]); return b["@graph"] || [b]; });

// 6. Social links. The profiles are the ones the home page markup names (sameAs, from SOCIAL_PROFILES in
//    scripts/build-seo-pages.py). Every hand-written page and every generated page links each of them in its footer.
const profiles = (ldNodes(html).find(n => n["@type"] === "OnlineStore") || {}).sameAs || [];
const handPages = [...pagesUnder("about"), ...pagesUnder("guides"), ...pagesUnder("policies")];
const builtPages = ["p", "categories", "cars", "shops"].flatMap(pagesUnder);
const footerOf = text => (/<footer[\s\S]*<\/footer>/.exec(text) || [""])[0];
const noFollowRow = rels => rels.filter(rel => !profiles.every(u => footerOf(read(rel)).includes(`<a href="${u}" target="_blank" rel="noopener">`)));
check(`social links: the home page names ${profiles.length} profiles and links each of them`,
  profiles.length >= 3 && profiles.every(u => markup.includes(`<a href="${u}"`)), profiles.join(", "));
check(`social links: the footer of each of the ${handPages.length} hand-written pages (About, guides, policies) links every profile`,
  handPages.length >= 10 && noFollowRow(handPages).length === 0, noFollowRow(handPages).slice(0, 5).join("; "));
check(`social links: the footer of each of the ${builtPages.length} generated pages links every profile`,
  builtPages.length > 0 && noFollowRow(builtPages).length === 0, noFollowRow(builtPages).slice(0, 5).join("; "));

// 7. Product pages: the share row and one name. "Share on WhatsApp" carries the page's own H1, price and address and
//    no phone number (it opens the visitor's own chats), and is not counted as a contact by js/tracking.js. The H1,
//    the Product markup, the breadcrumb (as a visitor reads it and in the markup) and the product feed title are the
//    same words. So are the three other places Google reads a product's name: the ItemList entries of category and
//    car pages, og:image:alt (the first photo's own note in "image_alt", else that name) and sitemap-images.xml.
//    "Copy link" says what happened in its own text; the status beside it is hidden and only for screen readers.
const feedXml = read("google-merchant-feed.xml");
const feedTitle = new Map([...feedXml.matchAll(/<g:title>([\s\S]*?)<\/g:title>[\s\S]*?<g:link>([\s\S]*?)<\/g:link>/g)].map(m => [decode(m[2]), decode(m[1])]));
const SHARE = "https://wa.me/?text=";
const phoneLike = /(?:\+92|92|0)3\d{2}[\s-]?\d{7}/;
const shareProblems = [], nameProblems = [], elsewhereProblems = [];
const ogAlt = text => decode((/<meta property="og:image:alt" content="([^"]*)">/.exec(text) || [])[1] || "");
const noteOf = new Map(sourceProducts.map(p => [p.sku, String((p.image_alt || [])[0] || "").trim()]));
const h1Of = new Map(), altOf = new Map(); // product page address -> its H1, and the og:image:alt for its first photo
for (const p of catalog.products) {
  const text = read(`${p.url.slice(1)}index.html`);
  const canonical = (/<link rel="canonical" href="([^"]+)">/.exec(text) || [])[1];
  const h1 = decode((/<h1>([\s\S]*?)<\/h1>/.exec(text) || [])[1] || "");
  const link = /<a href="([^"]*)"([^>]*)>Share on WhatsApp<\/a>/.exec(text);
  const said = link && link[1].startsWith(SHARE) ? decodeURIComponent(link[1].slice(SHARE.length)) : "";
  const want = `${h1}, ${p.price_sedan ? "from " : ""}${ctx.formatRs(p.price)}: ${canonical}`;
  if (canonical !== SITE + p.url) shareProblems.push(`${p.url}: canonical ${canonical}`);
  else if (!link || !h1 || said !== want) shareProblems.push(`${p.url}: share text "${said}" (expected "${want}")`);
  else if (phoneLike.test(link[1]) || phoneLike.test(said) || /phone=/i.test(link[1])) shareProblems.push(`${p.url}: the share link holds a phone number`);
  else if (!['target="_blank"', 'rel="noopener"', "data-wa-wired"].every(a => link[2].includes(a))) shareProblems.push(`${p.url}: share link attributes${link[2]}`);
  else if (!text.includes(`data-copy-link="${canonical}">Copy link</button></span><span class="share-status" role="status" aria-live="polite"></span>`) ||
    !text.includes('"Link copied"') || !text.includes('"Could not copy"') || !text.includes("button.textContent = label;") ||
    !/\.share-row button\{[^}]*min-width:/.test(text) || !/\.share-status\{[^}]*clip:rect\(0,0,0,0\)/.test(text))
    shareProblems.push(`${p.url}: "Copy link" must be a button for the page's own address that says the result in its own text, with a least width and a hidden status for screen readers`);
  const nodes = ldNodes(text);
  const names = { h1, markup: (nodes.find(n => n["@type"] === "Product") || {}).name, feed: feedTitle.get(SITE + p.url),
    breadcrumb: ((nodes.find(n => n["@type"] === "BreadcrumbList") || { itemListElement: [{}] }).itemListElement.slice(-1)[0] || {}).name,
    visibleBreadcrumb: decode((/<span aria-current="page">([\s\S]*?)<\/span>/.exec(text) || [])[1] || "") };
  if (!h1 || new Set(Object.values(names)).size !== 1) nameProblems.push(`${p.url}: ${JSON.stringify(names)}`);
  h1Of.set(SITE + p.url, h1);
  altOf.set(SITE + p.url, noteOf.get(p.sku) || h1);
  if (ogAlt(text) !== altOf.get(SITE + p.url)) elsewhereProblems.push(`${p.url}: og:image:alt "${ogAlt(text)}"`);
}
// Category and car pages (not the two directories, which list no product).
const listPages = [...pagesUnder("categories"), ...pagesUnder("cars")].filter(rel => rel.split("/").length === 3);
let listEntries = 0;
for (const rel of listPages) {
  const text = read(rel);
  const entries = ldNodes(text).filter(n => n["@type"] === "ItemList").flatMap(n => n.itemListElement || []);
  listEntries += entries.length;
  for (const e of entries) if (!h1Of.has(e.url) || e.name !== h1Of.get(e.url)) elsewhereProblems.push(`${rel}: ItemList entry "${e.name}" for ${e.url}`);
  if (!entries.length || ogAlt(text) !== altOf.get(entries[0].url)) elsewhereProblems.push(`${rel}: og:image:alt "${ogAlt(text)}"`);
}
const pictureBlocks = read("sitemap-images.xml").split("<url>").slice(1);
for (const block of pictureBlocks) {
  const loc = decode((/<loc>([\s\S]*?)<\/loc>/.exec(block) || [])[1] || ""), h1 = h1Of.get(loc);
  const titles = [...block.matchAll(/<image:title>([\s\S]*?)<\/image:title>/g)].map(m => decode(m[1]));
  const captions = [...block.matchAll(/<image:caption>([\s\S]*?)<\/image:caption>/g)].map(m => decode(m[1]));
  if (!h1 || !titles.length || titles.length !== captions.length || titles.some(t => t !== h1) || captions.some(t => !t.startsWith(`${h1} \u2013 `)))
    elsewhereProblems.push(`sitemap-images.xml ${loc}: "${titles[0]}"`);
}
check(`share row: each of the ${catalog.products.length} product pages has "Share on WhatsApp" with its own name, price and address and no phone number, and "Copy link"`,
  catalog.products.length > 0 && shareProblems.length === 0, shareProblems.slice(0, 3).join("; "));
check("share row: js/tracking.js still skips a WhatsApp link marked data-wa-wired, so sharing is never counted as a contact",
  /if \(el\.hasAttribute\("data-wa-wired"\)\) return;/.test(read("js/tracking.js")));
check(`one name per product: the H1, the Product markup, the breadcrumb (visible and markup) and the product feed title are equal on all ${catalog.products.length} product pages (feed: ${feedTitle.size} items)`,
  feedTitle.size === catalog.products.length && nameProblems.length === 0, nameProblems.slice(0, 3).join("; "));
check(`one name for Google elsewhere: ${listEntries} ItemList entries on ${listPages.length} category and car pages, og:image:alt on those and on the product pages, and ${pictureBlocks.length} products in sitemap-images.xml carry the H1 name`,
  listPages.length > 0 && listEntries > 0 && pictureBlocks.length === catalog.products.length && elsewhereProblems.length === 0, elsewhereProblems.slice(0, 3).join("; "));

// 8. Link previews: every og:image is a file of this site that is in the repo, and the page says the file's real
//    width and height (typed by hand on the home page, About, the guides and the policies) and a text for it.
// Width and height of a JPG, PNG or WebP file, read from its own header as image_size() in scripts/build-seo-pages.py does.
function imageSize(file) {
  const d = fs.readFileSync(file);
  if (d.toString("latin1", 0, 8) === "\x89PNG\r\n\x1a\n") return [d.readUInt32BE(16), d.readUInt32BE(20)];
  if (d.toString("latin1", 0, 4) === "RIFF" && d.toString("latin1", 8, 12) === "WEBP") {
    const kind = d.toString("latin1", 12, 16);
    if (kind === "VP8X") return [d.readUIntLE(24, 3) + 1, d.readUIntLE(27, 3) + 1];
    if (kind === "VP8L") { const bits = d.readUInt32LE(21); return [(bits & 0x3FFF) + 1, ((bits >>> 14) & 0x3FFF) + 1]; }
    if (kind === "VP8 ") return [d.readUInt16LE(26) & 0x3FFF, d.readUInt16LE(28) & 0x3FFF];
  }
  if (d[0] === 0xFF && d[1] === 0xD8) {
    for (let i = 2; i + 9 < d.length && d[i] === 0xFF;) {
      const marker = d[i + 1];
      if (marker === 0xFF) { i++; continue; } // a fill byte before the marker
      // A start-of-frame block holds the size (not C4, C8 and CC, which are tables).
      if (marker >= 0xC0 && marker <= 0xCF && ![0xC4, 0xC8, 0xCC].includes(marker)) return [d.readUInt16BE(i + 7), d.readUInt16BE(i + 5)];
      i += 2 + d.readUInt16BE(i + 2);
    }
  }
  return null;
}
const previewProblems = [];
for (const rel of ["index.html", ...handPages, ...builtPages]) {
  const text = read(rel);
  const meta = name => decode((new RegExp(`<meta (?:property|name)="${name}" content="([^"]*)"`).exec(text) || [])[1] || "");
  const image = meta("og:image");
  const file = image.startsWith(SITE + "/") ? path.join(ROOT, decodeURIComponent(image.slice(SITE.length + 1))) : "";
  const size = file && fs.existsSync(file) ? imageSize(file) : null;
  if (!file || !fs.existsSync(file)) previewProblems.push(`${rel}: og:image ${image || "missing"}`);
  else if (!size || meta("og:image:width") !== String(size[0]) || meta("og:image:height") !== String(size[1]))
    previewProblems.push(`${rel}: og:image:width and og:image:height say ${meta("og:image:width") || "nothing"} x ${meta("og:image:height") || "nothing"}, the file is ${size ? size.join(" x ") : "not a JPG, PNG or WebP"}`);
  else if (!meta("og:image:alt") || meta("twitter:image") !== image) previewProblems.push(`${rel}: og:image text or twitter:image`);
}
check(`link previews: each of the ${1 + handPages.length + builtPages.length} pages has an og:image that is a file in the repo, with the file's real width and height and a text`,
  previewProblems.length === 0, previewProblems.slice(0, 5).join("; "));

// 9. The LIU HJG price list, the low-price LED list and "no warranty" (28 Dec 2026). The price list page shows every
//    model of data/hjg-price-list.json with its price: a typed one, or the price of its product page. The order
//    buttons carry no phone number (js/tracking.js builds the link on click, so the page loads it), and the page has
//    no Product or Offer markup. The low-price page lists the lowest-priced LED headlight kits in price order. A kit
//    without a warranty says so on its own page and on every guide and category page that links to it and speaks of
//    a warranty.
const hjgList = JSON.parse(fs.readFileSync(path.join(ROOT, "data", "hjg-price-list.json"), "utf8").replace(/^\uFEFF/, ""));
const HJG_PAGE = "guides/liu-hjg-fog-lights-price-pakistan/index.html", CHEAP_PAGE = "guides/cheap-led-headlights-pakistan/index.html";
const hjgPage = read(HJG_PAGE), cheapPage = read(CHEAP_PAGE);
const liveById = new Map(catalog.products.map(p => [p.id, p]));
const mainOf = text => (/<main[\s\S]*<\/main>/.exec(text) || [""])[0];
const plain = text => decode(text.replace(/<[^>]+>/g, " ")).replace(/\s+/g, " ");
const hjgRows = new Map([...(/<!-- HJGTABLE:START[^>]*-->([\s\S]*?)<!-- HJGTABLE:END -->/.exec(hjgPage) || ["", ""])[1]
  .matchAll(/<tr id="([^"]*)">([\s\S]*?)<\/tr>/g)].map(m => [m[1], m[2]]));
const hjgProblems = [];
const allowedKeys = new Set(["code", "type", "unit", "price", "product_id"]);
for (const m of hjgList.models) {
  const row = hjgRows.get(String(m.code).toLowerCase()) || "";
  const product = m.product_id === undefined ? null : liveById.get(m.product_id);
  const price = product ? product.price : m.price;
  const buttons = row.match(/<button\b[^>]*data-wa-order[^>]*>/g) || [];
  if (Object.keys(m).some(k => !allowedKeys.has(k))) hjgProblems.push(`${m.code}: a field that does not belong in this public file`);
  else if ((m.price === undefined) === (m.product_id === undefined)) hjgProblems.push(`${m.code}: needs either price or product_id`);
  else if (!row || !row.includes(`LIU HJG ${m.code}`)) hjgProblems.push(`${m.code}: no row in the price list`);
  else if (!row.includes(ctx.formatRs(price)) || !row.includes(m.unit === "pair" ? "a pair" : "1 piece")) hjgProblems.push(`${m.code}: the row must show ${ctx.formatRs(price)} and "${m.unit}"`);
  else if (product ? (buttons.length !== 0 || !row.includes(`href="${product.url}"`))
    : (buttons.length !== 1 || !decode(buttons[0]).includes(`LIU HJG ${m.code} ${m.type}`) || !decode(buttons[0]).includes(ctx.formatRs(price))))
    hjgProblems.push(`${m.code}: ${product ? "the row links to its product page and has no order button" : "the row needs one order button that names the model and its price"}`);
}
check(`LIU HJG price list: each of the ${hjgList.models.length} models of data/hjg-price-list.json has one row with its price (the product page's price where there is one) and a way to order`,
  hjgList.models.length >= 12 && hjgRows.size === hjgList.models.length && hjgProblems.length === 0, hjgProblems.slice(0, 3).join("; "));
const hjgNodes = ldNodes(hjgPage), hjgItems = hjgNodes.filter(n => n["@type"] === "ItemList");
check("LIU HJG price list: no phone number in the page, the two scripts of the order buttons are loaded, and the markup is a plain ItemList, FAQPage and breadcrumb with no Product or Offer",
  !phoneLike.test(hjgPage) && !/wa\.me\/\d/.test(hjgPage) && hjgPage.includes('<script src="/js/config.js"></script>') && hjgPage.includes('<script src="/js/tracking.js"></script>') &&
  hjgItems.length === 1 && hjgItems[0].numberOfItems === hjgList.models.length && hjgNodes.some(n => n["@type"] === "FAQPage") &&
  hjgNodes.some(n => n["@type"] === "BreadcrumbList") && !hjgNodes.some(n => n["@type"] === "Product" || n["@type"] === "Offer") && !hjgPage.includes('"offers"'),
  hjgNodes.map(n => n["@type"]).join(", "));
check("LIU HJG price list: js/tracking.js still turns a [data-wa-order] button into a WhatsApp link with the button's own text",
  /querySelectorAll\("\[data-wa-order\]"\)/.test(read("js/tracking.js")) && /getAttribute\("data-wa-text"\)/.test(read("js/tracking.js")));
const kits = catalog.products.filter(p => p.category === "headlights").sort((a, b) => a.price - b.price || a.id - b.id);
const budgetLinks = [...(/<!-- BUDGET-headlights:START[^>]*-->([\s\S]*?)<!-- BUDGET-headlights:END -->/.exec(cheapPage) || ["", ""])[1]
  .matchAll(/<div class="budget-kit">\s*<h3><a href="([^"]*)">[^<]*<\/a>: ([^<]*)<\/h3>/g)].map(m => `${m[1]} ${m[2]}`);
const budgetWant = kits.slice(0, budgetLinks.length).map(p => `${p.url} ${ctx.formatRs(p.price)}`);
check(`low-price LED page: its list is the ${budgetLinks.length} lowest-priced LED headlight kits of the catalogue, cheapest first, each with its catalogue price`,
  budgetLinks.length >= 3 && budgetLinks.join("|") === budgetWant.join("|"), `${budgetLinks.join(" | ")} (expected ${budgetWant.join(" | ")})`);
const noWarranty = sourceProducts.filter(p => p.no_warranty === true && p.status === "active").map(p => catalog.products.find(q => q.sku === p.sku)).filter(Boolean);
const warrantyProblems = [];
for (const p of noWarranty) {
  const own = read(`${p.url.slice(1)}index.html`);
  if (!own.includes("<li>No warranty on this kit</li>") || /1-year replacement warranty from the seller<\/li>/.test(own)) warrantyProblems.push(`${p.url}: its own page must say "No warranty on this kit" and no warranty line`);
  for (const rel of [...pagesUnder("guides"), ...pagesUnder("categories")]) {
    const text = read(rel), said = plain(mainOf(text));
    if (text.includes(`href="${p.url}"`) && /warrant/i.test(said) && !/\bno warranty\b/i.test(said)) warrantyProblems.push(`${rel}: links to ${p.name} and speaks of a warranty without saying this kit has none`);
  }
  const block = (new RegExp(`<div class="budget-kit">\\s*<h3><a href="${p.url}">[\\s\\S]*?</div>`).exec(cheapPage) || [""])[0];
  if (kits.slice(0, budgetLinks.length).includes(p) && !block.includes("No warranty on this kit")) warrantyProblems.push(`${CHEAP_PAGE}: the block of ${p.name} must say "No warranty on this kit"`);
}
check(`no warranty: each of the ${noWarranty.length} kits without a warranty says so on its own page, in the low-price list and on every guide and category page that links to it and speaks of a warranty`,
  noWarranty.length >= 1 && warrantyProblems.length === 0, warrantyProblems.slice(0, 3).join("; "));
const typedPrices = [];
for (const [rel, text] of [[HJG_PAGE, hjgPage], [CHEAP_PAGE, cheapPage]]) {
  // Everything the build fills is taken out; what is left must hold no rupee amount but the two of the delivery rule.
  const bare = text.replace(/<!-- ([A-Z]+(?:-[a-z_]+)?):START[\s\S]*?<!-- \1:END -->/g, "").replace(/<span data-(?:price|range|count|hjg)="[^"]*">[^<]*<\/span>/g, "")
    .replace(/<title>[\s\S]*?<\/title>|<meta (?:name="description"|property="og:(?:title|description)") content="[^"]*">/g, "");
  for (const amount of bare.match(/\bRs\.?\s*[\d,]*\d/g) || [])
    if (![ctx.formatRs(ctx.storeSettings.codDeliveryFee), ctx.formatRs(ctx.storeSettings.freeDeliveryFromPerSeller)].includes(amount.replace(/Rs\.?\s*/, "Rs. "))) typedPrices.push(`${rel}: ${amount}`);
}
check("new guides: no price is typed by hand (every amount is filled by the build from data/products.json or data/hjg-price-list.json)",
  typedPrices.length === 0, typedPrices.slice(0, 5).join("; "));
const linkedFrom = (rel, target) => mainOf(read(rel)).includes(`href="${target}"`);
const hub = "/guides/liu-hjg-fog-lights-price-pakistan/", cheap = "/guides/cheap-led-headlights-pakistan/";
const hjgProduct = catalog.products.find(p => hjgList.models.some(m => m.product_id === p.id));
const linkGaps = [["categories/fog-lights/index.html", hub], [hjgProduct ? `${hjgProduct.url.slice(1)}index.html` : "", hub],
  ["categories/led-headlights/index.html", cheap], ["guides/led-headlights-price-pakistan/index.html", cheap],
  ...noWarranty.filter(p => p.category === "headlights").flatMap(p => [["categories/led-headlights/index.html", p.url], ["guides/led-headlights-price-pakistan/index.html", p.url], [CHEAP_PAGE, p.url]])]
  .filter(([rel, target]) => !rel || !linkedFrom(rel, target)).map(([rel, target]) => `${rel} -> ${target}`);
check("new guides: the fog light category and the LIU HJG product page link to the price list; the LED headlight category and the bulb size guide link to the low-price page and to the M8 Pro; the home page and llms.txt list both guides",
  linkGaps.length === 0 && [hub, cheap].every(u => html.includes(`href="${u}"`) && read("llms.txt").includes(SITE + u) && read("sitemap.xml").includes(`<loc>${SITE + u}</loc>`)),
  linkGaps.join("; "));

console.log(`\n${passes} passed, ${failures} failed`);
process.exit(failures ? 1 : 0);
