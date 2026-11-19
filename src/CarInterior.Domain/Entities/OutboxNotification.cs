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
    /// <summary>Free text for owner alerts (channel <c>alert_owner</c>); empty for order notifications.</summary>
    public string Payload { get; set; } = "";
    /// <summary>"wa" or "email": which channel actually delivered it.</summary>
    public string SentVia { get; set; } = "";
    public DateTimeOffset? SentAt { get; set; }
    /// <summary>Set once the owner's attention digest has reported this row (needs_manual / gave_up / stuck).</summary>
    public DateTimeOffset? AttentionAlertedAt { get; set; }

    public Order? Order { get; set; }
    public SubOrder? SubOrder { get; set; }
}