/**
 * CarInterior.pk — Marketplace backend (Google Apps Script + Google Sheet)
 *
 * Files in this Apps Script project (copy all from google-apps-script/):
 *   CarInteriorBackend.gs  routing, sheet helpers, orders (this file)
 *   Catalog.gs             GENERATED price + seller table (scripts/build-seo-pages.py)
 *   Notify.gs              WhatsApp Cloud API + email fallback, notification caps
 *   Panels.gs              owner admin + seller panel server functions
 *   Events.gs              anonymous interest tracking + 9 PM digest
 *   Applications.gs        "Become a seller" applications
 *   Admin.html, Seller.html, appsscript.json
 *
 * SETUP: see GO-LIVE-RUNBOOK.md. Short version:
 *   1. Script properties: SHEET_ID, ADMIN_TOKEN (and WhatsApp/email properties from Notify.gs)
 *   2. Run setupSheets() once (creates or extends tabs; never deletes data)
 *   3. Deploy → Web app → Execute as Me → Anyone; paste /exec URL into js/config.js ordersWebhookUrl
 *   4. Owner admin: WEB_APP_URL?page=admin · Seller panel: WEB_APP_URL?page=seller
 */

// Legacy: the storefront now sends orders to the API (js/config.js apiBaseUrl) or, with no API, on WhatsApp. This flat
// fee has no free-delivery rule (free when one shop's items total Rs 3,000; OrderService.DeliveryFeeFor in the API).
// Add that rule before pointing any storefront at this backend again.
var COD_DELIVERY_FEE = 250;      // per seller sub-order (each shop ships separately)
var MAX_CART_LINES = 30;
var MAX_LINE_QTY = 20;
var ORDERS_PER_PHONE_PER_10MIN = 3;
var ORDERS_GLOBAL_PER_HOUR = 30;

var TABS = {
  Orders: [
    "order_id", "recorded_at", "status", "channel", "product", "sku", "car_model", "price_pkr",
    "customer_name", "customer_phone", "customer_city", "customer_address",
    "affiliate", "utm_source", "utm_medium", "utm_campaign", "utm_content", "fbclid", "page_url", "notes",
    "customer_email", "payment_method", "items_json", "subtotal", "discount", "shipping", "total",
    "parent_order_id", "seller_id", "seller_status", "notify_status", "notify_attempts", "notify_claimed_at", "delivered_at",
  ],
  Sellers: [
    "seller_id", "name", "whatsapp_e164", "email", "city", "address", "status", "commission_pct",
    "panel_token_hash", "created_at",
  ],
  Applications: [
    "application_id", "created_at", "shop_name", "contact_person", "contact_phone", "city", "area",
    "categories", "social_link", "notes", "status",
  ],
  Events: ["date", "sku", "seller_id", "views", "add_to_cart", "checkout_started", "orders", "whatsapp_clicks"],
  Settlements: ["week_start", "seller_id", "online_orders", "gross_paid", "refunds", "payout_due", "paid_on", "reference"],
};

// Written as plain text so Sheets doesn't turn 03001234567 into 3001234567 or ISO strings into dates.
var TEXT_COLUMNS = [
  "order_id", "parent_order_id", "recorded_at", "customer_phone", "whatsapp_e164", "contact_phone",
  "created_at", "delivered_at", "notify_claimed_at", "date", "week_start", "paid_on", "application_id", "seller_id",
];

// ---------------------------------------------------------------- config

function prop_(key, fallback) {
  var v = PropertiesService.getScriptProperties().getProperty(key);
  return v === null || v === undefined || v === "" ? (fallback === undefined ? "" : fallback) : v;
}

function sheetId_() {
  var cache = CacheService.getScriptCache();
  var cached = cache.get("cfg_sheet_id");
  if (cached) return cached;
  var id = prop_("SHEET_ID");
  if (!id) throw new Error("Set the SHEET_ID script property");
  cache.put("cfg_sheet_id", id, 600);
  return id;
}

