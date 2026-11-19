/**
 * CarInterior.pk — production config (edit before deploy)
 *
 * PUBLIC FILE: every visitor can read it. Never put passwords, PINs or secret keys here.
 * - Admin: use the Apps Script admin (WEB_APP_URL?page=admin) with ADMIN_TOKEN in Script Properties.
 * - Safepay: online payment is disabled in the storefront until a server-side checkout session +
 *   verified webhook exist. Any Safepay key previously in this file should be confirmed public or rotated.
 */
window.CarInteriorConfig = {
  siteUrl: "https://carinterior.pk",
  email: "info@carinterior.pk",
  city: "Rawalpindi",
  supportEmail: "info@carinterior.pk",

  /**
   * Orders backend: Google Apps Script web app URL from google-apps-script/CarInteriorBackend.gs
   * (Deploy → Web app → Execute as Me → Anyone). Looks like https://script.google.com/macros/s/XXXX/exec
   * If empty or unreachable, checkout falls back to opening a pre-filled email to supportEmail.
   */
  /** REQUIRED for go-live — see GO-LIVE-RUNBOOK.md (Google Apps Script /exec URL). */
  ordersWebhookUrl: "",

  /** Kept for when Safepay is integrated server-side; the storefront currently ignores it (COD only). */
  enableOnlinePay: false,
  enableCOD: true,
  onlineDiscountPercent: 10,
  /** Per shop: a cart with items from 2 shops pays 2 × this. Must match COD_DELIVERY_FEE in CarInteriorBackend.gs. */
  codDeliveryFee: 250,

  /**
   * CarInterior.pk's own business WhatsApp (digits only, format 92XXXXXXXXXX) for the "Ask the shop on WhatsApp"
   * button when a seller has no public number. Public by design — only set a number meant for customers.
   * Empty = button hidden unless the seller agreed to publish theirs (public_whatsapp in data/sellers.json).
   */
  whatsappE164: "",

  metaPixelId: "",
  ga4Id: "",

  affiliateParams: ["ref", "aff", "affiliate"],
  trackUtm: true,
  orderIdPrefix: "CIPK",

  /** Verified partner — all 26 LED SKUs ship from this Saddar shop */
  primarySeller: "Hasnain Auto Decoration",
  primarySellerShort: "Hasnain Auto Decoration (Azhar Shaheed Market, Rawalpindi)",
  primarySellerAddress: "1st Floor, Azhar Shaheed Auto Market, Kashmir Road, Saddar, Rawalpindi 46000",
  primarySellerHours: "Mon–Sun 10:00 AM – 8:00 PM",
  primarySellerFacebook: "https://www.facebook.com/Hasnain-Auto-Decoration-Accesories-851717771691263/",
};
