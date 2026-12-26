using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarInterior.Infrastructure.Stock;

/// <summary>One line of the customer rate list. Three public facts and nothing else: keep it that way.</summary>
public sealed record RateListRow(string Name, string Unit, int Price);

public sealed record RateList(IReadOnlyList<RateListRow> Items, DateTimeOffset? UpdatedAt);

/// <summary>
/// The customer rate list: what the owner ticked in the Stock screen, with the SELLING price. Anyone can read it without a
/// login, so this class must stay narrow. It selects the name, the unit and the selling price in SQL and never loads a stock
/// movement, a purchase, a supplier, a count, a note or a code. StockLeakGuardTests checks the page and the JSON for that.
/// </summary>
public sealed class RateListService(AppDbContext db)
{
    public const int MaxRows = 500;

    public async Task<RateList> GetAsync(CancellationToken ct)
    {
        var rows = await db.StockItems.AsNoTracking()
            .Where(i => i.Active && i.OnRateList && i.SalePrice != null && i.SalePrice > 0)
            .OrderByDescending(i => i.SalePrice).ThenBy(i => i.Name)
            .Take(MaxRows)
            .Select(i => new { i.Name, i.Unit, Price = i.SalePrice!.Value, i.PriceUpdatedAt })
            .ToListAsync(ct);
        return new RateList(
            rows.Select(r => new RateListRow(r.Name, r.Unit, r.Price)).ToList(),
            rows.Count == 0 ? null : rows.Max(r => r.PriceUpdatedAt));
    }
}