function today_() {
  return Utilities.formatDate(new Date(), "Asia/Karachi", "yyyy-MM-dd");
}

function nowStamp_() {
  return Utilities.formatDate(new Date(), "Asia/Karachi", "yyyy-MM-dd HH:mm");
}

// ---------------------------------------------------------------- sheet helpers (header-based, column order agnostic)

function sheet_(tab) {
  var sheet = SpreadsheetApp.openById(sheetId_()).getSheetByName(tab);
  if (!sheet) throw new Error("Tab not found: " + tab + " (run setupSheets)");
  return sheet;
}

function headers_(sheet) {
  var lastCol = sheet.getLastColumn();
  return lastCol ? sheet.getRange(1, 1, 1, lastCol).getValues()[0].map(String) : [];
}

function cellOut_(v) {
  return v instanceof Date ? v.toISOString() : v;
}

/** All data rows as objects. `_row` is the 1-based sheet row. */
function readObjects_(tab) {
  var sheet = sheet_(tab);
  var values = sheet.getDataRange().getValues();
  if (values.length < 2) return [];
  var h = values[0].map(String);
  var out = [];
  for (var r = 1; r < values.length; r++) {
    var o = { _row: r + 1 };
    for (var c = 0; c < h.length; c++) o[h[c]] = cellOut_(values[r][c]);
    out.push(o);
  }
  return out;
}

function appendObjects_(tab, objs) {
  if (!objs.length) return;
  var sheet = sheet_(tab);
  var h = headers_(sheet);
  var rows = objs.map(function (o) {
    return h.map(function (k) { return o[k] === undefined || o[k] === null ? "" : o[k]; });
  });
  var start = sheet.getLastRow() + 1;
  h.forEach(function (k, c) {
    if (TEXT_COLUMNS.indexOf(k) >= 0) sheet.getRange(start, c + 1, rows.length, 1).setNumberFormat("@");
  });
  sheet.getRange(start, 1, rows.length, h.length).setValues(rows);
}

function setCells_(tab, rowNumber, obj) {
  var sheet = sheet_(tab);
  var h = headers_(sheet);
  Object.keys(obj).forEach(function (k) {
    var c = h.indexOf(k);
    if (c < 0) throw new Error("Missing column " + k + " in " + tab + " (run setupSheets)");
    var cell = sheet.getRange(rowNumber, c + 1);
    if (TEXT_COLUMNS.indexOf(k) >= 0) cell.setNumberFormat("@");
    cell.setValue(obj[k]);
  });
}

/**
 * google.script.run can call ANY public top-level function from the web app, not just the ones the
 * pages use. Editor utilities call this so anonymous visitors (empty active user) are refused.
 */
function editorOnly_() {
  var active = Session.getActiveUser().getEmail();
  if (!active || active !== Session.getEffectiveUser().getEmail()) throw new Error("Unauthorized: run this from the Apps Script editor");
}

function withLock_(fn) {
  var lock = LockService.getScriptLock();
  if (!lock.tryLock(15000)) throw new Error("Server busy; please retry");
  try { return fn(); } finally { lock.releaseLock(); }
}

/**
 * Run from the editor. Creates missing tabs, appends missing header columns to existing tabs,
 * and seeds a Sellers row for every seller in Catalog.gs. Never clears or reorders data.
 */
