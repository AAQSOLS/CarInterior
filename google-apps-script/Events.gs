/**
 * Anonymous interest tracking, aggregated per SKU per day in the Events tab.
 * Stores no personal data: no IP, no user agent, no customer fields.
 *
 * MP-025: counters live in CacheService (not Script Properties), flushed every 5 min.
 */

var EVENT_COLUMNS = {
  product_view: "views",
  add_to_cart: "add_to_cart",
  checkout_started: "checkout_started",
  whatsapp_click: "whatsapp_clicks",
};
var EVENTS_PER_SESSION = 150;
var EVENTS_GLOBAL_PER_HOUR = 1500;
var EVENTS_MAX_PER_SKU_DAY = 500;
var EVENT_CACHE_TTL = 21600;

function catalogHas_(sku) {
  return Object.prototype.hasOwnProperty.call(CATALOG, sku);
}

function eventColumn_(event) {
  if (!Object.prototype.hasOwnProperty.call(EVENT_COLUMNS, String(event || ""))) return "";
  return EVENT_COLUMNS[String(event || "")];
}

function trackEvent_(data) {
  var col = eventColumn_(data.event);
  var sku = String(data.sku || "");
  if (!col || !catalogHas_(sku)) return { ok: false };
  var cat = CATALOG[sku];
  var sid = String(data.sid || "").replace(/[^A-Za-z0-9]/g, "").substring(0, 40);
  if (sid.length < 12) return { ok: false };
  try {
    rateLimit_("evs_" + sid, EVENTS_PER_SESSION, 21600, "limit");
    rateLimit_("evg_" + Utilities.formatDate(new Date(), "Asia/Karachi", "yyyyMMddHH"), EVENTS_GLOBAL_PER_HOUR, 3600, "limit");
  } catch (e) {
    return { ok: true, counted: false };
  }
  var day = today_();
  var cache = CacheService.getScriptCache();
  var dedupeKey = "evd_" + sid + "_" + col + "_" + sku + "_" + day;
  if (cache.get(dedupeKey)) return { ok: true, counted: false };
  cache.put(dedupeKey, "1", EVENT_CACHE_TTL);
  if (eventSkuDayTotal_(day, sku) >= EVENTS_MAX_PER_SKU_DAY) return { ok: true, counted: false };
  bumpEventBuffer_(day, sku, cat.seller_id, col, 1);
  return { ok: true, counted: true };
}

function bumpEventBuffer_(day, sku, sellerId, column, n) {
  var cache = CacheService.getScriptCache();
  var d = day.replace(/-/g, "");
  var bufKey = "evbuf|" + d + "|" + sku + "|" + column;
  var totKey = "evsku|" + d + "|" + sku;
  cache.put(bufKey, String(parseInt(cache.get(bufKey) || "0", 10) + n), EVENT_CACHE_TTL);
  cache.put(totKey, String(parseInt(cache.get(totKey) || "0", 10) + n), EVENT_CACHE_TTL);
  cache.put("evmeta|" + d + "|" + sku, String(sellerId || ""), EVENT_CACHE_TTL);
  var idxKey = "evidx|" + d;
  var idx = [];
  try { idx = JSON.parse(cache.get(idxKey) || "[]"); } catch (e) { idx = []; }
  if (idx.indexOf(bufKey) < 0) {
    idx.push(bufKey);
    cache.put(idxKey, JSON.stringify(idx), EVENT_CACHE_TTL);
  }
  var active = [];
  try { active = JSON.parse(cache.get("evidx_active") || "[]"); } catch (e2) { active = []; }
  if (active.indexOf(d) < 0) {
    active.push(d);
    cache.put("evidx_active", JSON.stringify(active.slice(-5)), EVENT_CACHE_TTL);
  }
}

function eventSkuDayTotal_(day, sku) {
  var cache = CacheService.getScriptCache();
  return parseInt(cache.get("evsku|" + day.replace(/-/g, "") + "|" + sku) || "0", 10);
}

