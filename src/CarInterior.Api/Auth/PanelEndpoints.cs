using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using CarInterior.Api.Web;
using CarInterior.Domain.Entities;
using CarInterior.Domain.Identity;
using CarInterior.Infrastructure.Applications;
using CarInterior.Infrastructure.Catalog;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Notifications;
using CarInterior.Infrastructure.Panel;
using CarInterior.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CarInterior.Api.Auth;

/// <summary>
/// Owner (/api/v1/owner, role owner + 2FA) and seller (/api/v1/seller, role seller, scoped by the seller_id CLAIM, never by input)
/// panel APIs (spec §6). Every mutation needs the antiforgery header and is written to audit_log.
/// </summary>
public static class PanelEndpoints
{
    public sealed class StatusRequest
    {
        [JsonPropertyName("status")] public string? Status { get; set; }
        [JsonPropertyName("reason")] public string? Reason { get; set; }
    }

    public sealed class SellerUpdateRequest
    {
        [JsonPropertyName("status")] public string? Status { get; set; }
        [JsonPropertyName("whatsapp_e164")] public string? WhatsappE164 { get; set; }
        [JsonPropertyName("email")] public string? Email { get; set; }
        [JsonPropertyName("public_whatsapp")] public string? PublicWhatsapp { get; set; }
        [JsonPropertyName("address")] public string? Address { get; set; }
        [JsonPropertyName("hours")] public string? Hours { get; set; }
    }

    public sealed class InviteRequest
    {
        [JsonPropertyName("email")] public string? Email { get; set; }
    }

    public sealed class ReasonRequest
    {
        [JsonPropertyName("reason")] public string? Reason { get; set; }
    }

    const int CsvMaxRows = 5000;

    static IResult Json(PanelResult r) => Results.Json(r.Body, statusCode: r.Status);
    static IResult Fail(int status, string error) => Results.Json(new { ok = false, error }, statusCode: status);

    static DateOnly PkToday(TimeProvider clock) => TimeZoneHelper.PakistanToday(clock.GetUtcNow());

    public static IEndpointRouteBuilder MapPanelEndpoints(this IEndpointRouteBuilder app)
    {
        MapOwner(app.MapGroup("/api/v1/owner").RequireAuthorization(Policies.Owner));
        MapSeller(app.MapGroup("/api/v1/seller").RequireAuthorization(Policies.Seller));
        return app;
    }

    // ===================================================================== owner

