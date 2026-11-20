using System.Text.Json;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Applications;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CarInterior.Infrastructure.Panel;

/// <summary>Who did it, for audit_log. Ids only, no PII (spec §3).</summary>
public sealed record Actor(string UserId, string Role, string? SellerId)
{
    public string Who => $"{Role}:{UserId}";
}

public sealed record PanelResult(int Status, object Body)
{
    public static PanelResult Ok(object body) => new(200, body);
    public static PanelResult Fail(int status, string error) => new(status, new { ok = false, error });
}

public static class Audit
{
    public static void Add(AppDbContext db, Actor actor, string action, string entity, string entityId, object? before, object? after, DateTimeOffset at) =>
        db.AuditLog.Add(new AuditLogEntry
        {
            Who = actor.Who,
            Action = action,
            Entity = entity,
            EntityId = entityId,
            BeforeJson = before == null ? null : JsonSerializer.Serialize(before),
            AfterJson = after == null ? null : JsonSerializer.Serialize(after),
            At = at,
        });
}

/// <summary>Sub-order status changes (ports updateSubOrderStatus_). Sellers follow the flow; owner may set any status.</summary>
public sealed class SubOrderStatusService(AppDbContext db, TimeProvider clock)
{
    public static readonly string[] AllStatuses = ["new", "confirmed", "dispatched", "delivered", "cancelled", "returned"];

    public static readonly IReadOnlyDictionary<string, string[]> SellerFlow = new Dictionary<string, string[]>
    {
        ["new"] = ["confirmed", "cancelled"],
        ["confirmed"] = ["dispatched", "cancelled"],
        ["dispatched"] = ["delivered", "returned"],
        ["delivered"] = ["returned"],
    };

    /// <param name="onlySellerId">Seller panel: restrict to this seller (anything else is "not found"). Owner: null.</param>
    public async Task<PanelResult> ChangeAsync(string subOrderId, string? newStatus, string? reason, Actor actor, string? onlySellerId, CancellationToken ct)
    {
        newStatus = (newStatus ?? "").Trim();
        reason = TextClean.Line(reason, 200);
        if (!AllStatuses.Contains(newStatus)) return PanelResult.Fail(400, "Invalid status");
        if (newStatus is "cancelled" or "returned" && reason.Length == 0) return PanelResult.Fail(400, "A reason is required");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Row lock so two clicks / two people can't both move the same sub-order.
        var sub = (await db.SubOrders.FromSqlRaw("SELECT * FROM sub_orders WHERE id = {0} FOR UPDATE", subOrderId).ToListAsync(ct)).SingleOrDefault();
        if (sub == null || (onlySellerId != null && sub.SellerId != onlySellerId)) return PanelResult.Fail(404, "Order not found");

        var current = sub.Status;
        if (current == newStatus) return PanelResult.Fail(400, $"Already {current}");
        if (onlySellerId != null && !(SellerFlow.TryGetValue(current, out var allowed) && allowed.Contains(newStatus)))
            return PanelResult.Fail(400, $"Can't change {current} to {newStatus}");

        var now = clock.GetUtcNow();
        sub.Status = newStatus;
        sub.StatusReason = reason;
        if (newStatus == "delivered") sub.DeliveredAt = now;
        Audit.Add(db, actor, "sub_order.status", "sub_order", sub.Id, new { status = current }, new { status = newStatus, reason }, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PanelResult.Ok(new { ok = true, order_id = sub.Id, status = newStatus });
    }
}

/// <summary>Approve / reject a seller application atomically (MP-011): row lock, single transaction, second click → 409.</summary>
public sealed class ApplicationDecisionService(AppDbContext db, TimeProvider clock)
{
    public async Task<PanelResult> ApproveAsync(long applicationId, Actor actor, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var app = (await db.SellerApplications.FromSqlRaw("SELECT * FROM seller_applications WHERE id = {0} FOR UPDATE", applicationId).ToListAsync(ct)).SingleOrDefault();
            if (app == null) return PanelResult.Fail(404, "Application not found");
            if (app.Status != "pending") return PanelResult.Fail(409, $"Application already {app.Status}");

            var now = clock.GetUtcNow();
            var ids = await db.Sellers.Select(s => s.Id).ToListAsync(ct);
            var next = ids.Select(i => i.Length > 1 && i[0] == 'S' && int.TryParse(i[1..], out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
            var seller = new Seller
            {
                Id = "S" + next.ToString("D3"),
                Name = app.ShopName,
                Slug = Slug(app.ShopName) + "-" + next,
                City = app.City,
                Area = app.Area,
                FacebookUrl = app.SocialLink,
                WhatsappE164 = app.Phone.Length == 11 ? "92" + app.Phone[1..] : "",
                Status = "active",
                ConsentOnFile = app.Consent,
                CreatedAt = now,
            };
            db.Sellers.Add(seller);
            app.Status = "approved";
            app.DecidedAt = now;
            Audit.Add(db, actor, "application.approve", "seller_application", app.Id.ToString(), new { status = "pending" },
                new { status = "approved", seller_id = seller.Id }, now);
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return PanelResult.Ok(new { ok = true, application_id = SellerApplicationService.PublicId(app), seller_id = seller.Id });
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear(); // another approval took that seller id at the same moment: pick the next one
            }
        }
        return PanelResult.Fail(409, "Please try again");
    }

    public async Task<PanelResult> RejectAsync(long applicationId, string? reason, Actor actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var app = (await db.SellerApplications.FromSqlRaw("SELECT * FROM seller_applications WHERE id = {0} FOR UPDATE", applicationId).ToListAsync(ct)).SingleOrDefault();
        if (app == null) return PanelResult.Fail(404, "Application not found");
        if (app.Status != "pending") return PanelResult.Fail(409, $"Application already {app.Status}");
        var now = clock.GetUtcNow();
        app.Status = "rejected";
        app.DecidedAt = now;
        Audit.Add(db, actor, "application.reject", "seller_application", app.Id.ToString(), new { status = "pending" },
            new { status = "rejected", reason = TextClean.Line(reason, 200) }, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PanelResult.Ok(new { ok = true });
    }

    static string Slug(string name)
    {
        var chars = name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var s = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return s.Length == 0 ? "shop" : s[..Math.Min(s.Length, 60)];
    }
}

/// <summary>CSV for couriers, safe to open in Excel (formula injection neutralised).</summary>
public static class Csv
{
    public static string Cell(string? value)
    {
        var s = value ?? "";
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    public static string Row(params string?[] cells) => string.Join(',', cells.Select(Cell));
}