function recordOrderEvents_(lines) {
  var day = today_();
  lines.forEach(function (l) {
    if (catalogHas_(l.sku)) bumpEventBuffer_(day, l.sku, l.seller_id, "orders", 1);
  });
}

function flushEventBufferToSheet(e) {
  if (!backgroundJobAuthorized_(e)) return;
  withLock_(function () { flushEventBufferCore_(); });
}

function flushEventBufferCore_() {
  var cache = CacheService.getScriptCache();
  var days = [];
  try { days = JSON.parse(cache.get("evidx_active") || "[]"); } catch (e) { days = []; }
  var todayCompact = today_().replace(/-/g, "");
  if (days.indexOf(todayCompact) < 0) days.push(todayCompact);
  days.forEach(function (d) {
    var dayIso = d.replace(/^(\d{4})(\d{2})(\d{2})$/, "$1-$2-$3");
    var idx = [];
    try { idx = JSON.parse(cache.get("evidx|" + d) || "[]"); } catch (e2) { idx = []; }
    idx.forEach(function (bufKey) {
      var n = parseInt(cache.get(bufKey) || "0", 10);
      if (n < 1) return;
      var parts = bufKey.split("|");
      var sku = parts[2];
      var column = parts[3];
      var sellerId = cache.get("evmeta|" + d + "|" + sku) || (catalogHas_(sku) ? CATALOG[sku].seller_id : "");
      incrementEventSheet_(dayIso, sku, sellerId, column, n);
      cache.remove(bufKey);
    });
    cache.remove("evidx|" + d);
  });
  cache.put("evidx_active", JSON.stringify([todayCompact]), EVENT_CACHE_TTL);
}

function incrementEventSheet_(day, sku, sellerId, column, n) {
  var sheet = sheet_("Events");
  var h = headers_(sheet);
  var cDate = h.indexOf("date"), cSku = h.indexOf("sku"), cCol = h.indexOf(column);
  if (cDate < 0 || cSku < 0 || cCol < 0) throw new Error("Events tab headers missing (run setupSheets)");
  var last = sheet.getLastRow();
  var from = Math.max(2, last - 600);
  if (last >= 2) {
    var vals = sheet.getRange(from, 1, last - from + 1, h.length).getValues();
    for (var i = vals.length - 1; i >= 0; i--) {
      if (String(cellOut_(vals[i][cDate])).substring(0, 10) === day && String(vals[i][cSku]) === sku) {
        var cell = sheet.getRange(from + i, cCol + 1);
        cell.setValue(Number(cell.getValue() || 0) + n);
        return;
      }
    }
  }
  var row = { date: day, sku: sku, seller_id: sellerId, views: 0, add_to_cart: 0, checkout_started: 0, orders: 0, whatsapp_clicks: 0 };
  row[column] = n;
  appendObjects_("Events", [row]);
}

function incrementEvent_(day, sku, sellerId, column, n) {
  bumpEventBuffer_(day, sku, sellerId, column, n);
}

function backgroundJobAuthorized_(e) {
  try {
    var active = Session.getActiveUser().getEmail();
    if (active && active === Session.getEffectiveUser().getEmail()) return true;
  } catch (err) {}
  if (e && e.triggerUid) {
    var triggers = ScriptApp.getProjectTriggers();
    for (var i = 0; i < triggers.length; i++) {
      try {
        if (triggers[i].getUniqueId && triggers[i].getUniqueId() === e.triggerUid) return true;
      } catch (err2) {}
    }
  }
  return false;
}

function sendDailyDigests(e) {
  if (!backgroundJobAuthorized_(e)) return;
  if (Number(Utilities.formatDate(new Date(), "Asia/Karachi", "H")) < 21) return;
  withLock_(function () {
    flushEventBufferCore_();
    sendDailyDigestsCore_();
  });
}

