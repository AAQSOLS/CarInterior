using System.Globalization;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Panel;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CarInterior.Infrastructure.Stock;

/// <summary><paramref name="SalePrice"/>: null = leave as it is, 0 = no selling price (this also takes the item off the rate list).</summary>
public sealed record StockItemInput(string? Code, string? Name, string? Unit, string? ProductSku, string? Note, bool? Active,
    int? SalePrice = null, bool? OnRateList = null);

/// <summary>One invoice line: an existing item (<see cref="ItemId"/>) or a new one made on the spot (<see cref="NewItem"/>).</summary>
public sealed record StockPurchaseLineInput(long? ItemId, StockItemInput? NewItem, int Qty, int Rate);

public sealed record StockPurchaseInput(string? Supplier, string? InvoiceDate, bool Paid, string? Note, IReadOnlyList<StockPurchaseLineInput>? Lines);

public sealed record StockSaleInput(long ItemId, int Qty, string? Channel, int? Price, string? Note);

public sealed record StockCorrectionInput(long ItemId, int Counted, string? Reason);

/// <summary>
/// Stock counting for the owner panel: one shared count per item, kept as a ledger of movements.
/// PRIVACY RULE: purchase rates and supplier names live only in these tables and are returned only by the owner endpoints
/// (/api/v1/owner/stock, role owner + 2FA). They must never be added to Product, to data/*.json, to the storefront build,
/// to the product feed, to a seller response or to audit_log. StockLeakGuardTests fails the build if that changes.
/// The ONE thing that leaves without a login is the customer rate list (<see cref="RateListService"/>): the name, the unit
/// and the SELLING price of the items the owner ticked. It reads those three columns only.
/// </summary>
public sealed class StockService(AppDbContext db, TimeProvider clock)
{
    public const string Purchase = "purchase";
    public const string Sale = "sale";
    public const string Correction = "correction";

    public static readonly string[] Units = ["pair", "piece"];
    public static readonly string[] Channels = ["shop", "online"];

    public const int MaxQty = 100_000;
    public const int MaxCount = 1_000_000;
    public const int MaxRupees = 50_000_000;
    public const int MaxPurchaseLines = 100;
    const int HistoryRows = 300;
    const int PurchaseRows = 100;

    sealed record Totals(int OnHand, long PurchasedQty, long PurchasedAmount, int? LastRate)
    {
        public static readonly Totals Empty = new(0, 0, 0, null);

        /// <summary>Average purchase rate over everything bought (entries that were undone cancel out).</summary>
        public long AvgRate => PurchasedQty > 0 ? Round((decimal)PurchasedAmount / PurchasedQty) : LastRate ?? 0;

        /// <summary>What the pieces on hand cost us, at the average purchase rate.</summary>
        public long Value => OnHand <= 0 ? 0
            : PurchasedQty > 0 ? Round((decimal)PurchasedAmount * OnHand / PurchasedQty)
            : (long)OnHand * (LastRate ?? 0);

        static long Round(decimal v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);
    }

