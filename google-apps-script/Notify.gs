/**
 * Notifications: official WhatsApp Business Platform (Meta Cloud API) with email fallback.
 * No unofficial / WhatsApp Web automation: it breaks WhatsApp's terms and gets numbers banned.
 *
 * Script properties (never in repo files):
 *   WA_PHONE_NUMBER_ID   Cloud API phone number ID of the dedicated CarInterior.pk number
 *   WA_ACCESS_TOKEN      permanent system-user token
 *   WA_TEMPLATE_LANG     language code of the approved templates (default "en")
 *   OWNER_WHATSAPP_E164  owner's number, digits only, e.g. 923001234567 (optional)
 *   NOTIFY_EMAIL         owner email for order alerts + fallbacks (default info@carinterior.pk)
 *
 * Approved Utility templates:
 *   new_order_seller       {{1}} order id {{2}} shop {{3}} items {{4}} total {{5}} payment {{6}} address
 *                          {{7}} city {{8}} customer {{9}} panel link
 *   daily_interest_digest  {{1}} views {{2}} add to cart {{3}} orders {{4}} most viewed product
 */

var WA_API_VERSION = "v21.0";
/** Separate daily caps (MP-004) so one channel can't starve seller alerts. */
var CAP_WA_SELLER = 240;
var CAP_WA_OWNER = 40;
var CAP_MAIL_SELLER = 50;
var CAP_MAIL_OWNER = 15;
var NOTIFY_HOURLY_CAP = 45;

function ownerEmail_() {
  return prop_("NOTIFY_EMAIL", "info@carinterior.pk");
}

/** Daily cap per channel (MP-004). kind e.g. wa_seller, mail_owner. */
function underDailyCap_(kind, cap) {
  var props = PropertiesService.getScriptProperties();
  var day = today_().replace(/-/g, "");
  var key = "cap_" + kind + "_" + day;
  var n = parseInt(props.getProperty(key) || "0", 10);
  if (n >= cap) return false;
  props.setProperty(key, String(n + 1));
  props.getKeys().forEach(function (k) {
    if (k.indexOf("cap_" + kind + "_") === 0 && k.slice(-8) !== day) props.deleteProperty(k);
  });
  return true;
}

/** Hourly cap on outbound WhatsApp + email so scripted floods can't burn the whole day in an hour. */
function underNotifyHourlyCap_() {
  var hour = Utilities.formatDate(new Date(), "Asia/Karachi", "yyyyMMddHH");
  return underDailyCap_("notify_h_" + hour, NOTIFY_HOURLY_CAP);
}

function notifyCapOwnerOnce_(channel) {
  var props = PropertiesService.getScriptProperties();
  var key = "cap_alert_" + channel + "_" + today_().replace(/-/g, "");
  if (props.getProperty(key)) return;
  props.setProperty(key, "1");
  sendEmail_(ownerEmail_(), "[CarInterior.pk] Notification cap reached: " + channel,
    "The " + channel + " notification cap was hit today. New orders are still saved; some alerts may be delayed.\n\nAdmin: " + webAppUrl_("admin"));
}

/** WhatsApp template params can't contain newlines, tabs or 4+ spaces, and can't be empty. */
function waParam_(v) {
  var s = String(v === undefined || v === null ? "" : v).replace(/[\r\n\t]+/g, " ").replace(/ {4,}/g, "   ").trim();
  return s ? s.substring(0, 900) : "-";
}

