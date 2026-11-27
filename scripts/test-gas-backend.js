// Offline tests for google-apps-script/*.gs: runs the real backend code against in-memory fakes of the
// Apps Script services (Sheet, Cache, Properties, Lock, Mail, UrlFetch). Usage: node scripts/test-gas-backend.js
"use strict";
const fs = require("fs");
const path = require("path");
const vm = require("vm");
const crypto = require("crypto");

const GAS_DIR = path.join(__dirname, "..", "google-apps-script");
let failures = 0;
let passes = 0;
function check(name, cond, detail) {
  if (cond) { passes++; console.log("  PASS " + name); }
  else { failures++; console.log("  FAIL " + name + (detail ? " :: " + detail : "")); }
}
function throws(fn, re) {
  try { fn(); return false; } catch (e) { return re ? re.test(String(e.message)) : true; }
}

// ---------------------------------------------------------------- fakes

function makeSheet(name) {
  const data = []; // rows of values
  const formats = {};
  const width = () => data.reduce((m, r) => Math.max(m, r.length), 0);
  const range = (r, c, nr = 1, nc = 1) => ({
    getValues: () => Array.from({ length: nr }, (_, i) =>
      Array.from({ length: nc }, (_, j) => ((data[r - 1 + i] || [])[c - 1 + j] ?? ""))),
    getValue: () => ((data[r - 1] || [])[c - 1] ?? ""),
    setValues: (vals) => vals.forEach((row, i) => row.forEach((v, j) => {
      while (data.length < r + i) data.push([]);
      data[r - 1 + i][c - 1 + j] = v;
    })),
    setValue: (v) => { while (data.length < r) data.push([]); data[r - 1][c - 1] = v; },
    setNumberFormat: (f) => { formats[c] = f; return range(r, c, nr, nc); },
    setFontWeight: () => range(r, c, nr, nc),
  });
  return {
    name, data, formats,
    getLastRow: () => data.length,
    getLastColumn: () => width(),
    getRange: range,
    getDataRange: () => range(1, 1, Math.max(data.length, 1), Math.max(width(), 1)),
    setFrozenRows: () => {},
  };
}