    static PanelResult Fail(int status, string error) => PanelResult.Fail(status, error);
    static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);
    static string CleanCode(string? code) => TextClean.Line(code, 40).ToUpperInvariant();

    static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    // ------------------------------------------------------------------ reads

    /// <param name="rateListUrl">The address customers are given for the rate list, when one is configured (it is public).</param>
    public async Task<object> ListAsync(CancellationToken ct, string? rateListUrl = null)
    {
        var items = await db.StockItems.AsNoTracking().OrderByDescending(i => i.Active).ThenBy(i => i.Code).ToListAsync(ct);
        var totals = await TotalsAsync(null, ct);
        var rows = items.Select(i => (Item: i, Totals: totals.GetValueOrDefault(i.Id, Totals.Empty))).ToList();
        return new
        {
            ok = true,
            units = Units,
            channels = Channels,
            total_value = rows.Sum(r => r.Totals.Value),
            rate_list_url = rateListUrl,
            items = rows.Select(r => ItemRow(r.Item, r.Totals)),
        };
    }

    public async Task<PanelResult> ItemAsync(long id, CancellationToken ct)
    {
        var item = await db.StockItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item == null) return Fail(404, "Stock item not found");
        var totals = (await TotalsAsync(id, ct)).GetValueOrDefault(id, Totals.Empty);
        var movements = await db.StockMovements.AsNoTracking().Where(m => m.StockItemId == id)
            .OrderByDescending(m => m.At).ThenByDescending(m => m.Id).Take(HistoryRows)
            .Select(m => new
            {
                id = m.Id, kind = m.Kind, qty = m.Qty, unit_cost = m.UnitCost, unit_price = m.UnitPrice, channel = m.Channel,
                note = m.Note, at = m.At, purchase_id = m.PurchaseId,
                supplier = m.Purchase != null ? m.Purchase.Supplier : null,
                invoice_date = m.Purchase != null ? (DateOnly?)m.Purchase.InvoiceDate : null,
                reverses_id = m.ReversesId,
                reversed = db.StockMovements.Any(r => r.ReversesId == m.Id),
            }).ToListAsync(ct);
        return PanelResult.Ok(new { ok = true, item = ItemRow(item, totals), movements });
    }

    public async Task<object> PurchasesAsync(CancellationToken ct)
    {
        var purchases = await db.StockPurchases.AsNoTracking()
            .OrderByDescending(p => p.InvoiceDate).ThenByDescending(p => p.Id).Take(PurchaseRows).ToListAsync(ct);
        var ids = purchases.Select(p => p.Id).ToList();
        var lines = await db.StockMovements.AsNoTracking()
            .Where(m => m.PurchaseId != null && ids.Contains(m.PurchaseId.Value))
            .OrderBy(m => m.Id)
            .Select(m => new
            {
                m.Id, PurchaseId = m.PurchaseId!.Value, m.StockItemId, m.Item!.Code, m.Item.Name, m.Item.Unit, m.Qty, m.UnitCost, m.ReversesId,
                Reversed = db.StockMovements.Any(r => r.ReversesId == m.Id),
            }).ToListAsync(ct);
        return new
        {
            ok = true,
            purchases = purchases.Select(p =>
            {
                var mine = lines.Where(l => l.PurchaseId == p.Id).ToList();
                return new
                {
                    id = p.Id, supplier = p.Supplier, invoice_date = p.InvoiceDate, paid = p.Paid, note = p.Note, created_at = p.CreatedAt,
                    // Undo rows carry a minus quantity, so an undone line drops out of the invoice total by itself.
                    total = mine.Sum(l => (long)l.Qty * (l.UnitCost ?? 0)),
                    lines = mine.Where(l => l.ReversesId == null).Select(l => new
                    {
                        movement_id = l.Id, item_id = l.StockItemId, code = l.Code, name = l.Name, unit = l.Unit, qty = l.Qty,
                        rate = l.UnitCost, reversed = l.Reversed,
                    }),
                };
            }),
        };
    }

    async Task<Dictionary<long, Totals>> TotalsAsync(long? itemId, CancellationToken ct)
    {
        var q = db.StockMovements.AsNoTracking();
        if (itemId != null) q = q.Where(m => m.StockItemId == itemId);

        var sums = await q.GroupBy(m => m.StockItemId).Select(g => new
        {
            ItemId = g.Key,
            OnHand = g.Sum(m => m.Qty),
            PurchasedQty = g.Sum(m => m.Kind == Purchase ? (long)m.Qty : 0L),
            PurchasedAmount = g.Sum(m => m.Kind == Purchase ? (long)m.Qty * (m.UnitCost ?? 0) : 0L),
        }).ToListAsync(ct);

        // Last purchase rate: newest invoice date, then newest entry. Entries that were undone do not count.
        var bought = await q
            .Where(m => m.Kind == Purchase && m.Qty > 0 && m.ReversesId == null && !db.StockMovements.Any(r => r.ReversesId == m.Id))
            .Select(m => new { m.StockItemId, m.UnitCost, m.Id, Date = m.Purchase != null ? (DateOnly?)m.Purchase.InvoiceDate : null })
            .ToListAsync(ct);
        var last = bought.GroupBy(b => b.StockItemId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.Date).ThenByDescending(b => b.Id).First().UnitCost);

        return sums.ToDictionary(s => s.ItemId, s => new Totals(s.OnHand, s.PurchasedQty, s.PurchasedAmount, last.GetValueOrDefault(s.ItemId)));
    }

    static object ItemRow(StockItem i, Totals t) => new
    {
        id = i.Id, code = i.Code, name = i.Name, unit = i.Unit, product_sku = i.ProductSku, note = i.Note, active = i.Active,
        on_hand = t.OnHand, last_rate = t.LastRate, avg_rate = t.AvgRate, value = t.Value,
        sale_price = i.SalePrice, on_rate_list = i.OnRateList,
    };

    /// <summary>
    /// Selling price and the rate-list tick, for a new item and for an edit. Returns an error text, or "" when fine.
    /// A ticked item must have a selling price: a customer list with an empty price is worse than no line at all.
    /// </summary>
    string ApplySelling(StockItem item, StockItemInput input)
    {
        var price = item.SalePrice;
        var listed = item.OnRateList;
        if (input.SalePrice != null)
        {
            if (input.SalePrice < 0 || input.SalePrice > MaxRupees) return "Selling price must be between 0 and " + MaxRupees;
            price = input.SalePrice == 0 ? null : input.SalePrice;
            if (price == null && input.OnRateList != true) listed = false;
        }
        if (input.OnRateList != null) listed = input.OnRateList.Value;
        if (listed && price == null) return "Set a selling price before you show the item on the rate list";
        if (price != item.SalePrice || listed != item.OnRateList) item.PriceUpdatedAt = clock.GetUtcNow();
        item.SalePrice = price;
        item.OnRateList = listed;
        return "";
    }

    async Task<int> OnHandAsync(long itemId, CancellationToken ct) =>
        await db.StockMovements.Where(m => m.StockItemId == itemId).SumAsync(m => (int?)m.Qty, ct) ?? 0;

    /// <summary>Row lock on the item, so two writes (two tabs, a double tap) cannot both work from the same count.</summary>
    async Task<StockItem?> LockItemAsync(long id, CancellationToken ct) =>
        (await db.StockItems.FromSqlRaw("SELECT * FROM stock_items WHERE id = {0} FOR UPDATE", id).ToListAsync(ct)).SingleOrDefault();

    // ------------------------------------------------------------------ items

    async Task<(StockItem? Item, string Error)> BuildItemAsync(StockItemInput input, CancellationToken ct)
    {
        var code = CleanCode(input.Code);
        var name = TextClean.Line(input.Name, 120);
        var unit = (input.Unit ?? "").Trim().ToLowerInvariant();
        if (code.Length == 0) return (null, "Code is required");
        if (name.Length == 0) return (null, "Name is required");
        if (!Units.Contains(unit)) return (null, "Unit must be pair or piece");
        var sku = TextClean.Line(input.ProductSku, 64);
        if (sku.Length > 0 && !await db.Products.AnyAsync(p => p.Sku == sku, ct)) return (null, "Website product not found: " + sku);
        var item = new StockItem
        {
            Code = code, Name = name, Unit = unit, ProductSku = sku.Length == 0 ? null : sku,
            Note = TextClean.Line(input.Note, 200), Active = input.Active ?? true, CreatedAt = clock.GetUtcNow(),
        };
        var selling = ApplySelling(item, input);
        return selling.Length > 0 ? (null, selling) : (item, "");
    }

    public async Task<PanelResult> CreateItemAsync(StockItemInput input, Actor actor, CancellationToken ct)
    {
        var (item, error) = await BuildItemAsync(input, ct);
        if (item == null) return Fail(400, error);
        if (await db.StockItems.AnyAsync(i => i.Code == item.Code, ct)) return Fail(409, "An item with this code already exists");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.StockItems.Add(item);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            return Fail(409, "An item with this code already exists");
        }
        Audit.Add(db, actor, "stock.item.create", "stock_item", Id(item.Id), null, new { item.Code, item.Unit }, item.CreatedAt);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PanelResult.Ok(new { ok = true, id = item.Id });
    }

    /// <summary>Partial update: a field left out (null) is not changed.</summary>
    public async Task<PanelResult> UpdateItemAsync(long id, StockItemInput input, Actor actor, CancellationToken ct)
    {
        var item = await db.StockItems.SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item == null) return Fail(404, "Stock item not found");
        var before = new { item.Code, item.Unit, item.Active, item.ProductSku, item.SalePrice, item.OnRateList };

        if (input.Code != null)
        {
            var code = CleanCode(input.Code);
            if (code.Length == 0) return Fail(400, "Code is required");
            if (code != item.Code && await db.StockItems.AnyAsync(i => i.Code == code && i.Id != id, ct))
                return Fail(409, "An item with this code already exists");
            item.Code = code;
        }
        if (input.Name != null)
        {
            var name = TextClean.Line(input.Name, 120);
            if (name.Length == 0) return Fail(400, "Name is required");
            item.Name = name;
        }
        if (input.Unit != null)
        {
            var unit = input.Unit.Trim().ToLowerInvariant();
            if (!Units.Contains(unit)) return Fail(400, "Unit must be pair or piece");
            item.Unit = unit;
        }
        if (input.ProductSku != null)
        {
            var sku = TextClean.Line(input.ProductSku, 64);
            if (sku.Length > 0 && !await db.Products.AnyAsync(p => p.Sku == sku, ct)) return Fail(400, "Website product not found: " + sku);
            item.ProductSku = sku.Length == 0 ? null : sku;
        }
        if (input.Note != null) item.Note = TextClean.Line(input.Note, 200);
        if (input.Active != null) item.Active = input.Active.Value;
        var selling = ApplySelling(item, input);
        if (selling.Length > 0) return Fail(400, selling);

        // The selling price is public information (it is on the rate list), so it may sit in the audit log.
        Audit.Add(db, actor, "stock.item.update", "stock_item", Id(item.Id), before,
            new { item.Code, item.Unit, item.Active, item.ProductSku, item.SalePrice, item.OnRateList }, clock.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            return Fail(409, "An item with this code already exists");
        }
        return PanelResult.Ok(new { ok = true });
    }

    // ------------------------------------------------------------------ purchases

    public async Task<PanelResult> AddPurchaseAsync(StockPurchaseInput input, Actor actor, CancellationToken ct)
    {
        var lines = input.Lines ?? [];
        if (lines.Count == 0) return Fail(400, "Add at least one line");
        if (lines.Count > MaxPurchaseLines) return Fail(400, $"At most {MaxPurchaseLines} lines in one purchase");

        var now = clock.GetUtcNow();
        var today = TimeZoneHelper.PakistanToday(now);
        var date = today;
        if (!string.IsNullOrWhiteSpace(input.InvoiceDate)
            && !DateOnly.TryParseExact(input.InvoiceDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            return Fail(400, "Invoice date must be YYYY-MM-DD");
        if (date > today.AddDays(1) || date < new DateOnly(2020, 1, 1)) return Fail(400, "Invoice date is out of range");

        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.ItemId == null && l.NewItem == null) return Fail(400, $"Line {i + 1}: choose an item");
            if (l.Qty < 1 || l.Qty > MaxQty) return Fail(400, $"Line {i + 1}: quantity must be 1 to {MaxQty}");
            if (l.Rate < 0 || l.Rate > MaxRupees) return Fail(400, $"Line {i + 1}: rate is out of range");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var created = 0;
        var resolved = new List<StockItem>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            StockItem? item;
            if (l.ItemId != null)
            {
                item = await db.StockItems.SingleOrDefaultAsync(x => x.Id == l.ItemId, ct);
                if (item == null) return Fail(400, $"Line {i + 1}: item not found");
            }
            else
            {
                // The same new code on two lines of one invoice is one item; a code that already exists is reused as it is.
                var code = CleanCode(l.NewItem!.Code);
                item = db.StockItems.Local.FirstOrDefault(x => x.Code == code)
                    ?? await db.StockItems.SingleOrDefaultAsync(x => x.Code == code, ct);
                if (item == null)
                {
                    var (built, error) = await BuildItemAsync(l.NewItem, ct);
                    if (built == null) return Fail(400, $"Line {i + 1}: {error}");
                    db.StockItems.Add(built);
                    item = built;
                    created++;
                }
            }
            item.Active = true; // buying an item again brings it back onto the list
            resolved.Add(item);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            return Fail(409, "An item with this code was just added. Please try again.");
        }

        foreach (var itemId in resolved.Select(x => x.Id).Distinct().Order())
            await LockItemAsync(itemId, ct);

        var purchase = new StockPurchase
        {
            Supplier = TextClean.Line(input.Supplier, 120), InvoiceDate = date, Paid = input.Paid,
            Note = TextClean.Line(input.Note, 200), CreatedBy = actor.Who, CreatedAt = now,
        };
        for (var i = 0; i < lines.Count; i++)
        {
            purchase.Lines.Add(new StockMovement
            {
                StockItemId = resolved[i].Id, Kind = Purchase, Qty = lines[i].Qty, UnitCost = lines[i].Rate, Who = actor.Who, At = now,
            });
        }
        db.StockPurchases.Add(purchase);
        await db.SaveChangesAsync(ct);

        // Audit: counts and ids only. Rates and the supplier name stay in the stock tables.
        Audit.Add(db, actor, "stock.purchase", "stock_purchase", Id(purchase.Id), null, new { lines = lines.Count, items_created = created }, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PanelResult.Ok(new { ok = true, id = purchase.Id, items_created = created });
    }

    /// <summary>Fix the invoice header (mark paid, correct the supplier name or the note). Quantities and rates are not edited here.</summary>
    public async Task<PanelResult> UpdatePurchaseAsync(long id, bool? paid, string? supplier, string? note, Actor actor, CancellationToken ct)
    {
        var p = await db.StockPurchases.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p == null) return Fail(404, "Purchase not found");
        var before = new { p.Paid };
        if (paid != null) p.Paid = paid.Value;
        if (supplier != null) p.Supplier = TextClean.Line(supplier, 120);
        if (note != null) p.Note = TextClean.Line(note, 200);
        Audit.Add(db, actor, "stock.purchase.update", "stock_purchase", Id(p.Id), before, new { p.Paid }, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return PanelResult.Ok(new { ok = true });
    }

    // ------------------------------------------------------------------ sales, corrections, undo

    public async Task<PanelResult> AddSaleAsync(StockSaleInput input, Actor actor, CancellationToken ct)
    {
        if (input.Qty < 1 || input.Qty > MaxQty) return Fail(400, $"Quantity must be 1 to {MaxQty}");
        var channel = string.IsNullOrWhiteSpace(input.Channel) ? "shop" : input.Channel.Trim().ToLowerInvariant();
        if (!Channels.Contains(channel)) return Fail(400, "Channel must be shop or online");
        if (input.Price is < 0 or > MaxRupees) return Fail(400, "Price is out of range");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await LockItemAsync(input.ItemId, ct);
        if (item == null) return Fail(404, "Stock item not found");

        // A sale is never refused for a low count: the shop can get more from the importer. The count simply shows
        // the truth, and a count below zero tells the owner that a purchase has not been entered yet.
        var now = clock.GetUtcNow();
        var move = new StockMovement
        {
            StockItemId = item.Id, Kind = Sale, Qty = -input.Qty, UnitPrice = input.Price, Channel = channel,
            Note = TextClean.Line(input.Note, 200), Who = actor.Who, At = now,
        };
        db.StockMovements.Add(move);
        await db.SaveChangesAsync(ct);
        Audit.Add(db, actor, "stock.sale", "stock_item", Id(item.Id), null, new { movement_id = move.Id, qty = input.Qty, channel }, now);
        await db.SaveChangesAsync(ct);
        var onHand = await OnHandAsync(item.Id, ct);
        await tx.CommitAsync(ct);
        return PanelResult.Ok(new { ok = true, id = move.Id, on_hand = onHand });
    }

    /// <summary>The owner counted the shelf: write the difference so the count matches what is really there.</summary>
    public async Task<PanelResult> CorrectAsync(StockCorrectionInput input, Actor actor, CancellationToken ct)
    {
        if (input.Counted < 0 || input.Counted > MaxCount) return Fail(400, $"Count must be 0 to {MaxCount}");
        var reason = TextClean.Line(input.Reason, 200);
        if (reason.Length == 0) return Fail(400, "A reason is required");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await LockItemAsync(input.ItemId, ct);
        if (item == null) return Fail(404, "Stock item not found");

        var current = await OnHandAsync(item.Id, ct);
        var diff = input.Counted - current;
        if (diff == 0) return PanelResult.Ok(new { ok = true, changed_by = 0, on_hand = current });

        var now = clock.GetUtcNow();
        var move = new StockMovement { StockItemId = item.Id, Kind = Correction, Qty = diff, Note = reason, Who = actor.Who, At = now };
        db.StockMovements.Add(move);
        await db.SaveChangesAsync(ct);
        Audit.Add(db, actor, "stock.correction", "stock_item", Id(item.Id), new { on_hand = current },
            new { movement_id = move.Id, on_hand = input.Counted }, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PanelResult.Ok(new { ok = true, id = move.Id, changed_by = diff, on_hand = input.Counted });
    }

    /// <summary>Undo a wrong entry by adding its opposite. The wrong entry stays in the history, marked as undone.</summary>
    public async Task<PanelResult> ReverseAsync(long movementId, string? reason, Actor actor, CancellationToken ct)
    {
        var note = TextClean.Line(reason, 200);
        if (note.Length == 0) return Fail(400, "A reason is required");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var itemId = await db.StockMovements.AsNoTracking().Where(m => m.Id == movementId)
            .Select(m => (long?)m.StockItemId).SingleOrDefaultAsync(ct);
        if (itemId == null) return Fail(404, "Entry not found");
        await LockItemAsync(itemId.Value, ct);

        var original = await db.StockMovements.AsNoTracking().SingleAsync(m => m.Id == movementId, ct);
        if (original.ReversesId != null) return Fail(400, "This entry is an undo. Enter the right one again instead.");
        if (await db.StockMovements.AnyAsync(m => m.ReversesId == movementId, ct)) return Fail(409, "This entry is already undone");

        var now = clock.GetUtcNow();
        var undo = new StockMovement
        {
            StockItemId = original.StockItemId, Kind = original.Kind, Qty = -original.Qty, UnitCost = original.UnitCost,
            UnitPrice = original.UnitPrice, Channel = original.Channel, PurchaseId = original.PurchaseId, ReversesId = original.Id,
            Note = note, Who = actor.Who, At = now,
        };
        db.StockMovements.Add(undo);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            return Fail(409, "This entry is already undone");
        }
        Audit.Add(db, actor, "stock.undo", "stock_movement", Id(original.Id), null, new { movement_id = undo.Id }, now);
        await db.SaveChangesAsync(ct);
        var onHand = await OnHandAsync(original.StockItemId, ct);
        await tx.CommitAsync(ct);
        return PanelResult.Ok(new { ok = true, id = undo.Id, on_hand = onHand });
    }
}