function setupSheets() {
  editorOnly_();
  var ss = SpreadsheetApp.openById(sheetId_());
  var report = [];
  Object.keys(TABS).forEach(function (tab) {
    var sheet = ss.getSheetByName(tab) || ss.insertSheet(tab);
    var have = headers_(sheet).filter(String);
    var missing = TABS[tab].filter(function (k) { return have.indexOf(k) < 0; });
    if (missing.length) {
      sheet.getRange(1, have.length + 1, 1, missing.length).setValues([missing]);
      report.push(tab + ": +" + missing.join(", "));
    }
    sheet.setFrozenRows(1);
    sheet.getRange(1, 1, 1, sheet.getLastColumn()).setFontWeight("bold");
  });
  var existing = readObjects_("Sellers").map(function (s) { return String(s.seller_id); });
  var seed = Object.keys(SELLER_NAMES).filter(function (id) { return existing.indexOf(id) < 0; }).map(function (id) {
    return { seller_id: id, name: SELLER_NAMES[id], status: "active", commission_pct: 0, created_at: new Date().toISOString() };
  });
  appendObjects_("Sellers", seed);
  if (seed.length) report.push("Sellers seeded: " + seed.map(function (s) { return s.seller_id; }).join(", "));
  return report.length ? report.join("\n") : "All tabs up to date";
}

/** Kept for older runbook steps. */
function setupOrdersSheet() {
  return setupSheets();
}

// ---------------------------------------------------------------- input cleaning + abuse limits

/** Trim, cap length, and neutralise spreadsheet formulas (=, +, -, @) so customer text can't run in Sheets. */
function clean_(value, maxLen) {
  var s = value === undefined || value === null ? "" : String(value);
  s = s.replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F]/g, "").trim();
  if (s.length > (maxLen || 300)) s = s.substring(0, maxLen || 300);
  if (/^[=+\-@\t\r]/.test(s)) s = "'" + s;
  return s;
}

function num_(value) {
  var n = Number(value);
  return isFinite(n) && n >= 0 ? Math.round(n) : "";
}

function pkMobile_(value) {
  var digits = String(value || "").replace(/\D/g, "");
  return /^03\d{9}$/.test(digits) ? digits : "";
}

function rejectBots_(data) {
  if (clean_(data.website, 40) || clean_(data.hp_website, 40) || clean_(data.company, 40)) throw new Error("Rejected");
}

/** Counts `key` in CacheService; throws `message` once `max` is reached within `seconds` (max 21600). */
function rateLimit_(key, max, seconds, message) {
  var cache = CacheService.getScriptCache();
  var n = parseInt(cache.get(key) || "0", 10);
  if (n >= max) throw new Error(message);
  cache.put(key, String(n + 1), seconds);
}

function randomSuffix_(n) {
  return Utilities.getUuid().replace(/-/g, "").substring(0, n).toUpperCase();
}

// ---------------------------------------------------------------- routing

function doGet(e) {
  var page = e && e.parameter ? e.parameter.page : "";
  if (page === "admin") return HtmlService.createHtmlOutputFromFile("Admin").setTitle("CarInterior.pk Admin");
  if (page === "seller") return HtmlService.createHtmlOutputFromFile("Seller").setTitle("CarInterior.pk Seller Panel");
  return jsonOut_({ ok: true, service: "CarInterior.pk" });
}

function doPost(e) {
  try {
    var data = {};
    if (e.postData && e.postData.contents) data = JSON.parse(e.postData.contents);
    else if (e.parameter) data = e.parameter;
    var action = String(data.action || "create_order");
    if (action === "create_order") return jsonOut_(createOrder_(data));
    if (action === "apply_seller") return jsonOut_(applySeller_(data));
    if (action === "track") return jsonOut_(trackEvent_(data));
    return jsonOut_({ ok: false, error: "Unknown action" });
  } catch (err) {
    return jsonOut_({ ok: false, error: String(err && err.message ? err.message : err) });
  }
}

function jsonOut_(obj) {
  return ContentService.createTextOutput(JSON.stringify(obj)).setMimeType(ContentService.MimeType.JSON);
}

// ---------------------------------------------------------------- sellers (private data lives only in the Sellers tab)

function getSellers_() {
  return readObjects_("Sellers");
}

function getSeller_(sellerId) {
  var all = getSellers_();
  for (var i = 0; i < all.length; i++) if (String(all[i].seller_id) === String(sellerId)) return all[i];
  return null;
}

// ---------------------------------------------------------------- orders

/**
 * Prices the cart from the server's own CATALOG (never the browser's prices or seller_id).
 * Returns { lines, bySeller } or throws.
 */
