namespace CarInterior.Domain.Entities;

public class Seller
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string City { get; set; } = "";
    public string Area { get; set; } = "";
    public string Address { get; set; } = "";
    public string Hours { get; set; } = "";
    public string FacebookUrl { get; set; } = "";
    public string PublicWhatsapp { get; set; } = "";
    public string WhatsappE164 { get; set; } = "";
    public string Email { get; set; } = "";
    public string Status { get; set; } = "active";
    public int CommissionPct { get; set; }
    public bool ConsentOnFile { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<Product> Products { get; set; } = [];
    public ICollection<SubOrder> SubOrders { get; set; } = [];
}