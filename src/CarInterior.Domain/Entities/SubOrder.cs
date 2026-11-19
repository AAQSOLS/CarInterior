namespace CarInterior.Domain.Entities;

public class SubOrder
{
    public string Id { get; set; } = "";
    public string OrderId { get; set; } = "";
    public string SellerId { get; set; } = "";
    public int Subtotal { get; set; }
    public int Shipping { get; set; }
    public int Total { get; set; }
    public string Status { get; set; } = "new";
    public string StatusReason { get; set; } = "";
    public DateTimeOffset? DeliveredAt { get; set; }

    public Order? Order { get; set; }
    public Seller? Seller { get; set; }
    public ICollection<OrderItem> Items { get; set; } = [];
    public ICollection<OutboxNotification> OutboxNotifications { get; set; } = [];
}