function makeEnv(opts = {}) {
  const sheets = {};
  const props = Object.assign({}, opts.props || {});
  const cache = {};
  const mails = [];
  const fetches = [];
  const state = { activeUser: "owner@example.com", now: opts.now || null, waStatus: 200 };
  const RealDate = Date;
  class FakeDate extends RealDate {
    constructor(...a) { if (a.length === 0 && state.now) super(state.now); else super(...a); }
    static now() { return state.now ? new RealDate(state.now).getTime() : RealDate.now(); }
  }
  function pad(n, w = 2) { return String(n).padStart(w, "0"); }
  const env = {
    console, JSON, Math, Number, String, Object, Array, Boolean, RegExp, Error, parseInt, isNaN,
    Date: FakeDate,
    SpreadsheetApp: {
      openById: (id) => {
        if (id !== props.SHEET_ID) throw new Error("bad sheet id");
        return {
          getSheetByName: (n) => sheets[n] || null,
          insertSheet: (n) => (sheets[n] = makeSheet(n)),
        };
      },
    },
    PropertiesService: {
      getScriptProperties: () => ({
        getProperty: (k) => (k in props ? props[k] : null),
        setProperty: (k, v) => { props[k] = String(v); },
        deleteProperty: (k) => { delete props[k]; },
        getKeys: () => Object.keys(props),
        getProperties: () => Object.assign({}, props),
      }),
    },
    CacheService: {
      getScriptCache: () => ({
        get: (k) => (k in cache ? cache[k] : null),
        put: (k, v) => { cache[k] = String(v); },
        remove: (k) => { delete cache[k]; },
      }),
    },
    LockService: { getScriptLock: () => ({ tryLock: () => true, waitLock: () => {}, releaseLock: () => {} }) },
    MailApp: {
      getRemainingDailyQuota: () => 100,
      sendEmail: (a, b, c) => mails.push(typeof a === "object" ? a : { to: a, subject: b, body: c }),
    },
    UrlFetchApp: {
      fetch: (url, o) => {
        fetches.push({ url, o, payload: JSON.parse(o.payload) });
        return { getResponseCode: () => state.waStatus, getContentText: () => (state.waStatus === 200 ? '{"messages":[{"id":"x"}]}' : '{"error":{"message":"bad"}}') };
      },
    },
    Utilities: {
      DigestAlgorithm: { SHA_256: "sha256" },
      Charset: { UTF_8: "utf8" },
      computeDigest: (alg, s) => Array.from(crypto.createHash("sha256").update(String(s), "utf8").digest()).map((b) => (b > 127 ? b - 256 : b)),
      getUuid: () => crypto.randomUUID(),
      formatDate: (d, tz, f) => {
        const k = new RealDate(new RealDate(d).getTime() + 5 * 3600000); // Asia/Karachi = UTC+5, no DST
        return f.replace(/yyyy|yy|MM|dd|HH|H|mm|ss/g, (t) => ({
          yyyy: k.getUTCFullYear(), yy: String(k.getUTCFullYear()).slice(2), MM: pad(k.getUTCMonth() + 1),
          dd: pad(k.getUTCDate()), HH: pad(k.getUTCHours()), H: String(k.getUTCHours()),
          mm: pad(k.getUTCMinutes()), ss: pad(k.getUTCSeconds()),
        }[t]));
      },
    },
    Session: {
      getActiveUser: () => ({ getEmail: () => state.activeUser }),
      getEffectiveUser: () => ({ getEmail: () => "owner@example.com" }),
    },
    ScriptApp: {
      AuthMode: { FULL: "FULL", LIMITED: "LIMITED" },
      getProjectTriggers: () => [], deleteTrigger: () => {},
      newTrigger: () => { const b = { timeBased: () => b, atHour: () => b, nearMinute: () => b, everyDays: () => b, everyMinutes: () => b, inTimezone: () => b, create: () => ({}) }; return b; },
      getService: () => ({ getUrl: () => "https://script.google.com/macros/s/TEST/exec" }),
    },
    ContentService: { MimeType: { JSON: "json" }, createTextOutput: (t) => ({ text: t, setMimeType() { return this; } }) },
    HtmlService: { createHtmlOutputFromFile: (f) => ({ file: f, setTitle() { return this; } }) },
  };
  vm.createContext(env);
  for (const f of fs.readdirSync(GAS_DIR).filter((f) => f.endsWith(".gs")).sort()) {
    vm.runInContext(fs.readFileSync(path.join(GAS_DIR, f), "utf8"), env, { filename: f });
  }
  return { env, sheets, props, cache, mails, fetches, state };
}

function rows(t, tab) {
  const s = t.sheets[tab];
  if (!s || !s.data.length) return [];
  const h = s.data[0];
  return s.data.slice(1).map((r) => Object.fromEntries(h.map((k, i) => [k, r[i] ?? ""])));
}
function post(t, body) { return JSON.parse(t.env.doPost({ postData: { contents: JSON.stringify(body) } }).text); }
function drainNotify(t) {
  t.env.processPendingNotifications_(600000);
  t.env.recordWorkerHeartbeat_();
}
function drainEvents(t) { t.env.flushEventBufferCore_(); }

const ADMIN = "admin-token-for-tests-only-1234567890";
function freshEnv(extraProps) {
  const t = makeEnv({ props: Object.assign({ SHEET_ID: "sheet-1", ADMIN_TOKEN: ADMIN, NOTIFY_EMAIL: "owner@example.com" }, extraProps || {}) });
  t.env.setupSheets();
  // A second test seller with one SKU, to exercise split orders.
  t.env.adminSaveSeller(ADMIN, { name: "Test Shop Two", city: "Lahore", whatsapp_e164: "923000000002", email: "two@example.com" });
  vm.runInContext('CATALOG["TEST-S2-1"] = { name: "Test item from S002", price: 1000, seller_id: "S002" }; SELLER_NAMES.S002 = "Test Shop Two";', t.env);
  t.env.adminSaveSeller(ADMIN, { seller_id: "S001", name: "Hasnain Auto Decoration", city: "Rawalpindi", whatsapp_e164: "923000000001", email: "one@example.com" });
  return t;
}

function customer(extra) {
  return Object.assign({ action: "create_order", customer_name: "Test Buyer", customer_phone: "03001234567",
    customer_city: "Lahore", customer_address: "House 1, Street 2", payment_method: "Cash on Delivery" }, extra);
}