function priceCart_(items) {
  if (!Array.isArray(items) || !items.length) throw new Error("Cart is empty");
  if (items.length > MAX_CART_LINES) throw new Error("Too many items in cart");
  var merged = {};
  var order = [];
  var changed = {};
  items.forEach(function (it) {
    var sku = String(it && it.sku || "").trim();
    var qty = Number(it && it.qty);
    if (!Object.prototype.hasOwnProperty.call(CATALOG, sku)) throw new Error("unknown_sku: " + sku.substring(0, 20));
    var cat = CATALOG[sku];
    if (!(qty >= 1 && qty <= MAX_LINE_QTY && Math.floor(qty) === qty)) throw new Error("Invalid quantity for " + sku);
    if (it.price !== undefined && Number(it.price) !== cat.price) changed[sku] = cat.price;
    if (!merged[sku]) { merged[sku] = 0; order.push(sku); }
    merged[sku] += qty;
    if (merged[sku] > MAX_LINE_QTY) throw new Error("Invalid quantity for " + sku);
  });
  var sellerCache = {};
  var lines = order.map(function (sku) {
    var cat = CATALOG[sku];
    var qty = merged[sku];
    if (!(cat.seller_id in sellerCache)) sellerCache[cat.seller_id] = getSeller_(cat.seller_id);
    var seller = sellerCache[cat.seller_id];
    if (!seller || seller.status !== "active") throw new Error("seller_unavailable: " + sku);
    return { sku: sku, name: cat.name, qty: qty, price: cat.price, line_total: cat.price * qty, seller_id: cat.seller_id };
  });
  var bySeller = {};
  var sellerOrder = [];
  lines.forEach(function (l) {
    if (!bySeller[l.seller_id]) {
      bySeller[l.seller_id] = { seller_id: l.seller_id, seller_name: sellerCache[l.seller_id].name, lines: [], subtotal: 0 };
      sellerOrder.push(l.seller_id);
    }
    bySeller[l.seller_id].lines.push(l);
    bySeller[l.seller_id].subtotal += l.line_total;
  });
  if (!sellerOrder.length) throw new Error("Cart is empty");
  return { lines: lines, groups: sellerOrder.map(function (id) { return bySeller[id]; }), changed: changed };
}

function catalogPrices_(lines) {
  var prices = {};
  lines.forEach(function (l) { prices[l.sku] = l.price; });
  return prices;
}

function idTaken_(rows, id) {
  for (var i = 0; i < rows.length; i++) {
    if (String(rows[i].parent_order_id) === id || String(rows[i].order_id) === id) return true;
  }
  return false;
}

function uniqueParentId_(clientId, rows) {
  rows = rows || readObjects_("Orders");
  var id = /^[A-Z0-9-]{8,40}$/.test(clientId || "") ? clientId : "";
  for (var attempt = 0; attempt < 8; attempt++) {
    if (id && !idTaken_(rows, id)) return id;
    id = "CIPK-" + Utilities.formatDate(new Date(), "Asia/Karachi", "yyMMdd-HHmmss") + "-" + randomSuffix_(4);
  }
  throw new Error("order_id collision");
}

/** MP-010: safe retry when the client re-sends the same parent order id + phone. */
function findExistingParentOrder_(clientId, phone) {
  clientId = clean_(clientId, 40);
  if (!clientId || !phone) return null;
  var rows = readObjects_("Orders").filter(function (o) {
    return String(o.parent_order_id) === clientId && String(o.customer_phone) === phone;
  });
  if (!rows.length) return null;
  var deliveryTotal = rows.reduce(function (s, r) { return s + Number(r.shipping || 0); }, 0);
  var grandTotal = rows.reduce(function (s, r) { return s + Number(r.total || 0); }, 0);
  return {
    ok: true,
    order_id: clientId,
    total: grandTotal,
    delivery_fee_total: deliveryTotal,
    sub_orders: rows.map(function (r) {
      return {
        order_id: r.order_id, seller_id: r.seller_id, seller_name: SELLER_NAMES[r.seller_id] || r.seller_id,
        subtotal: r.subtotal, shipping: r.shipping, total: r.total,
      };
    }),
    duplicate_retry: true,
  };
}

