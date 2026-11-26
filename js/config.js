/**
 * CarInterior.pk — production config (edit before deploy)
 *
 * PUBLIC FILE: every visitor can read it. Never put passwords, PINs or secret keys here.
 * - Admin/seller panel: panel.carinterior.pk (served by the API; logins there, never in this file).
 * - Safepay: online payment is disabled in the storefront until a server-side checkout session +
 *   verified webhook exist. Any Safepay key previously in this file should be confirmed public or rotated.
 */
window.CarInteriorConfig = {
  siteUrl: "https://carinterior.pk",
  email: "info@carinterior.pk",
  city: "Rawalpindi",
  supportEmail: "info@carinterior.pk",

  /**
   * Backend API base (ASP.NET Core, BACKEND-SPEC.md §4), no trailing slash: "https://api.carinterior.pk/api/v1".
   * Local dev: "http://127.0.0.1:5077/api/v1". Empty = checkout shows "temporarily unavailable" + the email hand-off.
   */
  apiBaseUrl: "",

  /** Cloudflare Turnstile SITE key (public). Empty = no widget. The SECRET key goes only in the API's Turnstile__SecretKey. */
  turnstileSiteKey: "",

  /** Kept for when Safepay is integrated server-side; the storefront currently ignores it (COD only). */
  enableOnlinePay: false,
  enableCOD: true,
  onlineDiscountPercent: 10,
  /** Per shop: a cart with items from 2 shops pays 2 × this. Must match Orders:DeliveryFeePerSeller in the API appsettings. */
  codDeliveryFee: 250,

  /**
   * CarInterior.pk's own business WhatsApp (digits only, format 92XXXXXXXXXX) for the "Ask the shop on WhatsApp"
   * button when a seller has no public number. Public by design — only set a number meant for customers.
   * Empty = button hidden unless the seller agreed to publish theirs (public_whatsapp in data/sellers.json).
   */
  whatsappE164: "923181771714",

  metaPixelId: "2181646119125332",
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