/** Returns "sent" or "failed: <reason>". Never throws. */
function waSendTemplate_(toDigits, template, params) {
  try {
    var id = prop_("WA_PHONE_NUMBER_ID");
    var token = prop_("WA_ACCESS_TOKEN");
    var to = String(toDigits || "").replace(/\D/g, "");
    if (!id || !token) return "failed: whatsapp not configured";
    if (!to) return "failed: no whatsapp number";
    if (!underNotifyHourlyCap_()) return "failed: hourly notification cap reached";
    var res = UrlFetchApp.fetch("https://graph.facebook.com/" + WA_API_VERSION + "/" + id + "/messages", {
      method: "post",
      contentType: "application/json",
      headers: { Authorization: "Bearer " + token },
      muteHttpExceptions: true,
      payload: JSON.stringify({
        messaging_product: "whatsapp",
        to: to,
        type: "template",
        template: {
          name: template,
          language: { code: prop_("WA_TEMPLATE_LANG", "en") },
          components: [{ type: "body", parameters: params.map(function (p) { return { type: "text", text: waParam_(p) }; }) }],
        },
      }),
    });
    var code = res.getResponseCode();
    if (code >= 200 && code < 300) return "sent";
    var msg = "";
    try { msg = JSON.parse(res.getContentText()).error.message; } catch (e) { msg = "HTTP " + code; }
    return "failed: " + String(msg).substring(0, 120);
  } catch (e) {
    return "failed: " + String(e && e.message ? e.message : e).substring(0, 120);
  }
}

/** Returns true if sent. Never throws. */
function sendEmail_(to, subject, body) {
  try {
    if (!to) return false;
    if (MailApp.getRemainingDailyQuota() < 5) return false;
    if (!underNotifyHourlyCap_()) return false;
    MailApp.sendEmail(to, subject, body);
    return true;
  } catch (e) {
    return false;
  }
}

function webAppUrl_(page) {
  var base = "";
  try { base = ScriptApp.getService().getUrl() || ""; } catch (e) { base = ""; }
  return base ? base + "?page=" + page : "(open the web app with ?page=" + page + ")";
}

function itemsText_(row) {
  try {
    return JSON.parse(row.items_json).map(function (i) { return i.name + " x" + i.qty; }).join(", ");
  } catch (e) {
    return row.product;
  }
}

function money_(n) {
  return "Rs " + Number(n || 0).toLocaleString("en-US");
}

/** Only what the seller needs to deliver: name, phone, city, address, items, amount, payment method. */
function sellerOrderText_(row, sellerName) {
  return "New order " + row.order_id + " for " + sellerName + "\n\n" +
    "Items: " + itemsText_(row) + "\n" +
    "Total to collect: " + money_(row.total) + " (" + row.payment_method + ", incl. " + money_(row.shipping) + " delivery)\n" +
    "Customer: " + row.customer_name + ", " + row.customer_phone + "\n" +
    "Deliver to: " + row.customer_address + ", " + row.customer_city + "\n\n" +
    "Seller panel: " + webAppUrl_("seller");
}

/** Sends one seller WhatsApp (channel cap wa_seller) with seller email fallback (mail_seller). */
function waSendSeller_(toDigits, template, params) {
  if (!underDailyCap_("wa_seller", CAP_WA_SELLER)) {
    notifyCapOwnerOnce_("wa_seller");
    return "failed: daily seller whatsapp cap reached";
  }
  return waSendTemplate_(toDigits, template, params);
}

function waSendOwner_(toDigits, template, params) {
  if (!underDailyCap_("wa_owner", CAP_WA_OWNER)) {
    notifyCapOwnerOnce_("wa_owner");
    return "failed: daily owner whatsapp cap reached";
  }
  return waSendTemplate_(toDigits, template, params);
}

function sendSellerEmail_(to, subject, body) {
  if (!underDailyCap_("mail_seller", CAP_MAIL_SELLER)) {
    notifyCapOwnerOnce_("mail_seller");
    return false;
  }
  return sendEmail_(to, subject, body);
}

function sendOwnerEmail_(to, subject, body) {
  if (!underDailyCap_("mail_owner", CAP_MAIL_OWNER)) {
    notifyCapOwnerOnce_("mail_owner");
    return false;
  }
  return sendEmail_(to, subject, body);
}

var NOTIFY_MAX_ATTEMPTS = 3;

/** MP-030: shop is considered notified if WhatsApp succeeded or the seller got email. */
function sellerNotifyDone_(status) {
  status = String(status || "");
  if (status === "sent" || status.indexOf("sent") === 0) return true;
  return status.indexOf("emailed seller") >= 0;
}

/** Transient caps — retry later without burning attempt budget (MP-031). */
function isNotifyTransientLimit_(status) {
  return /cap reached|hourly notification cap|MailApp|quota/i.test(String(status || ""));
}