function createOrder_(data) {
  rejectBots_(data);
  var name = clean_(data.customer_name, 80);
  var phone = pkMobile_(data.customer_phone);
  var city = clean_(data.customer_city, 60);
  var address = clean_(data.customer_address, 400);
  if (!name) throw new Error("customer_name required");
  if (!phone) throw new Error("customer_phone must be 11 digits starting with 03");
  if (!city) throw new Error("customer_city required");
  if (!address) throw new Error("customer_address required");
  var method = String(data.payment_method || "Cash on Delivery");
  if (!/cash on delivery|^cod$/i.test(method)) throw new Error("online_payment_unavailable");

  var priced = priceCart_(data.items);
  var deliveryTotal = COD_DELIVERY_FEE * priced.groups.length;
  var grandTotal = priced.lines.reduce(function (s, l) { return s + l.line_total; }, 0) + deliveryTotal;
  var clientTotalOff = data.total !== undefined && data.total !== "" && Number(data.total) !== grandTotal;
  if (Object.keys(priced.changed).length || clientTotalOff) {
    return { ok: false, error: "price_changed", prices: catalogPrices_(priced.lines),
      delivery_fee_per_seller: COD_DELIVERY_FEE, total: grandTotal };
  }

  var clientId = clean_(data.order_id, 40);
  var existing = findExistingParentOrder_(clientId, phone);
  if (existing) return existing;

  rateLimit_("ord_" + phone, ORDERS_PER_PHONE_PER_10MIN, 600, "Too many orders from this number; try again in 10 minutes");
  rateLimit_("ord_global_" + Utilities.formatDate(new Date(), "Asia/Karachi", "yyyyMMddHH"), ORDERS_GLOBAL_PER_HOUR, 3600,
    "We are receiving a lot of orders right now; please try again shortly");

  var now = new Date().toISOString();
  var shared = {
    recorded_at: now, status: "new", seller_status: "new", channel: clean_(data.channel || "website", 30),
    car_model: clean_(data.car_model, 80), customer_name: name, customer_phone: phone, customer_city: city,
    customer_address: address, customer_email: clean_(data.customer_email, 120), payment_method: "Cash on Delivery",
    affiliate: clean_(data.affiliate, 60), utm_source: clean_(data.utm_source, 60), utm_medium: clean_(data.utm_medium, 60),
    utm_campaign: clean_(data.utm_campaign, 100), utm_content: clean_(data.utm_content, 100), fbclid: clean_(data.fbclid, 200),
    page_url: clean_(data.page_url, 300), notes: "", discount: 0, notify_status: "pending", notify_attempts: 0,
    notify_claimed_at: "",
  };

  var parentId;
  var rows = withLock_(function () {
    var all = readObjects_("Orders");
    existing = findExistingParentOrder_(clientId, phone);
    if (existing) return { existing: existing, out: [] };
    parentId = uniqueParentId_(clientId, all);
    var out = priced.groups.map(function (g) {
      var row = {};
      Object.keys(shared).forEach(function (k) { row[k] = shared[k]; });
      row.order_id = parentId + "-" + g.seller_id;
      row.parent_order_id = parentId;
      row.seller_id = g.seller_id;
      row.product = clean_(g.lines.map(function (l) { return l.name; }).join(" | "), 500);
      row.sku = clean_(g.lines.map(function (l) { return l.sku + " x" + l.qty; }).join(" | "), 300);
      row.items_json = JSON.stringify(g.lines.map(function (l) {
        return { sku: l.sku, name: l.name, qty: l.qty, price: l.price };
      })).substring(0, 2000);
      row.subtotal = g.subtotal;
      row.shipping = COD_DELIVERY_FEE;
      row.total = g.subtotal + COD_DELIVERY_FEE;
      row.price_pkr = row.total;
      return row;
    });
    appendObjects_("Orders", out);
    return { existing: null, out: out };
  });

  if (rows.existing) return rows.existing;
  rows = rows.out;
  parentId = parentId || clientId;

  try { recordOrderEvents_(priced.lines); } catch (e2) {}

  return {
    ok: true,
    order_id: parentId,
    total: grandTotal,
    delivery_fee_total: deliveryTotal,
    sub_orders: rows.map(function (r) {
      return { order_id: r.order_id, seller_id: r.seller_id, seller_name: SELLER_NAMES[r.seller_id] || r.seller_id,
        subtotal: r.subtotal, shipping: r.shipping, total: r.total };
    }),
  };
}

