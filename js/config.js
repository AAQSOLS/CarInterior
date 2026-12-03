/**
 * CarInterior.pk — production config (edit before deploy)
 *
 * PUBLIC FILE: every visitor can read it. Never put passwords, PINs or secret keys here.
 * - Admin/seller panel: panel.carinterior.pk (served by the API; logins there, never in this file).
 * - Safepay: online payment is disabled in the storefront until a server-side checkout session +
 *   verified webhook exist. Any Safepay key previously in this file should be confirmed public or rotated.
 */
window.CarInteriorConfig = {
  siteUrl: "https://www.carinterior.pk",
  email: "info@carinterior.pk",
  city: "Rawalpindi",
  supportEmail: "info@carinterior.pk",

  /**
   * Backend API base (ASP.NET Core, BACKEND-SPEC.md §4), no trailing slash: "https://api.carinterior.pk/api/v1".
   * Local dev: "http://127.0.0.1:5077/api/v1". Empty = no order API: checkout offers "Order on WhatsApp" to
   * whatsappE164 below (on localhost and 127.0.0.1 it shows the email hand-off instead, for testing); with no
   * whatsappE164 either, checkout shows "temporarily unavailable" + the email hand-off.
   */
  apiBaseUrl: "https://api.carinterior.pk/api/v1",

  /** Cloudflare Turnstile SITE key (public). Empty = no widget. The SECRET key goes only in the API's Turnstile__SecretKey. */
  turnstileSiteKey: "",

  /* Payment: cash on delivery only (owner decision 4). There is no online-payment switch: card or wallet payment needs a
     server-side checkout and a verified webhook first. */
  /** Delivery fee per shop in the cart (each shop sends its own parcel), unless that shop's items reach
   *  freeDeliveryFromPerSeller. Must match Orders:DeliveryFeePerSeller in the API appsettings. */
  codDeliveryFee: 250,
  /** Per shop: free delivery when that shop's items total at least this (0 = never free). Must match
   *  Orders:FreeDeliveryFromPerSeller in the API. */
  freeDeliveryFromPerSeller: 3000,

  /**
   * CarInterior.pk's own business WhatsApp (digits only, format 92XXXXXXXXXX) for the "Ask the shop on WhatsApp"
   * button when a seller has no public number. Public by design — only set a number meant for customers.
   * Empty = button hidden unless the seller agreed to publish theirs (public_whatsapp in data/sellers.json).
   */
  whatsappE164: "923120506070",

  metaPixelId: "2181646119125332",
  ga4Id: "",
  googleAdsId: "AW-655696477",

  affiliateParams: ["ref", "aff", "affiliate"],
  trackUtm: true,
  orderIdPrefix: "CIPK",

  /** Verified partner shop (today every product ships from this Saddar shop) */
  primarySeller: "Hasnain Auto Decoration",
  primarySellerShort: "Hasnain Auto Decoration (Azhar Shaheed Market, Rawalpindi)",
  primarySellerAddress: "1st Floor, Azhar Shaheed Auto Market, Kashmir Road, Saddar, Rawalpindi 46000",
  primarySellerHours: "Mon–Sun 10:00 AM – 8:00 PM",
  primarySellerFacebook: "https://www.facebook.com/Hasnain-Auto-Decoration-Accesories-851717771691263/",
};