/** Permanent setup gaps — do not retry WhatsApp every 5 min (MP-033). */
function isNotifyConfigFailure_(status) {
  return /whatsapp not configured|no whatsapp number/i.test(String(status || ""));
}

function isNotifyLimitFailure_(status) {
  return isNotifyTransientLimit_(status) || isNotifyConfigFailure_(status);
}

function notifyClaimStale_(row) {
  var claimed = Date.parse(row.notify_claimed_at);
  if (isNaN(claimed)) return true;
  return Date.now() - claimed >= 10 * 60 * 1000;
}

function canTryWhatsAppForSeller_(seller) {
  if (!prop_("WA_PHONE_NUMBER_ID") || !prop_("WA_ACCESS_TOKEN")) return false;
  return !!String(seller.whatsapp_e164 || "").replace(/\D/g, "");
}

function orderNeedsNotify_(row) {
  var st = String(row.notify_status || "");
  if (/needs manual/i.test(st) || /gave up/i.test(st)) return false;
  if (sellerNotifyDone_(st)) return false;
  if (st === "pending") return true;
  if (st === "notifying") return notifyClaimStale_(row);
  if (st.indexOf("failed:") === 0) {
    if (isNotifyConfigFailure_(st)) return false;
    if (isNotifyTransientLimit_(st)) return true;
    return Number(row.notify_attempts || 0) < NOTIFY_MAX_ATTEMPTS;
  }
  return false;
}

function parentOrderIdOf_(row) {
  return String(row.parent_order_id || row.order_id);
}

/** Parent orders with at least one sub-order still waiting on seller notification. */
function pendingParentOrderIds_() {
  var seen = {};
  var out = [];
  readObjects_("Orders").forEach(function (o) {
    if (!orderNeedsNotify_(o)) return;
    var pid = parentOrderIdOf_(o);
    if (!seen[pid]) { seen[pid] = true; out.push(pid); }
  });
  return out;
}

function countPendingNotifyParents_() {
  var seen = {};
  var n = 0;
  readObjects_("Orders").forEach(function (o) {
    var pid = parentOrderIdOf_(o);
    if (seen[pid]) return;
    if (orderNeedsNotify_(o) || /needs manual/i.test(String(o.notify_status || ""))) {
      seen[pid] = true;
      n++;
    }
  });
  return n;
}

function markNotifyResult_(orderId, status, attempts) {
  var update = { notify_status: clean_(status, 300), notify_attempts: attempts };
  setCells_("Orders", findOrderRow_(orderId), update);
}

/**
 * MP-029: brief lock to claim rows, send WhatsApp/email without lock, brief lock to save status.
 */
function claimNotifyWork_(parentId) {
  return withLock_(function () {
    var rows = readObjects_("Orders").filter(function (o) { return parentOrderIdOf_(o) === String(parentId); });
    if (!rows.length) return null;
    var work = [];
    rows.forEach(function (row) {
      if (!orderNeedsNotify_(row)) return;
      work.push(row);
      setCells_("Orders", row._row, { notify_status: "notifying", notify_claimed_at: new Date().toISOString() });
    });
    return work.length ? work : null;
  });
}

function finalizeNotifyAttempt_(orderId, status, priorAttempts) {
  var attempts = Number(priorAttempts || 0);
  if (sellerNotifyDone_(status)) {
    status = status === "sent" ? "sent" : status;
  } else if (/needs manual/i.test(status)) {
    attempts += 1;
  } else if (isNotifyTransientLimit_(status)) {
    /* retry later, don't burn attempts */
  } else if (!isNotifyConfigFailure_(status)) {
    attempts += 1;
    if (attempts >= NOTIFY_MAX_ATTEMPTS) status = "failed: gave up: " + status;
  }
  withLock_(function () {
    markNotifyResult_(orderId, status, attempts);
    setCells_("Orders", findOrderRow_(orderId), { notify_claimed_at: "" });
  });
  return { status: status, attempts: attempts };
}