function listOrders_() {
  return readObjects_("Orders").reverse();
}

var SELLER_FLOW = {
  "new": ["confirmed", "cancelled"],
  "confirmed": ["dispatched", "cancelled"],
  "dispatched": ["delivered", "returned"],
  "delivered": ["returned"],
};
var ALL_STATUSES = ["new", "confirmed", "dispatched", "delivered", "cancelled", "returned"];

/**
 * Updates one seller sub-order. `onlySellerId` restricts the update to that seller's rows (seller panel);
 * the owner passes null. Sellers must follow SELLER_FLOW; cancel/return always needs a reason.
 */
function updateSubOrderStatus_(orderId, newStatus, reason, actor, onlySellerId) {
  orderId = String(orderId || "");
  newStatus = String(newStatus || "");
  reason = clean_(reason, 200);
  if (!orderId) throw new Error("order_id required");
  if (ALL_STATUSES.indexOf(newStatus) < 0) throw new Error("Invalid status");
  if ((newStatus === "cancelled" || newStatus === "returned") && !reason) throw new Error("A reason is required");
  return withLock_(function () {
    var rows = readObjects_("Orders");
    var row = null;
    for (var i = 0; i < rows.length; i++) if (String(rows[i].order_id) === orderId) { row = rows[i]; break; }
    if (!row || (onlySellerId && String(row.seller_id) !== String(onlySellerId))) throw new Error("Order not found");
    var current = String(row.seller_status || row.status || "new");
    if (onlySellerId && (SELLER_FLOW[current] || []).indexOf(newStatus) < 0) {
      throw new Error("Can't change " + current + " to " + newStatus);
    }
    var note = "[" + nowStamp_() + "] " + actor + ": " + current + " → " + newStatus + (reason ? " (" + reason + ")" : "");
    var update = { seller_status: newStatus, status: newStatus, notes: row.notes ? row.notes + " | " + note : note };
    if (newStatus === "delivered") update.delivered_at = new Date().toISOString();
    setCells_("Orders", row._row, update);
    return { ok: true, order_id: orderId, status: newStatus };
  });
}

function computeStats_() {
  var orders = listOrders_();
  var parents = {};
  var byStatus = {};
  var bySource = {};
  var today = today_();
  var todayCount = 0;
  orders.forEach(function (o) {
    var st = o.seller_status || o.status || "unknown";
    byStatus[st] = (byStatus[st] || 0) + 1;
    var pid = o.parent_order_id || o.order_id;
    if (!parents[pid]) {
      parents[pid] = true;
      var src = o.utm_source || "(none)";
      bySource[src] = (bySource[src] || 0) + 1;
      var day = o.recorded_at ? Utilities.formatDate(new Date(o.recorded_at), "Asia/Karachi", "yyyy-MM-dd") : "";
      if (day === today) todayCount++;
    }
  });
  var pendingParents = countPendingNotifyParents_();
  return {
    total: Object.keys(parents).length, sub_orders: orders.length, today: todayCount, byStatus: byStatus, bySource: bySource,
    pending_notify_parents: pendingParents, last_worker_run: prop_("last_worker_run", ""),
  };
}
