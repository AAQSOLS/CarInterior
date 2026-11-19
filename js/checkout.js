(function () {
  const cfg = window.CarInteriorConfig || {};
  const track = window.CarInteriorTracking;

  function prefillFromQuery() {
    const p = new URLSearchParams(window.location.search);
    const product = p.get("product") || "";
    const sku = p.get("sku") || "";
    const car = p.get("car") || "";
    const price = p.get("price") || "";
    const form = document.getElementById("orderForm");
    if (!form) return;
    if (product) form.querySelector('[name="product"]').value = product;
    if (sku) form.querySelector('[name="sku"]').value = sku;
    if (car) form.querySelector('[name="car_model"]').value = car;
    if (price) form.querySelector('[name="price_pkr"]').value = price;
  }

  function getFbclid() {
    const p = new URLSearchParams(window.location.search);
    return p.get("fbclid") || "";
  }

  async function submitOrder(form) {
    const fd = new FormData(form);
    const orderId = track?.nextOrderId ? track.nextOrderId() : `CI-${Date.now()}`;
    let utm = {};
    try {
      utm = JSON.parse(localStorage.getItem("ci_utm") || "{}");
    } catch (_) {}

    const payload = {
      action: "create_order",
      order_id: orderId,
      status: "new",
      channel: "website",
      product: fd.get("product") || "",
      sku: fd.get("sku") || "",
      car_model: fd.get("car_model") || "",
      price_pkr: fd.get("price_pkr") || "",
      customer_name: fd.get("name") || "",
      customer_phone: fd.get("phone") || "",
      customer_city: fd.get("city") || "",
      customer_address: fd.get("address") || "",
      affiliate: track?.getAffiliate ? track.getAffiliate() : "",
      utm_source: utm.source || "",
      utm_medium: utm.medium || "",
      utm_campaign: utm.campaign || "",
      utm_content: utm.content || "",
      fbclid: getFbclid() || sessionStorage.getItem("ci_fbclid") || "",
      page_url: window.location.href,
      notes: fd.get("notes") || "",
    };

    if (track?.logOrder) {
      await track.logOrder(payload);
    }

    if (track?.metaTrack) {
      const val = payload.price_pkr ? parseFloat(payload.price_pkr) : undefined;
      track.metaTrack("InitiateCheckout", {
        value: val,
        currency: "PKR",
        content_name: payload.product,
        content_ids: payload.sku ? [payload.sku] : undefined,
      });
      track.metaTrack("Lead", { content_name: "cod_order_form" });
      track.metaTrackCustom("WebsiteOrder", { order_ref: orderId });
    }

    return orderId;
  }

  document.addEventListener("DOMContentLoaded", () => {
    prefillFromQuery();
    const form = document.getElementById("orderForm");
    const ok = document.getElementById("orderSuccess");
    if (!form) return;

    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      const btn = form.querySelector('button[type="submit"]');
      if (btn) btn.disabled = true;
      try {
        const orderId = await submitOrder(form);
        form.hidden = true;
        if (ok) {
          ok.hidden = false;
          ok.querySelector("[data-order-id]").textContent = orderId;
        }
      } catch (err) {
        alert("Order saved locally; if this repeats, check ordersWebhookUrl in config.js.");
        console.error(err);
      } finally {
        if (btn) btn.disabled = false;
      }
    });

    document.querySelectorAll("[data-checkout]").forEach((el) => {
      el.addEventListener("click", () => {
        const form = document.getElementById("orderForm");
        if (!form) return;
        const map = [
          ["product", "product"],
          ["sku", "sku"],
          ["car_model", "car"],
          ["price_pkr", "price"],
        ];
        map.forEach(([field, attr]) => {
          const v = el.getAttribute("data-" + attr) || el.getAttribute("data-" + field);
          if (v) {
            const input = form.querySelector('[name="' + field + '"]');
            if (input) input.value = v;
          }
        });
      });
    });
  });
})();