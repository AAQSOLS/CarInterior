/**
 * Server functions for Admin.html (owner, ADMIN_TOKEN) and Seller.html (seller panel token).
 * Every function re-checks the token server-side; the HTML pages are never trusted.
 */

// ---------------------------------------------------------------- auth

function requireAdmin_(token) {
  var expected = prop_("ADMIN_TOKEN");
  if (!expected || expected.length < 32) throw new Error("Unauthorized");
  var cache = CacheService.getScriptCache();
  if (cache.get("admin_cooldown")) throw new Error("Unauthorized");
  if (String(token || "") !== expected) {
    var n = parseInt(cache.get("admin_fail") || "0", 10) + 1;
    cache.put("admin_fail", String(n), 3600);
    if (n >= 20) cache.put("admin_cooldown", "1", 60);
    throw new Error("Unauthorized");
  }
  cache.remove("admin_fail");
}

function sha256Hex_(s) {
  return Utilities.computeDigest(Utilities.DigestAlgorithm.SHA_256, String(s), Utilities.Charset.UTF_8)
    .map(function (b) { return ("0" + ((b + 256) % 256).toString(16)).slice(-2); })
    .join("");
}

function newPanelToken_() {
  return (Utilities.getUuid() + Utilities.getUuid()).replace(/-/g, "");
}

/** Returns the seller row for a panel token. Paused sellers and unknown tokens are refused. */
function requireSeller_(token) {
  token = String(token || "");
  if (token.length < 32) throw new Error("Unauthorized");
  var hash = sha256Hex_(token);
  var sellers = getSellers_();
  for (var i = 0; i < sellers.length; i++) {
    if (sellers[i].panel_token_hash && String(sellers[i].panel_token_hash) === hash) {
      if (sellers[i].status !== "active") throw new Error("Unauthorized");
      return sellers[i];
    }
  }
  throw new Error("Unauthorized");
}

// ---------------------------------------------------------------- seller panel

function sellerLogin(token) {
  var s = requireSeller_(token);
  return { seller_id: s.seller_id, name: s.name };
}

function sellerOrders(token) {
  var s = requireSeller_(token);
  return listOrders_().filter(function (o) { return String(o.seller_id) === String(s.seller_id); }).map(function (o) {
    var items = [];
    try { items = JSON.parse(o.items_json); } catch (e) {}
    return {
      order_id: o.order_id, parent_order_id: o.parent_order_id, recorded_at: o.recorded_at,
      status: o.seller_status || o.status, customer_name: o.customer_name, customer_phone: o.customer_phone,
      customer_city: o.customer_city, customer_address: o.customer_address, car_model: o.car_model,
      items: items, subtotal: o.subtotal, shipping: o.shipping, total: o.total, payment_method: o.payment_method,
      notes: o.notes, next: SELLER_FLOW[o.seller_status || o.status || "new"] || [],
    };
  });
}

function sellerUpdateStatus(token, orderId, status, reason) {
  var s = requireSeller_(token);
  return updateSubOrderStatus_(orderId, status, reason, "seller " + s.seller_id, s.seller_id);
}

// ---------------------------------------------------------------- owner admin

function adminList(token) {
  requireAdmin_(token);
  return listOrders_().map(function (o) { delete o._row; return o; });
}

function adminStats(token) {
  requireAdmin_(token);
  return computeStats_();
}

function adminUpdateStatus(token, orderId, status, notes) {
  requireAdmin_(token);
  return updateSubOrderStatus_(orderId, status, notes, "owner", null);
}

function adminSellers(token) {
  requireAdmin_(token);
  return getSellers_().map(function (s) {
    var out = {};
    TABS.Sellers.forEach(function (k) { if (k !== "panel_token_hash") out[k] = s[k]; });
    out.has_token = Boolean(s.panel_token_hash);
    return out;
  });
}

function nextSellerId_(sellers) {
  var max = 0;
  sellers.forEach(function (s) {
    var m = /^S(\d+)$/.exec(String(s.seller_id));
    if (m) max = Math.max(max, parseInt(m[1], 10));
  });
  return "S" + ("00" + (max + 1)).slice(-3);
}

