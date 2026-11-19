namespace CarInterior.Domain.Entities;

public class Product
{
    public string Sku { get; set; } = "";
    public string SellerId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Category { get; set; } = "";
    public string Socket { get; set; } = "";
    public string Tier { get; set; } = "";
    public int Price { get; set; }
    public string ImagesJson { get; set; } = "[]";
    public string SpecsJson { get; set; } = "[]";
    public string Cars { get; set; } = "";
    public bool Active { get; set; } = true;

    public Seller? Seller { get; set; }
    public ICollection<OrderItem> OrderItems { get; set; } = [];
}