    static void MapOwner(RouteGroupBuilder g)
    {
        g.MapGet("/dashboard", async (AppDbContext db, TimeProvider clock, WorkerStatus worker, CancellationToken ct) =>
        {
            var today = PkToday(clock);
            var start = NotificationDispatcher.PakistanMidnightUtc(today);
            var orders = await db.Orders.AsNoTracking().Where(o => o.CreatedAt >= start).Select(o => o.Total).ToListAsync(ct);
            var subStatus = await db.SubOrders.AsNoTracking().GroupBy(s => s.Status).Select(x => new { status = x.Key, count = x.Count() }).ToListAsync(ct);
            var outbox = await db.OutboxNotifications.AsNoTracking().Where(n => n.Status != OutboxStatus.Sent)
                .GroupBy(n => n.Status).Select(x => new { status = x.Key, count = x.Count() }).ToListAsync(ct);
            var ev = await db.EventDaily.AsNoTracking().Where(e => e.Date == today).ToListAsync(ct);
            return Results.Json(new
            {
                ok = true,
                today = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                orders_today = orders.Count,
                revenue_today = orders.Sum(),
                sub_orders_by_status = subStatus,
                notifications_open = outbox,
                pending_applications = await db.SellerApplications.CountAsync(a => a.Status == "pending", ct),
                interest_today = new { views = ev.Sum(e => e.Views), add_to_cart = ev.Sum(e => e.AddToCart), orders = ev.Sum(e => e.Orders) },
                worker = new { last_run_at = worker.LastRunAt, last_error = worker.LastError },
            });
        });

        g.MapGet("/orders", async (AppDbContext db, string? status, string? seller_id, string? q, string? from, string? to, int? page, CancellationToken ct) =>
        {
            var query = OwnerOrderQuery(db, status, seller_id, q, from, to);
            var p = Math.Max(1, page ?? 1);
            var total = await query.CountAsync(ct);
            var rows = await query.OrderByDescending(o => o.CreatedAt).Skip((p - 1) * 50).Take(50)
                .Select(o => new
                {
                    order_id = o.Id, created_at = o.CreatedAt, customer_name = o.CustomerName, customer_phone = o.CustomerPhone,
                    city = o.City, total = o.Total, utm_source = o.UtmSource, affiliate = o.Affiliate,
                    sub_orders = o.SubOrders.OrderBy(s => s.Id).Select(s => new
                    {
                        id = s.Id, seller_id = s.SellerId, seller_name = s.Seller!.Name, status = s.Status, total = s.Total,
                    }),
                }).ToListAsync(ct);
            return Results.Json(new { ok = true, page = p, total, orders = rows });
        });

        g.MapGet("/orders/{id}", async (AppDbContext db, string id, CancellationToken ct) =>
        {
            var o = await db.Orders.AsNoTracking()
                .Include(x => x.SubOrders).ThenInclude(s => s.Items)
                .Include(x => x.SubOrders).ThenInclude(s => s.Seller)
                .AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (o == null) return Fail(404, "Order not found");
            var subIds = o.SubOrders.Select(s => s.Id).ToList();
            var history = await db.AuditLog.AsNoTracking().Where(a => a.Entity == "sub_order" && subIds.Contains(a.EntityId))
                .OrderBy(a => a.At).Select(a => new { sub_order_id = a.EntityId, a.Who, a.Action, a.BeforeJson, a.AfterJson, a.At }).ToListAsync(ct);
            var notes = await db.OutboxNotifications.AsNoTracking().Where(n => n.OrderId == id)
                .Select(n => new { n.Id, n.Channel, n.Status, n.Attempts, n.SentVia, n.SentAt, n.LastError }).ToListAsync(ct);
            return Results.Json(new
            {
                ok = true,
                order = new
                {
                    order_id = o.Id, created_at = o.CreatedAt, customer_name = o.CustomerName, customer_phone = o.CustomerPhone,
                    customer_email = o.CustomerEmail, city = o.City, address = o.Address, car_model = o.CarModel,
                    subtotal = o.Subtotal, delivery_total = o.DeliveryTotal, total = o.Total, payment_method = o.PaymentMethod,
                    utm_source = o.UtmSource, affiliate = o.Affiliate, page_url = o.PageUrl,
                    sub_orders = o.SubOrders.OrderBy(s => s.Id).Select(s => new
                    {
                        id = s.Id, seller_id = s.SellerId, seller_name = s.Seller?.Name, status = s.Status, status_reason = s.StatusReason,
                        subtotal = s.Subtotal, shipping = s.Shipping, total = s.Total, delivered_at = s.DeliveredAt,
                        items = s.Items.OrderBy(i => i.Id).Select(i => new { i.Sku, i.Name, i.Qty, unit_price = i.UnitPrice, line_total = i.LineTotal }),
                    }),
                },
                history,
                notifications = notes,
            });
        });

        g.MapPost("/sub-orders/{id}/status", async (HttpContext ctx, string id, SubOrderStatusService svc, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<StatusRequest>(ctx.Request, 2048, ct);
            if (!body.Ok) return Fail(400, "invalid_request");
            return Json(await svc.ChangeAsync(id, body.Value!.Status, body.Value.Reason, AuthSetup.ActorOf(ctx.User), onlySellerId: null, ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapGet("/orders.csv", async (HttpContext ctx, AppDbContext db, string? status, string? seller_id, string? q, string? from, string? to, CancellationToken ct) =>
        {
            var subs = await OwnerOrderQuery(db, status, seller_id, q, from, to)
                .SelectMany(o => o.SubOrders)
                .Where(s => string.IsNullOrEmpty(status) || s.Status == status)
                .Where(s => string.IsNullOrEmpty(seller_id) || s.SellerId == seller_id)
                .Include(s => s.Order).Include(s => s.Seller).Include(s => s.Items)
                .AsNoTracking().AsSplitQuery()
                // Newest first so a capped export never drops the latest orders the courier needs; then oldest-first for the file.
                .OrderByDescending(s => s.Order!.CreatedAt).ThenByDescending(s => s.Id).Take(CsvMaxRows).ToListAsync(ct);
            var truncated = subs.Count == CsvMaxRows;
            subs.Reverse();
            var sb = new StringBuilder();
            if (truncated)
            {
                sb.AppendLine(Csv.Row($"NOTE: only the newest {CsvMaxRows} rows are included. Narrow the dates or status filter to export older orders."));
                ctx.Response.Headers["X-CarInterior-Truncated"] = "true";
            }
            sb.AppendLine(Csv.Row("order_id", "sub_order_id", "created_at_pkt", "seller", "status", "customer_name", "customer_phone",
                "city", "address", "items", "cod_amount"));
            foreach (var s in subs)
            {
                var o = s.Order!;
                sb.AppendLine(Csv.Row(o.Id, s.Id, TimeZoneHelper.ToPakistan(o.CreatedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    s.Seller?.Name ?? s.SellerId, s.Status, o.CustomerName, o.CustomerPhone, o.City, o.Address,
                    string.Join("; ", s.Items.OrderBy(i => i.Id).Select(i => $"{i.Name} x{i.Qty}")), s.Total.ToString(CultureInfo.InvariantCulture)));
            }
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv; charset=utf-8",
                $"carinterior-orders-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
        });

        // ---- sellers + seller users

        g.MapGet("/sellers", async (AppDbContext db, CancellationToken ct) =>
        {
            var sellers = await db.Sellers.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct);
            var users = await db.Users.AsNoTracking().Where(u => u.SellerId != null)
                .Select(u => new { u.Id, u.Email, u.SellerId, u.LockoutEnd, u.EmailConfirmed }).ToListAsync(ct);
            var counts = await db.Products.AsNoTracking().Where(p => p.Active).GroupBy(p => p.SellerId)
                .Select(x => new { x.Key, n = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.n, ct);
            return Results.Json(new
            {
                ok = true,
                sellers = sellers.Select(s => new
                {
                    id = s.Id, name = s.Name, city = s.City, area = s.Area, address = s.Address, hours = s.Hours, status = s.Status,
                    whatsapp_e164 = s.WhatsappE164, email = s.Email, public_whatsapp = s.PublicWhatsapp, consent_on_file = s.ConsentOnFile,
                    active_products = counts.GetValueOrDefault(s.Id),
                    users = users.Where(u => u.SellerId == s.Id).Select(u => new
                    {
                        id = u.Id, email = u.Email, activated = u.EmailConfirmed,
                        disabled = u.LockoutEnd != null && u.LockoutEnd > DateTimeOffset.UtcNow.AddYears(10),
                    }),
                }),
            });
        });

        g.MapPut("/sellers/{id}", async (HttpContext ctx, string id, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<SellerUpdateRequest>(ctx.Request, 4096, ct);
            if (!body.Ok) return Fail(400, "invalid_request");
            var r = body.Value!;
            var s = await db.Sellers.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return Fail(404, "Seller not found");
            var before = new { s.Status, s.WhatsappE164, s.Email, s.PublicWhatsapp, s.Address, s.Hours };

            if (r.Status != null)
            {
                if (r.Status is not ("active" or "paused")) return Fail(400, "Status must be active or paused");
                s.Status = r.Status;
            }
            if (r.WhatsappE164 != null)
            {
                var wa = new string(r.WhatsappE164.Where(char.IsAsciiDigit).ToArray());
                if (wa.Length > 0 && !(wa.StartsWith("92", StringComparison.Ordinal) && wa.Length == 12)) return Fail(400, "WhatsApp must be 92XXXXXXXXXX");
                s.WhatsappE164 = wa;
            }
            if (r.PublicWhatsapp != null)
            {
                var wa = new string(r.PublicWhatsapp.Where(char.IsAsciiDigit).ToArray());
                if (wa.Length > 0 && !(wa.StartsWith("92", StringComparison.Ordinal) && wa.Length == 12)) return Fail(400, "Public WhatsApp must be 92XXXXXXXXXX");
                s.PublicWhatsapp = wa;
            }
            if (r.Email != null)
            {
                var e = TextClean.Line(r.Email, 120);
                if (e.Length > 0 && !TextClean.IsEmail(e)) return Fail(400, "Invalid email");
                s.Email = e;
            }
            if (r.Address != null) s.Address = TextClean.Line(r.Address, 300);
            if (r.Hours != null) s.Hours = TextClean.Line(r.Hours, 100);

            // Audit stores that contact details changed, not the values (no PII in audit_log).
            Audit.Add(db, AuthSetup.ActorOf(ctx.User), "seller.update", "seller", s.Id,
                new { before.Status, has_wa = before.WhatsappE164.Length > 0, has_email = before.Email.Length > 0 },
                new { s.Status, has_wa = s.WhatsappE164.Length > 0, has_email = s.Email.Length > 0 }, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return Results.Json(new { ok = true });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/sellers/{id}/users", async (HttpContext ctx, string id, AppDbContext db, UserManager<ApplicationUser> users,
            IOptions<AuthOptions> opt, TimeProvider clock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<InviteRequest>(ctx.Request, 1024, ct);
            var email = TextClean.Line(body.Value?.Email, 120);
            if (!TextClean.IsEmail(email)) return Fail(400, "Invalid email");
            if (!await db.Sellers.AnyAsync(s => s.Id == id, ct)) return Fail(404, "Seller not found");
            if (await users.FindByEmailAsync(email) != null) return Fail(409, "A user with this email already exists");

            var user = new ApplicationUser { UserName = email, Email = email, SellerId = id, LockoutEnabled = true };
            var created = await users.CreateAsync(user);
            if (!created.Succeeded) return Fail(400, string.Join("; ", created.Errors.Select(e => e.Description)));
            await users.AddToRoleAsync(user, Roles.Seller);
            Audit.Add(db, AuthSetup.ActorOf(ctx.User), "user.invite", "user", user.Id, null, new { seller_id = id }, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            var link = await AuthEndpoints.InviteLinkAsync(users, user, opt.Value);
            return Results.Json(new { ok = true, user_id = user.Id, invite_link = link, expires_days = opt.Value.InviteDays });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/users/{id}/reinvite", async (HttpContext ctx, string id, UserManager<ApplicationUser> users, IOptions<AuthOptions> opt) =>
        {
            var user = await users.FindByIdAsync(id);
            if (user == null || user.SellerId == null) return Fail(404, "User not found");
            return Results.Json(new { ok = true, invite_link = await AuthEndpoints.InviteLinkAsync(users, user, opt.Value) });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/users/{id}/disable", async (HttpContext ctx, string id, UserManager<ApplicationUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(id);
            if (user == null || user.SellerId == null) return Fail(404, "User not found");
            await users.SetLockoutEnabledAsync(user, true);
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
            await users.UpdateSecurityStampAsync(user); // ends existing sessions at the next stamp check
            Audit.Add(db, AuthSetup.ActorOf(ctx.User), "user.disable", "user", user.Id, null, null, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return Results.Json(new { ok = true });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/users/{id}/enable", async (HttpContext ctx, string id, UserManager<ApplicationUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(id);
            if (user == null || user.SellerId == null) return Fail(404, "User not found");
            await users.SetLockoutEndDateAsync(user, null);
            await users.ResetAccessFailedCountAsync(user);
            Audit.Add(db, AuthSetup.ActorOf(ctx.User), "user.enable", "user", user.Id, null, null, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return Results.Json(new { ok = true });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        // ---- applications

        g.MapGet("/applications", async (AppDbContext db, string? status, CancellationToken ct) =>
        {
            var q = db.SellerApplications.AsNoTracking();
            if (!string.IsNullOrEmpty(status)) q = q.Where(a => a.Status == status);
            var rows = await q.OrderByDescending(a => a.CreatedAt).Take(200).ToListAsync(ct);
            return Results.Json(new
            {
                ok = true,
                applications = rows.Select(a => new
                {
                    id = a.Id, application_id = SellerApplicationService.PublicId(a), shop_name = a.ShopName, contact_person = a.ContactPerson,
                    phone = a.Phone, city = a.City, area = a.Area, categories = a.Categories, social_link = a.SocialLink,
                    status = a.Status, created_at = a.CreatedAt, decided_at = a.DecidedAt,
                }),
            });
        });

        g.MapPost("/applications/{id:long}/approve", async (HttpContext ctx, long id, ApplicationDecisionService svc, CancellationToken ct) =>
            Json(await svc.ApproveAsync(id, AuthSetup.ActorOf(ctx.User), ct))).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/applications/{id:long}/reject", async (HttpContext ctx, long id, ApplicationDecisionService svc, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<ReasonRequest>(ctx.Request, 1024, ct);
            return Json(await svc.RejectAsync(id, body.Value?.Reason, AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        // ---- catalog, interest, notifications

        g.MapGet("/products", async (AppDbContext db, CancellationToken ct) =>
            Results.Json(new
            {
                ok = true,
                products = await db.Products.AsNoTracking().OrderBy(p => p.Sku)
                    .Select(p => new { p.Sku, p.Name, p.Brand, p.Category, p.Price, seller_id = p.SellerId, p.Active }).ToListAsync(ct),
            }));

        g.MapPost("/catalog/sync", async (HttpContext ctx, CatalogImportService import, CatalogVerifier verify, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var r = await import.ImportFromDefaultPathsAsync(ct);
            var check = await verify.VerifyAgainstProductsJsonAsync(ct);
            Audit.Add(db, AuthSetup.ActorOf(ctx.User), "catalog.sync", "catalog", "products.json", null,
                new { r.SellersUpserted, r.ProductsUpserted, r.ProductsDeactivated, check.Ok }, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return Results.Json(new
            {
                ok = check.Ok, sellers = r.SellersUpserted, products = r.ProductsUpserted, deactivated = r.ProductsDeactivated,
                error = check.Ok ? null : "Catalog differs from products.json after import",
            });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapGet("/interest", async (AppDbContext db, TimeProvider clock, int? days, CancellationToken ct) =>
            Results.Json(await InterestAsync(db, clock, days, null, ct)));

        g.MapGet("/notifications", async (AppDbContext db, string? status, CancellationToken ct) =>
        {
            var q = db.OutboxNotifications.AsNoTracking();
            q = string.IsNullOrEmpty(status) ? q.Where(n => n.Status != OutboxStatus.Sent) : q.Where(n => n.Status == status);
            var rows = await q.OrderByDescending(n => n.Id).Take(200)
                .Select(n => new
                {
                    n.Id, order_id = n.OrderId, sub_order_id = n.SubOrderId, n.Channel, n.Status, n.Attempts,
                    next_attempt_at = n.NextAttemptAt, last_error = n.LastError, created_at = n.CreatedAt, n.Payload,
                }).ToListAsync(ct);
            return Results.Json(new { ok = true, notifications = rows });
        });

        g.MapPost("/notifications/{id:long}/retry", async (HttpContext ctx, long id, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var n = await db.OutboxNotifications.Where(x => x.Id == id && x.Status != OutboxStatus.Sent && x.Status != OutboxStatus.Sending)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, OutboxStatus.Pending).SetProperty(x => x.Attempts, 0)
                    .SetProperty(x => x.NextAttemptAt, now).SetProperty(x => x.AttentionAlertedAt, (DateTimeOffset?)null), ct);
            if (n == 0) return Fail(409, "Notification is already sent or being sent");
            Audit.Add(db, AuthSetup.ActorOf(ctx.User), "notification.retry", "outbox", id.ToString(CultureInfo.InvariantCulture), null, null, now);
            await db.SaveChangesAsync(ct);
            return Results.Json(new { ok = true });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/notifications/{id:long}/resolve", async (HttpContext ctx, long id, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var n = await db.OutboxNotifications.Where(x => x.Id == id && x.Status != OutboxStatus.Sent && x.Status != OutboxStatus.Sending)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, OutboxStatus.Sent).SetProperty(x => x.SentVia, "manual")
                    .SetProperty(x => x.SentAt, now), ct);
            if (n == 0) return Fail(409, "Notification is already sent or being sent");
            Audit.Add(db, AuthSetup.ActorOf(ctx.User), "notification.resolve", "outbox", id.ToString(CultureInfo.InvariantCulture), null, null, now);
            await db.SaveChangesAsync(ct);
            return Results.Json(new { ok = true });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        // ---- stock counting (owner only: purchase rates and suppliers never leave this group)
        StockEndpoints.Map(g);
    }

    static IQueryable<Order> OwnerOrderQuery(AppDbContext db, string? status, string? sellerId, string? q, string? from, string? to)
    {
        var query = db.Orders.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) query = query.Where(o => o.SubOrders.Any(s => s.Status == status));
        if (!string.IsNullOrEmpty(sellerId)) query = query.Where(o => o.SubOrders.Any(s => s.SellerId == sellerId));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(o => o.Id.Contains(term) || o.CustomerPhone.Contains(term) || o.CustomerName.Contains(term));
        }
        if (DateOnly.TryParse(from, CultureInfo.InvariantCulture, out var f))
        {
            var start = NotificationDispatcher.PakistanMidnightUtc(f);
            query = query.Where(o => o.CreatedAt >= start);
        }
        if (DateOnly.TryParse(to, CultureInfo.InvariantCulture, out var t))
        {
            var end = NotificationDispatcher.PakistanMidnightUtc(t.AddDays(1));
            query = query.Where(o => o.CreatedAt < end);
        }
        return query;
    }

    static async Task<object> InterestAsync(AppDbContext db, TimeProvider clock, int? days, string? sellerId, CancellationToken ct)
    {
        var n = Math.Clamp(days ?? 7, 1, 90);
        var today = PkToday(clock);
        var from = today.AddDays(-(n - 1));
        var q = db.EventDaily.AsNoTracking().Where(e => e.Date >= from);
        if (sellerId != null) q = q.Where(e => e.SellerId == sellerId);
        var rows = await q.OrderByDescending(e => e.Date).ThenBy(e => e.Sku).ToListAsync(ct);
        var names = await db.Products.AsNoTracking().Select(p => new { p.Sku, p.Name }).ToDictionaryAsync(p => p.Sku, p => p.Name, ct);
        return new
        {
            ok = true,
            approximate = true,
            from = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            rows = rows.Select(e => new
            {
                date = e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), sku = e.Sku, name = names.GetValueOrDefault(e.Sku, e.Sku),
                seller_id = e.SellerId, views = e.Views, add_to_cart = e.AddToCart, checkout_started = e.CheckoutStarted,
                orders = e.Orders, whatsapp_clicks = e.WhatsappClicks,
            }),
        };
    }

    // ===================================================================== seller (scoped by claim)

    static string SellerOf(HttpContext ctx) => ctx.User.FindFirst(PanelClaims.SellerId)!.Value; // policy guarantees it

    static void MapSeller(RouteGroupBuilder g)
    {
        g.MapGet("/orders", async (HttpContext ctx, AppDbContext db, string? status, int? page, CancellationToken ct) =>
        {
            var sellerId = SellerOf(ctx);
            var q = db.SubOrders.AsNoTracking().Where(s => s.SellerId == sellerId);
            if (!string.IsNullOrEmpty(status)) q = q.Where(s => s.Status == status);
            var p = Math.Max(1, page ?? 1);
            var rows = await q
                .OrderBy(s => s.Status == "new" ? 0 : s.Status == "confirmed" ? 1 : s.Status == "dispatched" ? 2 : 3)
                .ThenByDescending(s => s.Order!.CreatedAt)
                .Skip((p - 1) * 50).Take(50)
                .Select(s => new
                {
                    id = s.Id, created_at = s.Order!.CreatedAt, status = s.Status, subtotal = s.Subtotal, shipping = s.Shipping, total = s.Total,
                    items = s.Items.Sum(i => i.Qty), customer_name = s.Order.CustomerName, city = s.Order.City,
                }).ToListAsync(ct);
            return Results.Json(new { ok = true, page = p, orders = rows });
        });

        g.MapGet("/orders/{id}", async (HttpContext ctx, string id, AppDbContext db, CancellationToken ct) =>
        {
            var sellerId = SellerOf(ctx);
            var s = await db.SubOrders.AsNoTracking().Include(x => x.Order).Include(x => x.Items)
                .SingleOrDefaultAsync(x => x.Id == id && x.SellerId == sellerId, ct);
            if (s == null) return Fail(404, "Order not found"); // other sellers' orders look exactly like missing ones
            var o = s.Order!;
            var history = await db.AuditLog.AsNoTracking().Where(a => a.Entity == "sub_order" && a.EntityId == id)
                .OrderBy(a => a.At).Select(a => new { a.Action, a.AfterJson, a.At }).ToListAsync(ct);
            return Results.Json(new
            {
                ok = true,
                order = new
                {
                    id = s.Id, created_at = o.CreatedAt, status = s.Status, status_reason = s.StatusReason, delivered_at = s.DeliveredAt,
                    subtotal = s.Subtotal, shipping = s.Shipping, total = s.Total,
                    customer_name = o.CustomerName, customer_phone = o.CustomerPhone, city = o.City, address = o.Address, car_model = o.CarModel,
                    items = s.Items.OrderBy(i => i.Id).Select(i => new { i.Sku, i.Name, i.Qty, unit_price = i.UnitPrice, line_total = i.LineTotal }),
                    next_statuses = SubOrderStatusService.SellerFlow.GetValueOrDefault(s.Status, []),
                },
                history,
            });
        });

        g.MapPost("/orders/{id}/status", async (HttpContext ctx, string id, SubOrderStatusService svc, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<StatusRequest>(ctx.Request, 2048, ct);
            if (!body.Ok) return Fail(400, "invalid_request");
            return Json(await svc.ChangeAsync(id, body.Value!.Status, body.Value.Reason, AuthSetup.ActorOf(ctx.User), SellerOf(ctx), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapGet("/interest", async (HttpContext ctx, AppDbContext db, TimeProvider clock, int? days, CancellationToken ct) =>
            Results.Json(await InterestAsync(db, clock, days, SellerOf(ctx), ct)));

        g.MapGet("/profile", async (HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        {
            var s = await db.Sellers.AsNoTracking().SingleAsync(x => x.Id == SellerOf(ctx), ct);
            return Results.Json(new { ok = true, seller = new { id = s.Id, name = s.Name, city = s.City, status = s.Status } });
        });
    }
}