// ---------------------------------------------------------------- tests

const t0 = makeEnv({ props: { SHEET_ID: "sheet-1", ADMIN_TOKEN: ADMIN } });
const firstSku = vm.runInContext("Object.keys(CATALOG)[0]", t0.env);
const firstPrice = vm.runInContext("CATALOG[Object.keys(CATALOG)[0]].price", t0.env);

console.log("§1/§2 setup and catalog");
t0.env.setupSheets();
check("setupSheets creates all tabs", ["Orders", "Sellers", "Applications", "Events", "Settlements"].every((n) => t0.sheets[n]));
check("Sellers seeded from Catalog.gs (S001 active)", rows(t0, "Sellers").some((s) => s.seller_id === "S001" && s.status === "active"));
const orderCols = t0.sheets.Orders.data[0].length;
t0.env.setupSheets();
check("setupSheets is idempotent (no duplicate headers/sellers)", t0.sheets.Orders.data[0].length === orderCols && rows(t0, "Sellers").length === 1);
t0.state.activeUser = "";
check("setupSheets refused for anonymous google.script.run", throws(() => t0.env.setupSheets(), /Unauthorized/));
check("installDigestTrigger refused for anonymous", throws(() => t0.env.installDigestTrigger(), /Unauthorized/));
check("testWhatsAppToOwner refused for anonymous", throws(() => t0.env.testWhatsAppToOwner(), /Unauthorized/));

console.log("§2 orders: split, server-side prices, validation");
let t = freshEnv();
let r = post(t, customer({ items: [{ sku: firstSku, qty: 2, price: firstPrice }, { sku: "TEST-S2-1", qty: 1, price: 1000 }],
  total: firstPrice * 2 + 1000 + 500 }));
check("2-shop cart accepted", r.ok === true, JSON.stringify(r));
check("one parent id, two sub-orders", r.sub_orders && r.sub_orders.length === 2 && r.sub_orders.every((s) => s.order_id.startsWith(r.order_id + "-")));
check("delivery = 250 x 2 shops", r.delivery_fee_total === 500 && r.total === firstPrice * 2 + 1500);
let orders = rows(t, "Orders");
check("two Orders rows with parent_order_id + seller_id", orders.length === 2 && orders.every((o) => o.parent_order_id === r.order_id) &&
  orders.map((o) => o.seller_id).sort().join() === "S001,S002");
check("each row has its own subtotal + 250 shipping", orders.every((o) => o.shipping === 250 && o.total === o.subtotal + 250));
check("phone stored as text with leading zero", orders[0].customer_phone === "03001234567" && t.sheets.Orders.formats[t.sheets.Orders.data[0].indexOf("customer_phone") + 1] === "@");

t = freshEnv();
r = post(t, customer({ items: [{ sku: firstSku, qty: 1, price: 1 }], total: 251 }));
check("tampered price -> price_changed with server prices", r.ok === false && r.error === "price_changed" && r.prices[firstSku] === firstPrice);
check("price_changed writes nothing", rows(t, "Orders").length === 0);
r = post(t, customer({ items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: 5 }));
check("tampered total -> price_changed", r.error === "price_changed" && r.total === firstPrice + 250);
r = post(t, customer({ items: [{ sku: firstSku, qty: 1, price: firstPrice, seller_id: "S002" }], seller_id: "S002", total: firstPrice + 250 }));
check("browser seller_id ignored (row goes to catalog seller S001)", r.ok && rows(t, "Orders")[0].seller_id === "S001");
r = post(t, customer({ customer_phone: "03001112222", items: [{ sku: "NOPE", qty: 1 }] }));
check("unknown SKU rejected", r.ok === false && /unknown_sku/.test(r.error));
r = post(t, customer({ customer_phone: "03001112222", items: [{ sku: firstSku, qty: 21 }] }));
check("qty > 20 rejected", r.ok === false && /quantity/i.test(r.error));
r = post(t, customer({ customer_phone: "03001112222", items: [{ sku: firstSku, qty: 1 }], payment_method: "Online" }));
check("online payment refused (COD only until §6)", r.error === "online_payment_unavailable");
r = post(t, customer({ customer_phone: "12345", items: [{ sku: firstSku, qty: 1 }] }));
check("bad phone rejected", r.ok === false && /customer_phone/.test(r.error));
r = post(t, customer({ customer_phone: "03001112222", items: [{ sku: firstSku, qty: 1 }], hp_website: "spam" }));
check("honeypot rejected", r.ok === false && r.error === "Rejected");
const before = rows(t, "Orders").length;
for (let i = 0; i < 4; i++) r = post(t, customer({ customer_phone: "03009998888", items: [{ sku: firstSku, qty: 1 }] }));
check("4th order from one phone in 10 min rate-limited", r.ok === false && /Too many orders/.test(r.error) && rows(t, "Orders").length === before + 3);
t.env.adminSaveSeller(ADMIN, { seller_id: "S002", name: "Test Shop Two", status: "paused" });
r = post(t, customer({ customer_phone: "03007776666", items: [{ sku: "TEST-S2-1", qty: 1 }] }));
check("paused seller's products can't be ordered", r.ok === false && /seller_unavailable/.test(r.error));

