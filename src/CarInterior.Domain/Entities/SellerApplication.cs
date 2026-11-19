namespace CarInterior.Domain.Entities;

public class SellerApplication
{
    public long Id { get; set; }
    public string ShopName { get; set; } = "";
    public string ContactPerson { get; set; } = "";
    public string Phone { get; set; } = "";
    public string City { get; set; } = "";
    public string Area { get; set; } = "";
    public string Categories { get; set; } = "";
    public string SocialLink { get; set; } = "";
    public bool Consent { get; set; }
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}