namespace CarInterior.Domain.Entities;

public class OutboxNotification
{
    public long Id { get; set; }
    public string? OrderId { get; set; }
    public string? SubOrderId { get; set; }
    public string Channel { get; set; } = "";
    public string Status { get; set; } = "pending";
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public string LastError { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }

    public Order? Order { get; set; }
    public SubOrder? SubOrder { get; set; }
}