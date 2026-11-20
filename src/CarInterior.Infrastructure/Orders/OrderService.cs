using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CarInterior.Infrastructure.Orders;

/// <summary>
/// POST /api/v1/orders (spec §4). Ports the verified Apps Script rules: server re-pricing (never trusts the browser's
/// price or seller), one sub-order per seller with its own delivery fee, idempotent retry (MP-010), caps (MP-014),
/// per-phone and global limits, and the order + sub-orders + items + outbox rows saved in ONE transaction (MP-021/022).
/// </summary>
public sealed partial class OrderService(
    AppDbContext db,
    IOptions<OrderOptions> options,
    TimeProvider clock,
    ILogger<OrderService> log,
    CarInterior.Infrastructure.Events.EventCounter? events = null)
{
    public const string ChannelSeller = "wa_seller";
    public const string ChannelOwner = "wa_owner";
    public const string ChannelOwnerAlert = "alert_owner";
    public const string GlobalLimitAlertPrefix = "Global order limit hit";
    /// <summary>pg_advisory_xact_lock key that serialises order creation (arbitrary constant, "CIORDER").</summary>
    const long OrderLockKey = 0x43494F52444552;

    readonly OrderOptions _opt = options.Value;

    public async Task<OrderOutcome> CreateAsync(OrderRequest req, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(req.Website) || !string.IsNullOrWhiteSpace(req.HpWebsite) || !string.IsNullOrWhiteSpace(req.Company))
            return OrderOutcome.Fail(400, OrderErrors.Rejected);

        var name = TextClean.Line(req.CustomerName, 80);
        var phone = TextClean.PkMobile(req.CustomerPhone);
        var city = TextClean.Line(req.CustomerCity, 60);
        var address = TextClean.Line(req.CustomerAddress, 400);
        var email = TextClean.Line(req.CustomerEmail, 120);
        if (name.Length == 0) return OrderOutcome.Fail(400, OrderErrors.NameRequired);
        if (phone.Length == 0) return OrderOutcome.Fail(400, OrderErrors.PhoneInvalid);
        if (city.Length == 0) return OrderOutcome.Fail(400, OrderErrors.CityRequired);
        if (address.Length == 0) return OrderOutcome.Fail(400, OrderErrors.AddressRequired);
        if (email.Length > 0 && !TextClean.IsEmail(email)) return OrderOutcome.Fail(400, OrderErrors.EmailInvalid);

        var method = string.IsNullOrWhiteSpace(req.PaymentMethod) ? "Cash on Delivery" : req.PaymentMethod;
        if (!CodRegex().IsMatch(method)) return OrderOutcome.Fail(400, OrderErrors.OnlinePaymentUnavailable);

        // MP-010: the browser's order_id is the idempotency key. Same id + same phone → the original response.
        var clientId = TextClean.Line(req.OrderId, 40);
        var idempotencyKey = clientId.Length > 0 ? clientId + "|" + phone : "gen|" + Guid.NewGuid().ToString("N");
        if (clientId.Length > 0)
        {
            var existing = await LoadExistingAsync(idempotencyKey, ct);
            if (existing != null) return new OrderOutcome(200, existing);
        }

        // Structural cart checks before touching the catalog.
        var items = req.Items;
        if (items == null || items.Count == 0) return OrderOutcome.Fail(400, OrderErrors.CartEmpty);
        if (items.Count > _opt.MaxCartLines) return OrderOutcome.Fail(400, OrderErrors.TooManyLines);

        var skuOrder = new List<string>();
        var merged = new Dictionary<string, int>(StringComparer.Ordinal);
        var claimedPrice = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var it in items)
        {
            var sku = TextClean.Line(it?.Sku, 64);
            if (sku.Length == 0) return OrderOutcome.Fail(400, OrderErrors.UnknownSku(""));
            var qty = it!.Qty;
            if (qty is null || qty < 1 || qty > _opt.MaxLineQty || qty != decimal.Truncate(qty.Value))
                return OrderOutcome.Fail(400, OrderErrors.InvalidQuantity(sku));
            if (!merged.ContainsKey(sku)) { merged[sku] = 0; skuOrder.Add(sku); }
            merged[sku] += (int)qty.Value;
            if (merged[sku] > _opt.MaxLineQty) return OrderOutcome.Fail(400, OrderErrors.InvalidQuantity(sku));
            if (it.Price is { } p) claimedPrice[sku] = p;
        }

        // Prices and seller_id come only from the products table.
        var products = await db.Products.AsNoTracking()
            .Include(p => p.Seller)
            .Where(p => skuOrder.Contains(p.Sku))
            .ToDictionaryAsync(p => p.Sku, StringComparer.Ordinal, ct);

        foreach (var sku in skuOrder)
        {
            if (!products.TryGetValue(sku, out var p) || !p.Active) return OrderOutcome.Fail(400, OrderErrors.UnknownSku(sku));
            if (p.Seller == null || p.Seller.Status != "active") return OrderOutcome.Fail(400, OrderErrors.SellerUnavailable(sku));
        }

        var groups = skuOrder
            .GroupBy(sku => products[sku].SellerId)
            .Select(g => new
            {
                Seller = products[g.First()].Seller!,
                Lines = g.Select(sku => (Product: products[sku], Qty: merged[sku])).ToList(),
            })
            .ToList();

        var fee = _opt.DeliveryFeePerSeller;
        var subtotal = groups.Sum(g => g.Lines.Sum(l => l.Product.Price * l.Qty));
        var deliveryTotal = fee * groups.Count;
        var grandTotal = subtotal + deliveryTotal;

        var priceChanged = claimedPrice.Any(kv => kv.Value != products[kv.Key].Price);
        var totalOff = req.Total is { } t && t != grandTotal;
        if (priceChanged || totalOff)
        {
            var prices = skuOrder.ToDictionary(s => s, s => products[s].Price, StringComparer.Ordinal);
            return new OrderOutcome(409, new PriceChangedResponse(false, OrderErrors.PriceChanged, prices, fee, grandTotal));
        }

        var shared = new
        {
            CarModel = TextClean.Line(req.CarModel, 80),
            PageUrl = TextClean.Line(req.PageUrl, 300),
            UtmSource = TextClean.Line(req.UtmSource, 60),
            Affiliate = TextClean.Line(req.Affiliate, 60),
            Fbclid = TextClean.Line(req.Fbclid, 200),
        };
        var now = clock.GetUtcNow();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            // Limits + insert run under one PostgreSQL advisory lock held until commit, so parallel requests can't all
            // pass the counts and overshoot the caps, and an identical retry always sees the first one's order.
            // Orders arrive a few per minute: serialising them costs nothing.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [OrderLockKey], ct);

            if (clientId.Length > 0)
            {
                var existing = await LoadExistingAsync(idempotencyKey, ct);
                if (existing != null) return new OrderOutcome(200, existing);
            }

            var limited = await CheckLimitsAsync(phone, now, ct);
            if (limited != null)
            {
                await tx.CommitAsync(ct); // keeps the owner alert row, if one was queued
                return limited;
            }

            var parentId = attempt == 0 && ClientIdRegex().IsMatch(clientId) ? clientId : GenerateId(now);
            var order = new Order
            {
                Id = parentId,
                IdempotencyKey = idempotencyKey,
                CustomerName = name,
                CustomerPhone = phone,
                CustomerEmail = email,
                City = city,
                Address = address,
                CarModel = shared.CarModel,
                PaymentMethod = "COD",
                Subtotal = subtotal,
                DeliveryTotal = deliveryTotal,
                Total = grandTotal,
                UtmSource = shared.UtmSource,
                Affiliate = shared.Affiliate,
                Fbclid = shared.Fbclid,
                PageUrl = shared.PageUrl,
                CreatedAt = now,
            };
            var subResponses = new List<SubOrderResponse>();
            foreach (var g in groups)
            {
                var gSubtotal = g.Lines.Sum(l => l.Product.Price * l.Qty);
                var sub = new SubOrder
                {
                    Id = parentId + "-" + g.Seller.Id,
                    SellerId = g.Seller.Id,
                    Subtotal = gSubtotal,
                    Shipping = fee,
                    Total = gSubtotal + fee,
                    Status = "new",
                };
                foreach (var (product, qty) in g.Lines)
                {
                    sub.Items.Add(new OrderItem
                    {
                        Sku = product.Sku,
                        Name = product.Name,
                        Qty = qty,
                        UnitPrice = product.Price,
                        LineTotal = product.Price * qty,
                    });
                }
                sub.OutboxNotifications.Add(new OutboxNotification
                {
                    Order = order,
                    Channel = ChannelSeller,
                    Status = "pending",
                    NextAttemptAt = now,
                    CreatedAt = now,
                });
                order.SubOrders.Add(sub);
                subResponses.Add(new SubOrderResponse(sub.Id, g.Seller.Id, g.Seller.Name, sub.Subtotal, sub.Shipping, sub.Total));
            }
            order.OutboxNotifications.Add(new OutboxNotification
            {
                Channel = ChannelOwner,
                Status = "pending",
                NextAttemptAt = now,
                CreatedAt = now,
            });

            db.Orders.Add(order);
            try
            {
                // Order, sub-orders, items and outbox rows commit or roll back together.
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                // Another customer's order already has this id: the next attempt uses a server-generated id
                // (an identical retry is answered by the idempotency lookup at the top of the loop).
                log.LogInformation("Order id collision on {Constraint}; retrying with a generated id", pg.ConstraintName);
                continue;
            }

            events?.RecordOrder(groups.SelectMany(g => g.Lines.Select(l => (l.Product.Sku, g.Seller.Id))));
            log.LogInformation("Order {OrderId} created: {SubOrders} sub-order(s), total {Total}, phone {Phone}",
                order.Id, groups.Count, grandTotal, TextClean.MaskPhone(phone));
            return new OrderOutcome(201, new OrderCreatedResponse(true, order.Id, grandTotal, deliveryTotal, subResponses));
        }

        // Never seen in practice; answer with JSON the storefront understands instead of an unhandled 500.
        log.LogError("Order could not be saved after 5 id collisions");
        return OrderOutcome.Fail(503, OrderErrors.GlobalLimit);
    }

    /// <summary>Per-phone and global hourly limits, counted from saved orders. Call only while holding the order lock.</summary>
    async Task<OrderOutcome?> CheckLimitsAsync(string phone, DateTimeOffset now, CancellationToken ct)
    {
        var phoneSince = now.AddMinutes(-_opt.PerPhoneWindowMinutes);
        var phoneCount = await db.Orders.CountAsync(o => o.CustomerPhone == phone && o.CreatedAt >= phoneSince, ct);
        if (phoneCount >= _opt.PerPhoneMax)
        {
            log.LogInformation("Order rejected: per-phone limit for {Phone}", TextClean.MaskPhone(phone));
            return OrderOutcome.Fail(429, OrderErrors.PerPhoneLimit);
        }
        var hourSince = now.AddHours(-1);
        var globalCount = await db.Orders.CountAsync(o => o.CreatedAt >= hourSince, ct);
        if (globalCount < _opt.GlobalPerHour) return null;

        log.LogWarning("GLOBAL ORDER LIMIT HIT: {Count} orders in the last hour (limit {Limit})", globalCount, _opt.GlobalPerHour);
        // Owner alert, at most one per hour (spec §4 "owner-alerted when hit").
        if (!await db.OutboxNotifications.AnyAsync(n => n.Channel == ChannelOwnerAlert && n.CreatedAt >= hourSince
                                                         && n.Payload.StartsWith(GlobalLimitAlertPrefix), ct))
        {
            db.OutboxNotifications.Add(new OutboxNotification
            {
                Channel = ChannelOwnerAlert,
                Status = "pending",
                NextAttemptAt = now,
                CreatedAt = now,
                Payload = $"{GlobalLimitAlertPrefix}: {globalCount} orders in the last hour (limit {_opt.GlobalPerHour}). "
                          + "New orders are being refused. If this is real demand, raise Orders:GlobalPerHour and restart the API.",
            });
            await db.SaveChangesAsync(ct);
        }
        return OrderOutcome.Fail(429, OrderErrors.GlobalLimit);
    }

    /// <summary>
    /// Read-only replay check the endpoint runs BEFORE bot verification: a resend of an order that was already saved
    /// (same order_id + phone) gets the original answer even though its single-use Turnstile token is spent.
    /// </summary>
    public async Task<OrderOutcome?> TryReplayAsync(OrderRequest req, CancellationToken ct = default)
    {
        var clientId = TextClean.Line(req.OrderId, 40);
        var phone = TextClean.PkMobile(req.CustomerPhone);
        if (clientId.Length == 0 || phone.Length == 0) return null;
        var existing = await LoadExistingAsync(clientId + "|" + phone, ct);
        return existing == null ? null : new OrderOutcome(200, existing);
    }

    async Task<OrderCreatedResponse?> LoadExistingAsync(string idempotencyKey, CancellationToken ct)
    {
        var o = await db.Orders.AsNoTracking()
            .Include(x => x.SubOrders).ThenInclude(s => s.Seller)
            .SingleOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, ct);
        if (o == null) return null;
        var subs = o.SubOrders.OrderBy(s => s.Id, StringComparer.Ordinal)
            .Select(s => new SubOrderResponse(s.Id, s.SellerId, s.Seller?.Name ?? s.SellerId, s.Subtotal, s.Shipping, s.Total))
            .ToList();
        return new OrderCreatedResponse(true, o.Id, o.Total, o.DeliveryTotal, subs, DuplicateRetry: true);
    }

    static string GenerateId(DateTimeOffset nowUtc)
    {
        var pk = TimeZoneHelper.ToPakistan(nowUtc);
        return "CIPK-" + pk.ToString("yyMMdd-HHmmss") + "-" + RandomNumberGenerator.GetHexString(4, lowercase: false);
    }

    [GeneratedRegex(@"cash on delivery|^cod$", RegexOptions.IgnoreCase)]
    private static partial Regex CodRegex();

    [GeneratedRegex(@"^[A-Z0-9-]{8,40}$")]
    private static partial Regex ClientIdRegex();
}