console.log("§3 notifications");
t = freshEnv();
r = post(t, customer({ items: [{ sku: firstSku, qty: 1, price: firstPrice }, { sku: "TEST-S2-1", qty: 1, price: 1000 }] }));
drainNotify(t);
orders = rows(t, "Orders");
check("WhatsApp not configured -> no API call", t.fetches.length === 0);
check("email fallback to each seller", ["one@example.com", "two@example.com"].every((e) => t.mails.some((m) => m.to === e)));
check("notify_status records email fallback", orders.every((o) => /sent · emailed seller/.test(o.notify_status)), orders.map((o) => o.notify_status).join(" / "));

t = freshEnv({ WA_PHONE_NUMBER_ID: "111", WA_ACCESS_TOKEN: "SECRET-WA-TOKEN-XYZ", OWNER_WHATSAPP_E164: "923009999999" });
r = post(t, customer({ items: [{ sku: firstSku, qty: 1, price: firstPrice }, { sku: "TEST-S2-1", qty: 1, price: 1000 }] }));
drainNotify(t);
orders = rows(t, "Orders");
const sellerSends = t.fetches.filter((f) => f.payload.template && f.payload.template.name === "new_order_seller" && f.payload.to !== "923009999999");
check("one new_order_seller WhatsApp per sub-order", sellerSends.length === 2 && sellerSends.map((f) => f.payload.to).sort().join() === "923000000001,923000000002");
check("template has 9 body params", sellerSends.every((f) => f.payload.template.components[0].parameters.length === 9));
check("owner alerted", t.fetches.some((f) => f.payload.to === "923009999999"));
check("Graph API URL uses phone number id, token only in header", t.fetches.every((f) => f.url.includes("/111/messages") && !f.url.includes("SECRET") && f.o.headers.Authorization === "Bearer SECRET-WA-TOKEN-XYZ"));
check("notify_status = sent", orders.every((o) => /sent/.test(o.notify_status)), orders.map((o) => o.notify_status).join(" / "));
const sheetDump = JSON.stringify(Object.values(t.sheets).map((s) => s.data));
check("WhatsApp token never written to the Sheet", !sheetDump.includes("SECRET-WA-TOKEN-XYZ"));
t.state.waStatus = 400;
t.mails.length = 0;
r = post(t, customer({ customer_phone: "03005554444", items: [{ sku: firstSku, qty: 1, price: firstPrice }] }));
drainNotify(t);
const waFailRow = rows(t, "Orders").slice(-1)[0];
check("WhatsApp API failure -> email fallback to seller", t.mails.some((m) => m.to === "one@example.com") &&
  (/sent · emailed seller/.test(waFailRow.notify_status) || /failed/.test(waFailRow.notify_status)));

console.log("§4 seller panel");
t = freshEnv();
post(t, customer({ items: [{ sku: firstSku, qty: 1, price: firstPrice }, { sku: "TEST-S2-1", qty: 1, price: 1000 }] }));
const tok1 = t.env.adminRegenerateSellerToken(ADMIN, "S001").token;
const tok2 = t.env.adminRegenerateSellerToken(ADMIN, "S002").token;
const sellersRows = rows(t, "Sellers");
check("token shown once; only SHA-256 hash stored", tok1.length >= 32 && !JSON.stringify(t.sheets.Sellers.data).includes(tok1) &&
  sellersRows.find((s) => s.seller_id === "S001").panel_token_hash === crypto.createHash("sha256").update(tok1).digest("hex"));
