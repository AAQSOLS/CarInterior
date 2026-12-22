namespace CarInterior.Domain.Entities;

/// <summary>
/// One change to the count of a <see cref="StockItem"/>. Rows are only ever ADDED (a mistake is undone by a new row that
/// points at the wrong one through <see cref="ReversesId"/>), so the full history stays. Quantity on hand = SUM(qty).
/// OWNER-ONLY data: <see cref="UnitCost"/> is the purchase rate and must never reach a public response or file.
/// </summary>
public class StockMovement
{
    public long Id { get; set; }
    public long StockItemId { get; set; }
    /// <summary><c>purchase</c>, <c>sale</c> or <c>correction</c>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Signed: plus is stock coming in, minus is stock going out.</summary>
    public int Qty { get; set; }
    /// <summary>Purchase rate per unit, in rupees. Set on purchase rows (and on the rows that undo them).</summary>
    public int? UnitCost { get; set; }
    /// <summary>What it was sold for per unit, in rupees. Optional, sale rows only.</summary>
    public int? UnitPrice { get; set; }
    /// <summary>Sale rows: <c>shop</c> (counter) or <c>online</c>. Empty otherwise.</summary>
    public string Channel { get; set; } = "";
    public long? PurchaseId { get; set; }
    /// <summary>The movement this row undoes. Unique, so a movement can be undone only once.</summary>
    public long? ReversesId { get; set; }
    public string Note { get; set; } = "";
    public string Who { get; set; } = "";
    public DateTimeOffset At { get; set; }

    public StockItem? Item { get; set; }
    public StockPurchase? Purchase { get; set; }
}
