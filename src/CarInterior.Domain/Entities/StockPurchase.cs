namespace CarInterior.Domain.Entities;

/// <summary>One purchase invoice. The lines are <see cref="StockMovement"/> rows of kind <c>purchase</c>. OWNER-ONLY data.</summary>
public class StockPurchase
{
    public long Id { get; set; }
    public string Supplier { get; set; } = "";
    public DateOnly InvoiceDate { get; set; }
    public bool Paid { get; set; }
    public string Note { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<StockMovement> Lines { get; set; } = [];
}
