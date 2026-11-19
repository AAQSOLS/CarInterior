using System.Text.Json.Serialization;

namespace CarInterior.Infrastructure.Catalog;

public sealed class SellerJsonDto
{
    [JsonPropertyName("seller_id")]
    public string SellerId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("slug")]
    public string Slug { get; set; } = "";

    [JsonPropertyName("city")]
    public string City { get; set; } = "";

    [JsonPropertyName("area")]
    public string Area { get; set; } = "";

    [JsonPropertyName("address")]
    public string Address { get; set; } = "";

    [JsonPropertyName("hours")]
    public string Hours { get; set; } = "";

    [JsonPropertyName("facebook_url")]
    public string FacebookUrl { get; set; } = "";

    [JsonPropertyName("public_whatsapp")]
    public string PublicWhatsapp { get; set; } = "";

    [JsonPropertyName("consent_on_file")]
    public bool ConsentOnFile { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "active";
}

public sealed class ProductJsonDto
{
    [JsonPropertyName("sku")]
    public string Sku { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("brand")]
    public string Brand { get; set; } = "";

    [JsonPropertyName("seller_id")]
    public string SellerId { get; set; } = "";

    [JsonPropertyName("category")]
    public string Category { get; set; } = "";

    [JsonPropertyName("socket")]
    public string Socket { get; set; } = "";

    [JsonPropertyName("tier")]
    public string Tier { get; set; } = "";

    [JsonPropertyName("price")]
    public int Price { get; set; }

    [JsonPropertyName("images")]
    public string[] Images { get; set; } = [];

    [JsonPropertyName("specs")]
    public string[] Specs { get; set; } = [];

    [JsonPropertyName("cars")]
    public string Cars { get; set; } = "";

    [JsonPropertyName("active")]
    public bool? Active { get; set; }
}