function notifyOwnerActionOnce_(orderId, subject, body) {
  var props = PropertiesService.getScriptProperties();
  var key = "owner_act_" + String(orderId).replace(/-/g, "");
  if (props.getProperty(key)) return false;
  var sent = sendOwnerEmail_(ownerEmail_(), subject, body);
  if (sent) props.setProperty(key, "1");
  return sent;
}

function notifySellerSubOrder_(row) {
  var priorAttempts = Number(row.notify_attempts || 0);
  var seller = getSeller_(row.seller_id) || { name: row.seller_id };
  var status;
  if (canTryWhatsAppForSeller_(seller)) {
    status = waSendSeller_(seller.whatsapp_e164, "new_order_seller", [
      row.order_id, seller.name, itemsText_(row), money_(row.total), row.payment_method,
      row.customer_address, row.customer_city, row.customer_name + " " + row.customer_phone, webAppUrl_("seller"),
    ]);
  } else {
    status = String(seller.whatsapp_e164 || "").replace(/\D/g, "") ? "failed: no whatsapp number" : "failed: whatsapp not configured";
  }
  if (status !== "sent") {
    var subject = "New CarInterior.pk order " + row.order_id + " (WhatsApp not delivered)";
    var body = sellerOrderText_(row, seller.name) + "\n\nWhatsApp status: " + status;
    var sellerMailed = seller.email ? sendSellerEmail_(seller.email, subject, body) : false;
    if (sellerMailed) {
      status = "sent · emailed seller";
    } else if (isNotifyConfigFailure_(status) || !canTryWhatsAppForSeller_(seller)) {
      notifyOwnerActionOnce_(row.order_id, "[Action needed] " + subject,
        body + "\n\nAdd seller WhatsApp/email in admin → Sellers, or configure Meta WhatsApp in Script Properties.");
      status = "failed: needs manual: " + status.replace(/^failed:\s*/, "");
    } else if (isNotifyTransientLimit_(status)) {
      status = "failed: " + status.replace(/^failed:\s*/, "");
    } else {
      status = "failed: " + status.replace(/^failed:\s*/, "") + " · seller email not sent";
      notifyOwnerActionOnce_(row.order_id, "[Action needed] " + subject, body);
    }
  }
  return finalizeNotifyAttempt_(row.order_id, status, priorAttempts);
}

function notifyOwnerForParent_(parentId) {
  var props = PropertiesService.getScriptProperties();
  var ownerKey = "ownot_" + String(parentId).replace(/-/g, "");
  if (props.getProperty(ownerKey)) return;
  var fresh = readObjects_("Orders").filter(function (o) { return parentOrderIdOf_(o) === String(parentId); });
  if (fresh.some(orderNeedsNotify_)) return;

  var total = fresh.reduce(function (s, r) { return s + Number(r.total || 0); }, 0);
  var first = fresh[0];
  var shops = fresh.map(function (r) { return (SELLER_NAMES[r.seller_id] || r.seller_id) + " (" + money_(r.total) + ")"; }).join(", ");
  var owner = ownerEmail_();
  var ownerPhone = prop_("OWNER_WHATSAPP_E164");
  var ownerWaStatus = "";
  if (ownerPhone) {
    ownerWaStatus = waSendOwner_(ownerPhone, "new_order_seller", [
      parentId, "CarInterior.pk owner", shops, money_(total), first.payment_method,
      first.customer_address, first.customer_city, first.customer_name + " " + first.customer_phone, webAppUrl_("admin"),
    ]);
  }
  var ownerMailed = false;
  if (ownerWaStatus !== "sent") {
    ownerMailed = sendOwnerEmail_(owner, "New order " + parentId + " — " + first.customer_name + " (" + first.customer_city + ")",
      "Order " + parentId + "\nShops: " + shops + "\nTotal: " + money_(total) + "\nCustomer: " + first.customer_name +
      ", " + first.customer_phone + ", " + first.customer_city + "\n\nAdmin: " + webAppUrl_("admin"));
  }
  if (ownerWaStatus === "sent" || ownerMailed) {
    withLock_(function () {
      props.setProperty(ownerKey, "1");
      props.getKeys().forEach(function (k) {
        if (k.indexOf("ownot_") === 0 && k !== ownerKey) props.deleteProperty(k);
      });
    });
  }
}

