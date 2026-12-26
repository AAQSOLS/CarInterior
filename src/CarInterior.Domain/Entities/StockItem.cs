namespace CarInterior.Domain.Entities;

/// <summary>
/// One thing we count in the shop (one shared stock for the walk-in shop and the online orders).
/// OWNER-ONLY data: stock rows are never part of the catalogue, the storefront, the feed or data/*.json.
/// </summary>
public class StockItem
{
    public long Id { get; set; }
    /// <summary>Our own code, upper-case, unique. Example: the maker's model number printed on the box.</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>What "1" means for this item: <c>pair</c> or <c>piece</c>.</summary>
    public string Unit { get; set; } = "piece";
    /// <summary>Optional link to the website product (products.sku). Not used for counting yet.</summary>
    public string? ProductSku { get; set; }
    public string Note { get; set; } = "";
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>What a customer pays for one unit, in rupees. PUBLIC once <see cref="OnRateList"/> is on. Never a purchase rate.</summary>
    public int? SalePrice { get; set; }
    /// <summary>The owner's tick: show this item (name, unit, selling price and nothing else) on the customer rate list.</summary>
    public bool OnRateList { get; set; }
    /// <summary>When the selling price or the tick last changed; the rate list shows the newest one as its date.</summary>
    public DateTimeOffset? PriceUpdatedAt { get; set; }

    public Product? Product { get; set; }
    public ICollection<StockMovement> Movements { get; set; } = [];
}
