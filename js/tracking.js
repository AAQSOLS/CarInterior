(function () {
  const cfg = window.CarInteriorConfig || {};
  const STORAGE_AFF = "ci_affiliate";
  const STORAGE_UTM = "ci_utm";

  function nextOrderId() {
    const prefix = (cfg.orderIdPrefix || "CIPK").replace(/[^A-Z0-9-]/gi, "").slice(0, 12) || "CIPK";
    const d = new Date();
    const pad = (n) => String(n).padStart(2, "0");
    const stamp = `${String(d.getFullYear()).slice(2)}${pad(d.getMonth() + 1)}${pad(d.getDate())}-${pad(d.getHours())}${pad(d.getMinutes())}${pad(d.getSeconds())}`;
    const rand = Math.random().toString(36).slice(2, 6).toUpperCase();
    return `${prefix}-${stamp}-${rand}`;
  }

  function getAffiliate() {
    try {
      return sessionStorage.getItem(STORAGE_AFF) || localStorage.getItem(STORAGE_AFF) || "";
    } catch {
      return "";
    }
  }

  function captureMarketingParams() {
    const params = new URLSearchParams(window.location.search);
    const affParams = cfg.affiliateParams || ["ref", "aff"];
    let affiliate = "";
    for (const p of affParams) {
      const v = params.get(p);
      if (v && v.trim()) {
        affiliate = v.trim().slice(0, 64);
        break;
      }
    }
    const utm = {
      source: params.get("utm_source") || "",
      medium: params.get("utm_medium") || "",
      campaign: params.get("utm_campaign") || "",
      content: params.get("utm_content") || "",
    };
    const fbclid = params.get("fbclid") || "";
    if (fbclid) {
      try {
        sessionStorage.setItem("ci_fbclid", fbclid);
      } catch (_) {}
    }
    if (affiliate) {
      try {
        localStorage.setItem(STORAGE_AFF, affiliate);
        sessionStorage.setItem(STORAGE_AFF, affiliate);
      } catch (_) {}
    }
    if (cfg.trackUtm && (utm.source || utm.campaign)) {
      try {
        localStorage.setItem(STORAGE_UTM, JSON.stringify(utm));
      } catch (_) {}
    }
    if (!affiliate && cfg.trackUtm && utm.campaign && !getAffiliate()) {
      try {
        localStorage.setItem(STORAGE_AFF, `utm:${utm.campaign}`.slice(0, 64));
      } catch (_) {}
    }
  }

  function initMetaPixel() {
    const id = (cfg.metaPixelId || "").trim();
    if (!id || typeof window.fbq === "function") return;

    !(function (f, b, e, v, n, t, s) {
      if (f.fbq) return;
      n = f.fbq = function () {
        n.callMethod ? n.callMethod.apply(n, arguments) : n.queue.push(arguments);
      };
      if (!f._fbq) f._fbq = n;
      n.push = n;
      n.loaded = !0;
      n.version = "2.0";
      n.queue = [];
      t = b.createElement(e);
      t.async = !0;
      t.src = v;
      s = b.getElementsByTagName(e)[0];
      s.parentNode.insertBefore(t, s);
    })(window, document, "script", "https://connect.facebook.net/en_US/fbevents.js");

    window.fbq("init", id);
    window.fbq("track", "PageView");
  }

  function initGoogleTag() {
    const id = (cfg.googleAdsId || "").trim();
    if (!id) return;
    const s = document.createElement("script");
    s.async = true;
    s.src = `https://www.googletagmanager.com/gtag/js?id=${encodeURIComponent(id)}`;
    document.head.appendChild(s);
    window.dataLayer = window.dataLayer || [];
    window.gtag = window.gtag || function () { window.dataLayer.push(arguments); };
    window.gtag("js", new Date());
    window.gtag("config", id);
  }

  function initVercelAnalytics() {
    // Vercel Web Analytics (free on Hobby): page views + referrers, no cookies. Only on the live site.
    if (!/(^|\.)carinterior\.pk$/.test(window.location.hostname)) return;
    if (document.querySelector('script[src="/_vercel/insights/script.js"]')) return;
    window.va = window.va || function () { (window.vaq = window.vaq || []).push(arguments); };
    const s = document.createElement("script");
    s.defer = true;
    s.src = "/_vercel/insights/script.js";
    document.head.appendChild(s);
  }

  function metaTrack(event, params) {
    const id = (cfg.metaPixelId || "").trim();
    if (!id || typeof window.fbq !== "function") return;
    window.fbq("track", event, params || {});
  }

  function metaTrackCustom(name, params) {
    const id = (cfg.metaPixelId || "").trim();
    if (!id || typeof window.fbq !== "function") return;
    window.fbq("trackCustom", name, params || {});
  }

  /** WhatsApp / analytics stub only — checkout POST lives in index.html. No local PII storage. */
  function logOrder(row) {
    return row;
  }

  function buildWhatsAppUrl(message) {
    const phone = (cfg.whatsappE164 || "").replace(/\D/g, "");
    if (!phone) return "";
    return `https://wa.me/${phone}?text=${encodeURIComponent(message)}`;
  }

  function appendOrderMeta(baseText, orderId) {
    const aff = getAffiliate();
    let lines = baseText;
    lines += `\n\n— CarInterior.pk`;
    lines += `\nRef: ${orderId}`;
    if (aff) lines += `\nAffiliate: ${aff}`;
    return lines;
  }

  function handleWhatsAppOrder(el) {
    const product = el.getAttribute("data-product") || el.getAttribute("data-order-product") || "";
    const sku = el.getAttribute("data-sku") || "";
    const price = el.getAttribute("data-price") || "";
    const car = el.getAttribute("data-car") || "";
    const preset = el.getAttribute("data-wa-text") || "";

    const orderId = nextOrderId();
    let text = preset || "Assalam o Alaikum, I want to order from CarInterior.pk.";
    if (product) text += `\nProduct: ${product}`;
    if (car) text += `\nCar: ${car}`;
    if (sku) text += `\nSKU: ${sku}`;
    if (price) text += `\nPrice (COD): Rs ${price}`;

    text = appendOrderMeta(text, orderId);

    const value = price ? parseFloat(price) : undefined;
    metaTrack("Contact", {
      content_name: product || "WhatsApp order",
      content_ids: sku ? [sku] : undefined,
      value,
      currency: "PKR",
    });
    metaTrackCustom("WhatsAppOrderIntent", {
      order_ref: orderId,
      product,
      sku,
      car,
      affiliate: getAffiliate(),
    });

    logOrder({
      order_id: orderId,
      status: "whatsapp_started",
      channel: "whatsapp",
      product,
      sku,
      car_model: car,
      price_pkr: price,
      notes: "User opened WhatsApp",
    });

    return buildWhatsAppUrl(text);
  }

  function wireWhatsAppLinks() {
    document.querySelectorAll("[data-wa-order]").forEach((el) => {
      el.addEventListener("click", (e) => {
        e.preventDefault();
        const url = handleWhatsAppOrder(el);
        metaTrackCustom("WhatsAppClick", {
          product: el.getAttribute("data-product") || "",
        });
        if (url) window.open(url, "_blank", "noopener,noreferrer");
      });
    });

    document.querySelectorAll('a[href*="wa.me"]:not([data-wa-order])').forEach((el) => {
      if (el.hasAttribute("data-wa-wired")) return;
      el.setAttribute("data-wa-wired", "1");
      el.addEventListener("click", () => {
        metaTrack("Contact");
      });
    });
  }

  window.CarInteriorTracking = {
    nextOrderId,
    logOrder,
    metaTrack,
    metaTrackCustom,
    buildWhatsAppUrl,
    getAffiliate,
  };

  captureMarketingParams();
  initMetaPixel();
  initGoogleTag();
  initVercelAnalytics();
  document.addEventListener("DOMContentLoaded", wireWhatsAppLinks);
})();