/** One WhatsApp per seller sub-order (email fallback), plus one owner alert per parent order. */
function notifyNewOrder_(parentId) {
  var work = claimNotifyWork_(parentId);
  if (!work) return;
  work.forEach(function (row) {
    try { notifySellerSubOrder_(row); } catch (e) {
      try { finalizeNotifyAttempt_(row.order_id, "failed: " + String(e && e.message ? e.message : e), row.notify_attempts); } catch (e2) {}
    }
  });
  try { notifyOwnerForParent_(parentId); } catch (e3) {}
}

/**
 * MP-021 / MP-022: Orders rows with notify_status pending are the queue (nothing dropped).
 * Processes every pending parent until ~maxMs elapsed (default 4 min per 5 min trigger).
 */
var NOTIFY_WORK_BUDGET_MS = 210000;

function processPendingNotifications_(maxMs) {
  maxMs = maxMs || NOTIFY_WORK_BUDGET_MS;
  var deadline = Date.now() + maxMs;
  var parents = pendingParentOrderIds_();
  for (var i = 0; i < parents.length && Date.now() < deadline; i++) {
    try { notifyNewOrder_(parents[i]); } catch (e) {}
  }
  checkStalePendingAlerts_();
}

function recordWorkerHeartbeat_() {
  PropertiesService.getScriptProperties().setProperty("last_worker_run", new Date().toISOString());
}

/** MP-023: one email per day if alerts are stuck pending > 15 minutes. */
function checkStalePendingAlerts_() {
  var staleMs = 15 * 60 * 1000;
  var now = Date.now();
  var stale = [];
  var gaveUp = [];
  readObjects_("Orders").forEach(function (o) {
    var st = String(o.notify_status || "");
  var pid = parentOrderIdOf_(o);
    if (/gave up/i.test(st) || /needs manual/i.test(st)) {
      if (gaveUp.indexOf(pid) < 0) gaveUp.push(pid);
      return;
    }
    if (st !== "pending" && st !== "notifying") return;
    var t = Date.parse(o.recorded_at);
    if (isNaN(t) || now - t < staleMs) return;
    if (stale.indexOf(pid) < 0) stale.push(pid);
  });
  if (!stale.length && !gaveUp.length) return;
  var day = today_().replace(/-/g, "");
  var props = PropertiesService.getScriptProperties();
  if (props.getProperty("stale_alert_" + day)) return;
  props.setProperty("stale_alert_" + day, "1");
  var body = "";
  if (stale.length) {
    body += stale.length + " order(s) waiting >15 min (still pending/notifying): " + stale.slice(0, 10).join(", ") + "\n\n";
  }
  if (gaveUp.length) {
    body += gaveUp.length + " order(s) marked gave up — shop may never have been alerted: " + gaveUp.slice(0, 10).join(", ") + "\n\n";
  }
  body += "Check admin → Pending alerts / Worker last ran. Confirm installDigestTrigger() created the 5-minute worker.\n\n" +
    webAppUrl_("admin");
  sendOwnerEmail_(ownerEmail_(), "[CarInterior.pk] Order alerts need attention", body);
}

function findOrderRow_(orderId) {
  var rows = readObjects_("Orders");
  for (var i = rows.length - 1; i >= 0; i--) if (String(rows[i].order_id) === String(orderId)) return rows[i]._row;
  throw new Error("Order not found");
}

/** Run from the editor to check WhatsApp setup: sends new_order_seller to OWNER_WHATSAPP_E164. */
function testWhatsAppToOwner() {
  editorOnly_();
  return waSendTemplate_(prop_("OWNER_WHATSAPP_E164"), "new_order_seller", [
    "TEST-ORDER", "CarInterior.pk test", "Y6 projector x1", "Rs 6,250", "Cash on Delivery",
    "Test address", "Rawalpindi", "Test customer 03000000000", webAppUrl_("seller"),
  ]);
}
