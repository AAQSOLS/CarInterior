using System.Text.Json.Serialization;

namespace CarInterior.Infrastructure.Orders;

/// <summary>Body the storefront already sends (index.html checkout). Extra fields (action, product, sku, …) are ignored.</summary>
public sealed class OrderRequest
{
    [JsonPropertyName("order_id")] public string? OrderId { get; set; }
    [JsonPropertyName("items")] public List<OrderRequestItem>? Items { get; set; }
    [JsonPropertyName("total")] public decimal? Total { get; set; }
    [JsonPropertyName("payment_method")] public string? PaymentMethod { get; set; }
    [JsonPropertyName("customer_name")] public string? CustomerName { get; set; }
    [JsonPropertyName("customer_phone")] public string? CustomerPhone { get; set; }
    [JsonPropertyName("customer_email")] public string? CustomerEmail { get; set; }
    [JsonPropertyName("customer_city")] public string? CustomerCity { get; set; }
    [JsonPropertyName("customer_address")] public string? CustomerAddress { get; set; }
    [JsonPropertyName("car_model")] public string? CarModel { get; set; }
    [JsonPropertyName("page_url")] public string? PageUrl { get; set; }
    [JsonPropertyName("utm_source")] public string? UtmSource { get; set; }
    [JsonPropertyName("affiliate")] public string? Affiliate { get; set; }
    [JsonPropertyName("fbclid")] public string? Fbclid { get; set; }
    // Honeypots: real customers never fill these.
    [JsonPropertyName("website")] public string? Website { get; set; }
    [JsonPropertyName("hp_website")] public string? HpWebsite { get; set; }
    [JsonPropertyName("company")] public string? Company { get; set; }
    [JsonPropertyName("turnstile_token")] public string? TurnstileToken { get; set; }
}

public sealed class OrderRequestItem
{
    [JsonPropertyName("sku")] public string? Sku { get; set; }
    [JsonPropertyName("qty")] public decimal? Qty { get; set; }
    [JsonPropertyName("price")] public decimal? Price { get; set; }
}

public sealed record SubOrderResponse(
    [property: JsonPropertyName("order_id")] string OrderId,
    [property: JsonPropertyName("seller_id")] string SellerId,
    [property: JsonPropertyName("seller_name")] string SellerName,
    [property: JsonPropertyName("subtotal")] int Subtotal,
    [property: JsonPropertyName("shipping")] int Shipping,
    [property: JsonPropertyName("total")] int Total);

public sealed record OrderCreatedResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("order_id")] string OrderId,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("delivery_fee_total")] int DeliveryFeeTotal,
    [property: JsonPropertyName("sub_orders")] IReadOnlyList<SubOrderResponse> SubOrders,
    [property: JsonPropertyName("duplicate_retry")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DuplicateRetry = false);

/// <summary>
/// 409 body. Each shop in the cart pays delivery_fee_per_seller, or nothing when that shop's items total at least
/// free_delivery_from_per_seller (0 = delivery is never free). total is the server's total with that rule applied.
/// </summary>
public sealed record PriceChangedResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("prices")] IReadOnlyDictionary<string, int> Prices,
    [property: JsonPropertyName("delivery_fee_per_seller")] int DeliveryFeePerSeller,
    [property: JsonPropertyName("free_delivery_from_per_seller")] int FreeDeliveryFromPerSeller,
    [property: JsonPropertyName("total")] int Total);

public sealed record ErrorResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string Error)
{
    public static ErrorResponse Of(string error) => new(false, error);
}

/// <summary>HTTP status + body. The storefront reads <c>error</c> from any status, and treats only <c>res.ok &amp;&amp; ok===true</c> as saved.</summary>
public sealed record OrderOutcome(int StatusCode, object Body)
{
    public static OrderOutcome Fail(int status, string error) => new(status, ErrorResponse.Of(error));
}

/// <summary>Messages the storefront shows as-is (its regex: ^(Too many|We are receiving|customer_|Invalid quantity|Cart is empty)).</summary>
public static class OrderErrors
{
    public const string CartEmpty = "Cart is empty";
    public const string TooManyLines = "Too many items in cart";
    public const string NameRequired = "customer_name required";
    public const string PhoneInvalid = "customer_phone must be 11 digits starting with 03";
    public const string CityRequired = "customer_city required";
    public const string AddressRequired = "customer_address required";
    public const string EmailInvalid = "customer_email is not a valid email address";
    public const string OnlinePaymentUnavailable = "online_payment_unavailable";
    public const string PerPhoneLimit = "Too many orders from this number; try again in 10 minutes";
    public const string GlobalLimit = "We are receiving a lot of orders right now; please try again shortly";
    public const string Rejected = "Rejected";
    public const string InvalidRequest = "invalid_request";
    public const string PriceChanged = "price_changed";
    public static string InvalidQuantity(string sku) => "Invalid quantity for " + sku;
    public static string UnknownSku(string sku) => "unknown_sku: " + sku;
    public static string SellerUnavailable(string sku) => "seller_unavailable: " + sku;
}
