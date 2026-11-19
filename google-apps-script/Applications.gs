/** "Become a seller" applications → Applications tab. The owner approves them in the admin. */

function applySeller_(data) {
  rejectBots_(data);
  var app = {
    shop_name: clean_(data.shop_name, 80),
    contact_person: clean_(data.contact_person, 60),
    contact_phone: pkMobile_(data.contact_phone),
    city: clean_(data.city, 60),
    area: clean_(data.area, 120),
    categories: clean_(data.categories, 200),
    social_link: "",
    notes: clean_(data.notes, 300),
    status: "new",
  };
  if (!app.shop_name || !app.contact_person || !app.city || !app.area || !app.categories) {
    throw new Error("Please fill in all required fields");
  }
  if (!app.contact_phone) throw new Error("Mobile must be 11 digits starting with 03");
  if (data.consent !== true && data.consent !== "true") throw new Error("Please agree to be contacted");
  var link = String(data.social_link || "").trim();
  if (link) {
    if (!/^https:\/\/(www\.|m\.)?(facebook|instagram)\.com\/[^\s"'<>]{1,150}$/i.test(link)) {
      throw new Error("Social link must be an https:// Facebook or Instagram link");
    }
    app.social_link = clean_(link, 200);
  }
  rateLimit_("app_" + app.contact_phone, 1, 600, "We already received an application from this number in the last 10 minutes");
  rateLimit_("app_global_" + today_(), 50, 21600, "Applications are temporarily paused; please try again later");

  app.application_id = "APP-" + Utilities.formatDate(new Date(), "Asia/Karachi", "yyMMdd-HHmmss") + "-" + randomSuffix_(4);
  app.created_at = new Date().toISOString();
  withLock_(function () { appendObjects_("Applications", [app]); });

  sendEmail_(ownerEmail_(), "New seller application: " + app.shop_name + " (" + app.city + ")",
    "Shop: " + app.shop_name + "\nContact: " + app.contact_person + ", " + app.contact_phone + "\nCity/area: " + app.city +
    ", " + app.area + "\nCategories: " + app.categories + (app.social_link ? "\nLink: " + app.social_link : "") +
    "\n\nReview in admin: " + webAppUrl_("admin"));
  return { ok: true, application_id: app.application_id };
}