function sendDailyDigestsCore_() {
  var day = today_();
  var props = PropertiesService.getScriptProperties();
  var stats = {};
  readObjects_("Events").forEach(function (ev) {
    if (String(ev.date).substring(0, 10) !== day) return;
    var s = stats[ev.seller_id] || (stats[ev.seller_id] = { views: 0, add_to_cart: 0, orders: 0, whatsapp_clicks: 0, top: null });
    s.views += Number(ev.views || 0);
    s.add_to_cart += Number(ev.add_to_cart || 0);
    s.orders += Number(ev.orders || 0);
    s.whatsapp_clicks += Number(ev.whatsapp_clicks || 0);
    if (!s.top || Number(ev.views || 0) > s.top.views) s.top = { sku: ev.sku, views: Number(ev.views || 0) };
  });
  getSellers_().forEach(function (seller) {
    var s = stats[seller.seller_id];
    if (seller.status !== "active" || !s || (s.views + s.add_to_cart + s.orders + s.whatsapp_clicks) === 0) return;
    var sentKey = "digest_" + seller.seller_id + "_" + day.replace(/-/g, "");
    if (props.getProperty(sentKey)) return;
    var topName = s.top ? ((catalogHas_(s.top.sku) ? CATALOG[s.top.sku].name : s.top.sku)) : "-";
    var status = waSendSeller_(seller.whatsapp_e164, "daily_interest_digest", [
      "(approx.) " + s.views, s.add_to_cart, s.orders, topName,
    ]);
    if (status !== "sent" && seller.email) {
      var mailed = sendSellerEmail_(seller.email, "Today on CarInterior.pk (approximate)",
        "Today on CarInterior.pk (approximate): " + s.views + " people viewed your products, " + s.add_to_cart +
        " added to cart, " + s.orders + " orders, " + s.whatsapp_clicks + " WhatsApp enquiries. Most viewed: " + topName + ".");
      status += mailed ? " · emailed" : "";
    }
    if (status === "sent" || String(status).indexOf("emailed") >= 0) {
      props.setProperty(sentKey, status);
    }
  });
  props.getKeys().forEach(function (k) {
    if (k.indexOf("digest_") === 0 && k.slice(-8) !== day.replace(/-/g, "")) props.deleteProperty(k);
  });
}

var WORKER_RUNNING_KEY = "worker_running";
var WORKER_RUNNING_TTL = 360;

function tryBeginBackgroundWorker_() {
  var cache = CacheService.getScriptCache();
  if (cache.get(WORKER_RUNNING_KEY)) return false;
  cache.put(WORKER_RUNNING_KEY, String(Date.now()), WORKER_RUNNING_TTL);
  return true;
}

function endBackgroundWorker_() {
  try { CacheService.getScriptCache().remove(WORKER_RUNNING_KEY); } catch (e) {}
}

function runBackgroundJobs(e) {
  if (!backgroundJobAuthorized_(e)) return;
  if (!tryBeginBackgroundWorker_()) return;
  try {
    try { withLock_(function () { flushEventBufferCore_(); }); } catch (err) {}
    try { processPendingNotifications_(NOTIFY_WORK_BUDGET_MS); } catch (err2) {}
    try { withLock_(function () { recordWorkerHeartbeat_(); }); } catch (err3) {}
  } finally {
    endBackgroundWorker_();
  }
}

function installDigestTrigger() {
  editorOnly_();
  ScriptApp.getProjectTriggers().forEach(function (t) {
    var fn = t.getHandlerFunction();
    if (fn === "sendDailyDigests" || fn === "runBackgroundJobs" || fn === "flushEventBufferToSheet") ScriptApp.deleteTrigger(t);
  });
  ScriptApp.newTrigger("sendDailyDigests").timeBased().atHour(21).everyDays(1).inTimezone("Asia/Karachi").create();
  ScriptApp.newTrigger("runBackgroundJobs").timeBased().everyMinutes(5).create();
  return "Triggers: daily digest ~9 PM PKT, background jobs every 5 min (notifications + event flush)";
}