check("adminSellers never returns the hash", t.env.adminSellers(ADMIN).every((s) => !("panel_token_hash" in s) && "has_token" in s));
check("bad token refused", throws(() => t.env.sellerOrders("x".repeat(64)), /Unauthorized/));
const mine = t.env.sellerOrders(tok1);
check("seller sees only own orders", mine.length === 1 && mine[0].order_id.endsWith("-S001"));
const theirs = rows(t, "Orders").find((o) => o.seller_id === "S002").order_id;
check("seller can't update another seller's order (crafted call)", throws(() => t.env.sellerUpdateStatus(tok1, theirs, "confirmed"), /Order not found/));
check("seller can't skip new -> delivered", throws(() => t.env.sellerUpdateStatus(tok1, mine[0].order_id, "delivered"), /Can't change/));
check("cancel needs a reason", throws(() => t.env.sellerUpdateStatus(tok1, mine[0].order_id, "cancelled", ""), /reason/));
["confirmed", "dispatched", "delivered"].forEach((s) => t.env.sellerUpdateStatus(tok1, mine[0].order_id, s));
const done = rows(t, "Orders").find((o) => o.order_id === mine[0].order_id);
check("confirmed -> dispatched -> delivered works, delivered_at set, notes logged", done.seller_status === "delivered" && done.delivered_at && /dispatched → delivered/.test(done.notes));
t.env.adminSaveSeller(ADMIN, { seller_id: "S002", name: "Test Shop Two", status: "paused" });
check("paused seller's token refused", throws(() => t.env.sellerOrders(tok2), /Unauthorized/));
const tok1b = t.env.adminRegenerateSellerToken(ADMIN, "S001").token;
check("regenerating a token revokes the old one", throws(() => t.env.sellerOrders(tok1), /Unauthorized/) && t.env.sellerOrders(tok1b).length === 1);

console.log("§4 admin");
check("admin functions refuse missing/wrong token", ["adminList", "adminStats", "adminSellers", "adminApplications", "adminSettlements"]
  .every((f) => throws(() => t.env[f]("wrong"), /Unauthorized/) && throws(() => t.env[f](), /Unauthorized/)));
check("admin sees all sub-orders", t.env.adminList(ADMIN).length === 2);
check("adminSaveSeller validates WhatsApp format", throws(() => t.env.adminSaveSeller(ADMIN, { name: "X", whatsapp_e164: "03001234567" }), /92X/));
check("commission bounded 0-50", throws(() => t.env.adminSaveSeller(ADMIN, { name: "X", commission_pct: 80 }), /commission/));

console.log("§5 interest events");
t = freshEnv();
const sid = "abcdef123456abcdef";
post(t, { action: "track", event: "product_view", sku: firstSku, sid });
post(t, { action: "track", event: "product_view", sku: firstSku, sid });
post(t, { action: "track", event: "product_view", sku: firstSku, sid: "zzzzzz999999zzzz" });
post(t, { action: "track", event: "whatsapp_click", sku: firstSku, sid });
drainEvents(t);
let ev = rows(t, "Events");
check("views counted once per session per day", ev.length === 1 && Number(ev[0].views) === 2, JSON.stringify(ev));
check("whatsapp_click counted", Number(ev[0].whatsapp_clicks) === 1);
check("Events row has seller_id from catalog", ev[0].seller_id === "S001");
check("no personal data or session id stored in Events", !/phone|email|customer|ip_|agent|sid/i.test(t.sheets.Events.data[0].join()) &&
  !JSON.stringify(t.sheets.Events.data).includes(sid));
r = post(t, { action: "track", event: "product_view", sku: firstSku, sid: "short" });
check("invalid sid ignored", Number(rows(t, "Events")[0].views) === 2);
r = post(t, { action: "track", event: "evil_event", sku: firstSku, sid });
check("unknown event ignored", rows(t, "Events").length === 1);
post(t, customer({ items: [{ sku: firstSku, qty: 1, price: firstPrice }] }));
drainEvents(t);
check("orders counter incremented on order", Number(rows(t, "Events")[0].orders) === 1);
const interest = t.env.adminInterest(ADMIN, 7);
check("adminInterest aggregates per SKU", interest.length === 1 && interest[0].views === 2 && interest[0].orders === 1);

t.state.now = "2026-11-17T10:00:00Z"; // 15:00 PKT
t.state.activeUser = "";
check("sendDailyDigests refused for anonymous google.script.run", t.env.sendDailyDigests() === undefined);
t.state.activeUser = "owner@example.com";
t.state.now = "2026-11-17T10:00:00Z";
check("digest noop before 9 PM PKT", t.env.sendDailyDigests() === undefined);
t.state.now = new Date(Date.UTC(2026, 10, 17, 16, 5)).toISOString(); // 21:05 PKT
t.sheets.Events.data[1][t.sheets.Events.data[0].indexOf("date")] = "2026-11-17";
t.mails.length = 0;
t.env.sendDailyDigests();
const digestMails = t.mails.filter((m) => m.to === "one@example.com");
check("digest sent to seller with activity (email fallback when no WhatsApp)", digestMails.length === 1, JSON.stringify(t.mails.map((m) => m.to)));
t.env.sendDailyDigests();
check("digest sent only once per seller per day", t.mails.filter((m) => m.to === "one@example.com").length === 1);
check("no digest for seller without activity", !t.mails.some((m) => m.to === "two@example.com"));

console.log("§7 seller applications");
t = freshEnv();
const app = { action: "apply_seller", shop_name: "New Shop", contact_person: "Ali", contact_phone: "03112223333", city: "Karachi",
  area: "Plaza", categories: "Seat covers", social_link: "https://www.facebook.com/newshop", consent: true };
r = post(t, app);
check("valid application saved", r.ok === true && /^APP-/.test(r.application_id) && rows(t, "Applications").length === 1);
check("owner emailed", t.mails.some((m) => /New seller application/.test(m.subject)));
check("phone kept as text", rows(t, "Applications")[0].contact_phone === "03112223333");
check("no IP/user agent stored", !/ip|agent/i.test(t.sheets.Applications.data[0].join()));
r = post(t, Object.assign({}, app, { contact_phone: "03112224444", consent: false }));
check("consent required", r.ok === false && /agree/.test(r.error));
r = post(t, Object.assign({}, app, { contact_phone: "03112224444", social_link: "javascript:alert(1)" }));
check("non-Facebook/Instagram link rejected", r.ok === false && /Social link/.test(r.error));
r = post(t, Object.assign({}, app, { contact_phone: "03112224444", website: "bot" }));
check("honeypot rejected", r.ok === false);
r = post(t, app);
check("same phone twice in 10 min rate-limited", r.ok === false && /already received/.test(r.error));
const appId = rows(t, "Applications")[0].application_id;
const decided = t.env.adminDecideApplication(ADMIN, appId, "approved");
check("approve creates seller + one-time token", /^S\d{3}$/.test(decided.seller_id) && decided.token.length >= 32 &&
  rows(t, "Sellers").some((s) => s.seller_id === decided.seller_id && s.whatsapp_e164 === "923112223333"));
check("new seller can log in with the token", t.env.sellerLogin(decided.token).seller_id === decided.seller_id);
check("can't decide twice", throws(() => t.env.adminDecideApplication(ADMIN, appId, "rejected"), /Already/));

console.log("MP-029–MP-031 regression");
t = freshEnv();
post(t, customer({ order_id: "CIPK-MIDLOCK", customer_phone: "03002221111", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
t.env.__testState = { midOrderOk: false };
vm.runInContext(`
  var __real = notifySellerSubOrder_;
  notifySellerSubOrder_ = function(row) {
    var mid = JSON.parse(doPost({ postData: { contents: JSON.stringify({
      action: "create_order",
      customer_name: "Mid", customer_phone: "03009990001", customer_city: "Lahore", customer_address: "x",
      items: [{ sku: Object.keys(CATALOG)[0], qty: 1, price: CATALOG[Object.keys(CATALOG)[0]].price }],
      total: CATALOG[Object.keys(CATALOG)[0]].price + 250, payment_method: "Cash on Delivery"
    }) } }).text);
    __testState.midOrderOk = mid.ok === true;
    return __real(row);
  };
`, t.env);
drainNotify(t);
check("MP-029: create_order succeeds while seller notify is in progress", t.env.__testState.midOrderOk === true);
t = freshEnv();
post(t, customer({ customer_phone: "03003334444", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
const sellerMailsBefore = t.mails.filter((m) => m.to === "one@example.com").length;
drainNotify(t);
const row0 = rows(t, "Orders").slice(-1)[0];
const after1 = row0.notify_attempts;
drainNotify(t);
drainNotify(t);
const rowF = rows(t, "Orders").slice(-1)[0];
check("MP-030: email-once counts as done (no triple retry)", rowF.notify_status.indexOf("sent · emailed seller") >= 0 &&
  Number(rowF.notify_attempts) === Number(after1) && t.mails.filter((m) => m.to === "one@example.com").length === sellerMailsBefore + 1);
t = freshEnv({ WA_PHONE_NUMBER_ID: "111", WA_ACCESS_TOKEN: "SECRET", OWNER_WHATSAPP_E164: "923009999999" });
vm.runInContext("for (var i = 0; i < 250; i++) underDailyCap_(\"wa_seller\", CAP_WA_SELLER);", t.env);
post(t, customer({ customer_phone: "03004445555", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
drainNotify(t);
drainNotify(t);
drainNotify(t);
const capRow = rows(t, "Orders").slice(-1)[0];
check("MP-031: cap failure does not give up", !/gave up/i.test(capRow.notify_status), capRow.notify_status);
t = freshEnv();
t.env.adminSaveSeller(ADMIN, { seller_id: "S001", name: "Hasnain Auto Decoration", city: "Rawalpindi", email: "", whatsapp_e164: "" });
post(t, customer({ customer_phone: "03006668888", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
const ownerBefore = t.mails.filter((m) => m.to === "owner@example.com" && /Action needed/.test(m.subject)).length;
drainNotify(t);
drainNotify(t);
drainNotify(t);
const manualRow = rows(t, "Orders").slice(-1)[0];
check("MP-033: needs manual, one owner action email", /needs manual/i.test(manualRow.notify_status) &&
  t.mails.filter((m) => m.to === "owner@example.com" && /Action needed/.test(m.subject)).length === ownerBefore + 1);
t = freshEnv();
post(t, customer({ customer_phone: "03007779999", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
vm.runInContext("var rows = readObjects_('Orders'); var r = rows[rows.length-1]; setCells_('Orders', r._row, { notify_status: 'notifying', notify_claimed_at: new Date().toISOString() });", t.env);
check("MP-032: active notifying claim blocks re-queue", vm.runInContext("pendingParentOrderIds_().length", t.env) === 0);
t = freshEnv();
vm.runInContext("CacheService.getScriptCache().put('worker_running', '1', 360)", t.env);
const overlap = vm.runInContext("(function(){ runBackgroundJobs(); return CacheService.getScriptCache().get('worker_running'); })()", t.env);
check("MP-032: overlapping background worker skipped", overlap !== null);

console.log("MP-021–MP-025 regression");
t = freshEnv();
for (let i = 0; i < 5; i++) {
  post(t, customer({
    order_id: "CIPK-BULK-" + i,
    customer_phone: "0300100" + String(1000 + i),
    items: [{ sku: firstSku, qty: 1, price: firstPrice }],
    total: firstPrice + 250,
  }));
}
drainNotify(t);
check("MP-021: five orders notified in one worker pass",
  rows(t, "Orders").filter((o) => String(o.notify_status) === "pending").length === 0);
t = freshEnv();
post(t, customer({ order_id: "CIPK-TESTA-01", customer_phone: "03001110001", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
post(t, customer({ order_id: "CIPK-TESTB-01", customer_phone: "03001110002", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
drainNotify(t);
check("MP-022: two concurrent parent orders both notified",
  ["CIPK-TESTA-01", "CIPK-TESTB-01"].every((pid) => rows(t, "Orders").some((o) => o.parent_order_id === pid && o.notify_status !== "pending")));
check("MP-023: worker heartbeat recorded", !!t.props.last_worker_run);
t = freshEnv();
vm.runInContext("bumpEventBuffer_('2026-11-16', " + JSON.stringify(firstSku) + ", 'S001', 'views', 3); bumpEventBuffer_(today_(), " + JSON.stringify(firstSku) + ", 'S001', 'views', 1);", t.env);
t.env.flushEventBufferCore_();
check("MP-024: yesterday buffer flushed to sheet",
  rows(t, "Events").some((e) => e.date && String(e.date).substring(0, 10) === "2026-11-16" && Number(e.views) >= 3));
check("MP-025: event buffers use cache not props",
  !Object.keys(t.props).some((k) => k.indexOf("evbuf|") === 0));

console.log("Go-live blockers (MP-004–MP-010)");
t = freshEnv({ WA_PHONE_NUMBER_ID: "111", WA_ACCESS_TOKEN: "SECRET", OWNER_WHATSAPP_E164: "923009999999" });
r = post(t, customer({ items: [{ sku: firstSku, qty: 1, price: firstPrice }] }));
drainNotify(t);
const ownerMailsAfterWa = t.mails.filter((m) => m.to === "owner@example.com");
const ownerSummaryMails = ownerMailsAfterWa.filter((m) => /^New order /.test(m.subject) && !/Action needed/.test(m.subject));
check("MP-005: no owner summary email when owner WhatsApp sent", ownerSummaryMails.length === 0);
t = freshEnv();
r = post(t, customer({ order_id: "CIPK-IDEM-1", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
const n1 = rows(t, "Orders").length;
const r2 = post(t, customer({ order_id: "CIPK-IDEM-1", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
check("MP-010: retry with same order_id + phone is idempotent", r2.ok && r2.duplicate_retry && rows(t, "Orders").length === n1);
r = post(t, customer({ order_id: "CIPK-IDEM-2", customer_phone: "03008887777", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
check("MP-027: idempotent retry did not consume rate limit",
  post(t, customer({ order_id: "CIPK-IDEM-2", customer_phone: "03008887777", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 })).duplicate_retry &&
  post(t, customer({ customer_phone: "03008887777", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 })).ok);
const tShort = makeEnv({ props: { SHEET_ID: "sheet-1", ADMIN_TOKEN: "tooshort" } });
check("MP-009: admin refuses token shorter than 32", throws(() => tShort.env.adminList("tooshort"), /Unauthorized/));
t = freshEnv();
let trackBlock = 0;
for (let i = 0; i < 80; i++) post(t, { action: "track", event: "product_view", sku: firstSku, sid: "zzzzzz999999" + String(i).padStart(4, "0") });
const locked = post(t, customer({ customer_phone: "03006667777", items: [{ sku: firstSku, qty: 1, price: firstPrice }], total: firstPrice + 250 }));
check("MP-006: track flood does not block create_order", locked.ok === true, JSON.stringify(locked));
post(t, { action: "track", event: "product_view", sku: "constructor", sid });
drainEvents(t);
check("MP-013: constructor sku rejected on track", rows(t, "Events").filter((e) => e.sku === "constructor").length === 0);

console.log("§9 repo hygiene");
const gasAll = fs.readdirSync(GAS_DIR).map((f) => fs.readFileSync(path.join(GAS_DIR, f), "utf8")).join("\n");
check("no Logger/console calls that could leak tokens", !/\b(Logger\.log|console\.(log|info|warn|error))\b/.test(gasAll));
check("no hard-coded sheet id or tokens", !/openById\(\s*["']/.test(gasAll) && !/EAA[A-Za-z0-9]{20,}/.test(gasAll));
let pub = ["index.html", "js/config.js", "data/sellers.json", "data/products.json"].map((f) => fs.readFileSync(path.join(__dirname, "..", f), "utf8")).join("\n");
// CarInterior.pk's own business WhatsApp (js/config.js whatsappE164) is public by design; any other number is a leak.
const bizNumber = (/whatsappE164:\s*"(92\d{10})"/.exec(pub) || [])[1];
if (bizNumber) pub = pub.split(bizNumber).join("").split("0" + bizNumber.slice(2)).join("");
check("no phone numbers or personal emails in public files", !/\b03\d{9}\b|\b92\d{10}\b/.test(pub) &&
  !/@(gmail|yahoo|hotmail)\.com/.test(pub.replace(/placeholder="e\.g\. farhan@gmail\.com"/, "")));

console.log(`\n${passes} passed, ${failures} failed`);
process.exit(failures ? 1 : 0);