/** Adds (no seller_id) or updates a seller. Tokens are handled only by adminRegenerateSellerToken. */
function adminSaveSeller(token, input) {
  requireAdmin_(token);
  input = input || {};
  var wa = String(input.whatsapp_e164 || "").replace(/\D/g, "");
  if (wa && !/^92\d{10}$/.test(wa)) throw new Error("WhatsApp must be 92XXXXXXXXXX (digits only)");
  var status = input.status === "paused" ? "paused" : "active";
  var commission = Number(input.commission_pct || 0);
  if (!(commission >= 0 && commission <= 50)) throw new Error("commission_pct must be 0–50");
  var fields = {
    name: clean_(input.name, 80), whatsapp_e164: wa, email: clean_(input.email, 120),
    city: clean_(input.city, 60), address: clean_(input.address, 200), status: status, commission_pct: commission,
  };
  if (!fields.name) throw new Error("Name is required");
  return withLock_(function () {
    var sellers = getSellers_();
    var id = String(input.seller_id || "");
    if (!id) {
      id = nextSellerId_(sellers);
      fields.seller_id = id;
      fields.created_at = new Date().toISOString();
      appendObjects_("Sellers", [fields]);
      return { ok: true, seller_id: id, created: true };
    }
    var row = sellers.filter(function (s) { return String(s.seller_id) === id; })[0];
    if (!row) throw new Error("Seller not found");
    setCells_("Sellers", row._row, fields);
    return { ok: true, seller_id: id, created: false };
  });
}

/** Creates a new panel token, stores only its SHA-256 hash, and returns the plain token once. */
function adminRegenerateSellerToken(token, sellerId) {
  requireAdmin_(token);
  return withLock_(function () {
    var row = getSellers_().filter(function (s) { return String(s.seller_id) === String(sellerId); })[0];
    if (!row) throw new Error("Seller not found");
    var plain = newPanelToken_();
    setCells_("Sellers", row._row, { panel_token_hash: sha256Hex_(plain) });
    return { ok: true, seller_id: row.seller_id, token: plain };
  });
}

function adminApplications(token) {
  requireAdmin_(token);
  return readObjects_("Applications").reverse().map(function (a) { delete a._row; return a; });
}

/** Approve creates the Sellers row + panel token (returned once). Products are still added via data/products.json. */
function adminDecideApplication(token, applicationId, decision) {
  requireAdmin_(token);
  if (decision !== "approved" && decision !== "rejected") throw new Error("Invalid decision");
  var app = readObjects_("Applications").filter(function (a) { return String(a.application_id) === String(applicationId); })[0];
  if (!app) throw new Error("Application not found");
  if (app.status !== "new") throw new Error("Already " + app.status);
  setCells_("Applications", app._row, { status: decision });
  if (decision === "rejected") return { ok: true, status: decision };
  var phone = String(app.contact_phone || "");
  var created = adminSaveSeller(token, {
    name: app.shop_name, city: app.city, address: app.area, status: "active",
    whatsapp_e164: /^03\d{9}$/.test(phone) ? "92" + phone.substring(1) : "",
  });
  var t = adminRegenerateSellerToken(token, created.seller_id);
  return { ok: true, status: decision, seller_id: created.seller_id, token: t.token };
}

function adminInterest(token, days) {
  requireAdmin_(token);
  days = Math.min(Math.max(Number(days) || 7, 1), 90);
  var since = Utilities.formatDate(new Date(Date.now() - (days - 1) * 86400000), "Asia/Karachi", "yyyy-MM-dd");
  var bySku = {};
  readObjects_("Events").forEach(function (e) {
    if (String(e.date) < since) return;
    var k = e.sku;
    if (!bySku[k]) {
      bySku[k] = { sku: k, name: (CATALOG[k] || {}).name || k, seller_id: e.seller_id,
        views: 0, add_to_cart: 0, checkout_started: 0, orders: 0, whatsapp_clicks: 0 };
    }
    ["views", "add_to_cart", "checkout_started", "orders", "whatsapp_clicks"].forEach(function (c) {
      bySku[k][c] += Number(e[c] || 0);
    });
  });
  return Object.keys(bySku).map(function (k) { return bySku[k]; }).sort(function (a, b) { return b.views - a.views; });
}

function adminSettlements(token) {
  requireAdmin_(token);
  return readObjects_("Settlements").reverse().map(function (s) { delete s._row; return s; });
}
