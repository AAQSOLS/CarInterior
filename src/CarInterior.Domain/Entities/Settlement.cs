namespace CarInterior.Domain.Entities;

public class Settlement
{
    public long Id { get; set; }
    public DateOnly WeekStart { get; set; }
    public string SellerId { get; set; } = "";
    public int OnlineOrders { get; set; }
    public int GrossPaid { get; set; }
    public int Refunds { get; set; }
    public int PayoutDue { get; set; }
    public DateOnly? PaidOn { get; set; }
    public string Reference { get; set; } = "";
}