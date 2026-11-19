namespace CarInterior.Domain.Entities;

public class Order
{
    public string Id { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string City { get; set; } = "";
    public string Address { get; set; } = "";
    public string CarModel { get; set; } = "";
    public string PaymentMethod { get; set; } = "COD";
    public int Subtotal { get; set; }
    public int DeliveryTotal { get; set; }
    public int Total { get; set; }
    public string UtmSource { get; set; } = "";
    public string Affiliate { get; set; } = "";
    public string Fbclid { get; set; } = "";
    public string PageUrl { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<SubOrder> SubOrders { get; set; } = [];
    public ICollection<OutboxNotification> OutboxNotifications { get; set; } = [];
}