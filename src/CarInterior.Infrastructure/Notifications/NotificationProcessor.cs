using System.Globalization;
using System.Text;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarInterior.Infrastructure.Notifications;

public static class OutboxChannels
{
    public const string WaSeller = "wa_seller";
    public const string MailSeller = "mail_seller";
    public const string WaOwner = "wa_owner";
    public const string MailOwner = "mail_owner";
    public const string AlertOwner = "alert_owner";
}

public static class OutboxStatus
{
    public const string Pending = "pending";
    public const string Sending = "sending";
    public const string Sent = "sent";
    public const string FailedRetry = "failed_retry";
    public const string NeedsManual = "needs_manual";
    public const string GaveUp = "gave_up";
}

/// <summary>Last worker run, shown on the owner dashboard (BE-P4).</summary>
public sealed class WorkerStatus
{
    public DateTimeOffset? LastRunAt { get; set; }
    public string LastError { get; set; } = "";
    public int LastClaimed { get; set; }
}

public sealed record RunSummary(int Reclaimed, int Claimed, int Sent, bool AttentionSent, int DigestsSent);

/// <summary>
/// One pass of the notification worker (spec §5). Claim with FOR UPDATE SKIP LOCKED, send OUTSIDE any transaction,
/// record the result. Seller: WhatsApp, else email; done when either succeeds (MP-030). No channel possible →
/// needs_manual (MP-033). Caps → failed_retry without using an attempt (MP-031). Transient → backoff, max attempts → gave_up.
/// </summary>
public sealed class NotificationProcessor(
    AppDbContext db,
    NotificationDispatcher send,
    IOptions<NotificationOptions> options,
    TimeProvider clock,
    WorkerStatus status,
    ILogger<NotificationProcessor> log)
{
    NotificationOptions Opt => options.Value;

    public async Task<RunSummary> RunOnceAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var reclaimed = await ReclaimStuckSendingAsync(now, ct);
        var claimed = await ClaimAsync(now, ct);
        var sent = 0;
        foreach (var row in claimed)
        {
            try
            {
                if (await ProcessAsync(row, ct)) sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Outbox row {Id} failed unexpectedly", row.Id);
                await FinishAsync(row, [SendResult.Transient("internal_error")], ct);
            }
        }

        var attention = await AttentionDigestAsync(ct);
        var digests = await DailyDigestAsync(ct);

        status.LastRunAt = clock.GetUtcNow();
        status.LastClaimed = claimed.Count;
        status.LastError = "";
        return new RunSummary(reclaimed, claimed.Count, sent, attention, digests);
    }

    // ------------------------------------------------------------------ claim / reclaim

    async Task<int> ReclaimStuckSendingAsync(DateTimeOffset now, CancellationToken ct)
    {
        // A row left in 'sending' means the worker died or hung mid-send. That counts as an attempt, so a row that keeps
        // crashing the worker ends as gave_up (and the owner hears about it) instead of being re-sent forever.
        var before = now.AddMinutes(-Opt.ReclaimSendingAfterMinutes);
        var max = Opt.MaxAttempts;
        var stuck = db.OutboxNotifications.Where(n => n.Status == OutboxStatus.Sending && n.ClaimedAt < before);
        var gaveUp = await stuck.Where(n => n.Attempts + 1 >= max).ExecuteUpdateAsync(u => u
            .SetProperty(n => n.Status, OutboxStatus.GaveUp)
            .SetProperty(n => n.Attempts, n => n.Attempts + 1)
            .SetProperty(n => n.ClaimedAt, (DateTimeOffset?)null)
            .SetProperty(n => n.AttentionAlertedAt, (DateTimeOffset?)null)
            .SetProperty(n => n.LastError, "worker stopped while sending; may have been delivered"), ct);
        var retried = await stuck.Where(n => n.Attempts + 1 < max).ExecuteUpdateAsync(u => u
            .SetProperty(n => n.Status, OutboxStatus.Pending)
            .SetProperty(n => n.Attempts, n => n.Attempts + 1)
            .SetProperty(n => n.ClaimedAt, (DateTimeOffset?)null), ct);
        return gaveUp + retried;
    }

    async Task<List<OutboxNotification>> ClaimAsync(DateTimeOffset now, CancellationToken ct)
    {
        // Single statement: rows another worker has locked are skipped, so a row is never claimed twice.
        return await db.OutboxNotifications.FromSqlRaw(
                """
                UPDATE outbox_notifications SET status = 'sending', claimed_at = {0}
                WHERE id IN (
                    SELECT id FROM outbox_notifications
                    WHERE status IN ('pending', 'failed_retry') AND (next_attempt_at IS NULL OR next_attempt_at <= {0})
                    ORDER BY id
                    LIMIT {1}
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """, now, Opt.BatchSize)
            .AsNoTracking()
            .ToListAsync(ct);
    }

    // ------------------------------------------------------------------ per row

    async Task<bool> ProcessAsync(OutboxNotification row, CancellationToken ct)
    {
        var results = row.Channel switch
        {
            OutboxChannels.WaSeller or OutboxChannels.MailSeller => await SellerNewOrderAsync(row, ct),
            OutboxChannels.WaOwner or OutboxChannels.MailOwner => await OwnerNewOrderAsync(row, ct),
            OutboxChannels.AlertOwner => await OwnerAlertAsync(row, ct),
            _ => [SendResult.Permanent("unknown_channel")],
        };
        return await FinishAsync(row, results, ct);
    }

    async Task<List<SendResult>> SellerNewOrderAsync(OutboxNotification row, CancellationToken ct)
    {
        var sub = await db.SubOrders.AsNoTracking()
            .Include(s => s.Order).Include(s => s.Items).Include(s => s.Seller)
            .SingleOrDefaultAsync(s => s.Id == row.SubOrderId, ct);
        if (sub?.Order == null || sub.Seller == null) return [SendResult.Permanent("sub_order_missing")];
        var o = sub.Order;
        var items = string.Join("; ", sub.Items.OrderBy(i => i.Id).Select(i => $"{i.Name} ({i.Sku}) x{i.Qty}"));
        var results = new List<SendResult>();

        if (row.Channel == OutboxChannels.WaSeller)
        {
            var wa = await send.WhatsAppAsync("new_order_seller", sub.Seller.WhatsappE164, Opt.WhatsApp.TemplateNewOrderSeller,
                [sub.Id, items, Rs(sub.Total) + " COD", o.CustomerName, o.CustomerPhone, o.City + ", " + o.Address], null, ct);
            if (wa.IsSent) return [wa];
            results.Add(wa);
        }

        var body = new StringBuilder()
            .AppendLine($"New Cash on Delivery order for {sub.Seller.Name}.")
            .AppendLine()
            .AppendLine($"Order: {sub.Id}")
            .AppendLine($"Items: {items}")
            .AppendLine($"Goods: {Rs(sub.Subtotal)} + {Delivery(sub.Shipping)} = collect {Rs(sub.Total)} on delivery")
            .AppendLine()
            .AppendLine($"Customer: {o.CustomerName}")
            .AppendLine($"Mobile: {o.CustomerPhone}")
            .AppendLine($"City: {o.City}")
            .AppendLine($"Address: {o.Address}")
            .AppendLine(o.CarModel.Length > 0 ? $"Car: {o.CarModel}" : "")
            .AppendLine()
            .AppendLine("Please call the customer to confirm, then update the status in your seller panel:")
            .AppendLine(Opt.PanelUrl)
            .ToString();
        results.Add(await send.EmailAsync("new_order_seller", sub.Seller.Email, $"New COD order {sub.Id} ({Rs(sub.Total)})", body, null, ct));
        return results;
    }

    async Task<List<SendResult>> OwnerNewOrderAsync(OutboxNotification row, CancellationToken ct)
    {
        var o = await db.Orders.AsNoTracking()
            .Include(x => x.SubOrders).ThenInclude(s => s.Seller)
            .Include(x => x.SubOrders).ThenInclude(s => s.Items)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == row.OrderId, ct);
        if (o == null) return [SendResult.Permanent("order_missing")];
        var sellers = string.Join("; ", o.SubOrders.OrderBy(s => s.Id).Select(s => $"{s.Seller?.Name ?? s.SellerId} {Rs(s.Total)}"));
        var results = new List<SendResult>();

        if (row.Channel == OutboxChannels.WaOwner)
        {
            var wa = await send.WhatsAppAsync("new_order_owner", Opt.Owner.WhatsappE164, Opt.WhatsApp.TemplateNewOrderOwner,
                [o.Id, Rs(o.Total), sellers, o.City], null, ct);
            if (wa.IsSent) return [wa];
            results.Add(wa);
        }

        var sb = new StringBuilder()
            .AppendLine($"New order {o.Id}: {Rs(o.Total)} COD ({o.SubOrders.Count} shop(s), {Delivery(o.DeliveryTotal)}).")
            .AppendLine($"Customer: {o.CustomerName}, {o.CustomerPhone}, {o.City}")
            .AppendLine($"Address: {o.Address}")
            .AppendLine($"Source: {(o.UtmSource.Length > 0 ? o.UtmSource : "(direct)")}{(o.Affiliate.Length > 0 ? ", affiliate " + o.Affiliate : "")}")
            .AppendLine();
        foreach (var s in o.SubOrders.OrderBy(s => s.Id))
        {
            sb.AppendLine($"{s.Id} → {s.Seller?.Name ?? s.SellerId}: {Rs(s.Total)}");
            foreach (var i in s.Items.OrderBy(i => i.Id)) sb.AppendLine($"  - {i.Name} ({i.Sku}) x{i.Qty} @ {Rs(i.UnitPrice)}");
        }
        sb.AppendLine().AppendLine(Opt.PanelUrl);
        results.Add(await send.EmailAsync("new_order_owner", Opt.Owner.Email, $"New order {o.Id} ({Rs(o.Total)})", sb.ToString(), null, ct));
        return results;
    }

    async Task<List<SendResult>> OwnerAlertAsync(OutboxNotification row, CancellationToken ct)
    {
        var wa = await send.WhatsAppAsync("owner_alert", Opt.Owner.WhatsappE164, Opt.WhatsApp.TemplateOwnerAlert, [row.Payload], null, ct);
        if (wa.IsSent) return [wa];
        var mail = await send.EmailAsync("owner_alert", Opt.Owner.Email, "[Action needed] CarInterior.pk", row.Payload + "\n\n" + Opt.PanelUrl, null, ct);
        return [wa, mail];
    }

    /// <summary>Records the outcome. Returns true when the message was delivered on some channel.</summary>
    async Task<bool> FinishAsync(OutboxNotification row, IReadOnlyList<SendResult> results, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = Truncate(string.Join("; ", results.Where(r => !r.IsSent).Select(r => r.Detail)), 500);
        var q = db.OutboxNotifications.Where(n => n.Id == row.Id && n.Status == OutboxStatus.Sending);

        var delivered = results.FirstOrDefault(r => r.IsSent);
        if (delivered != null)
        {
            var via = ReferenceEquals(results[0], delivered) && row.Channel is OutboxChannels.WaSeller or OutboxChannels.WaOwner or OutboxChannels.AlertOwner
                ? NotificationDispatcher.ViaWhatsApp
                : NotificationDispatcher.ViaEmail;
            await q.ExecuteUpdateAsync(u => u
                .SetProperty(n => n.Status, OutboxStatus.Sent)
                .SetProperty(n => n.SentVia, via)
                .SetProperty(n => n.SentAt, now)
                .SetProperty(n => n.LastError, errors), ct);
            return true;
        }

        if (results.Count > 0 && results.All(r => r.Outcome == SendOutcome.Permanent))
        {
            log.LogWarning("Outbox row {Id} ({Channel}) needs manual handling: {Errors}", row.Id, row.Channel, errors);
            await q.ExecuteUpdateAsync(u => u
                .SetProperty(n => n.Status, OutboxStatus.NeedsManual)
                .SetProperty(n => n.AttentionAlertedAt, (DateTimeOffset?)null)
                .SetProperty(n => n.LastError, errors), ct);
            return false;
        }

        var capped = results.Where(r => r.Outcome == SendOutcome.Capped && r.RetryAt != null).ToList();
        if (capped.Count > 0)
        {
            var retryAt = capped.Min(r => r.RetryAt!.Value);
            await q.ExecuteUpdateAsync(u => u
                .SetProperty(n => n.Status, OutboxStatus.FailedRetry)
                .SetProperty(n => n.NextAttemptAt, retryAt)
                .SetProperty(n => n.ClaimedAt, (DateTimeOffset?)null)
                .SetProperty(n => n.LastError, errors), ct);
            return false;
        }

        var attempts = row.Attempts + 1;
        if (attempts >= Opt.MaxAttempts)
        {
            log.LogWarning("Outbox row {Id} ({Channel}) gave up after {Attempts} attempts: {Errors}", row.Id, row.Channel, attempts, errors);
            await q.ExecuteUpdateAsync(u => u
                .SetProperty(n => n.Status, OutboxStatus.GaveUp)
                .SetProperty(n => n.Attempts, attempts)
                .SetProperty(n => n.AttentionAlertedAt, (DateTimeOffset?)null)
                .SetProperty(n => n.LastError, errors), ct);
            return false;
        }
        var next = now.AddMinutes(Math.Pow(2, attempts)); // 2, 4, 8, 16 min
        await q.ExecuteUpdateAsync(u => u
            .SetProperty(n => n.Status, OutboxStatus.FailedRetry)
            .SetProperty(n => n.Attempts, attempts)
            .SetProperty(n => n.NextAttemptAt, next)
            .SetProperty(n => n.ClaimedAt, (DateTimeOffset?)null)
            .SetProperty(n => n.LastError, errors), ct);
        return false;
    }

    // ------------------------------------------------------------------ owner attention digest (MP-023 / MP-034)

    async Task<bool> AttentionDigestAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var stuckBefore = now.AddMinutes(-Opt.StuckAfterMinutes);
        var rows = await db.OutboxNotifications.AsNoTracking()
            .Where(n => n.AttentionAlertedAt == null
                        && (n.Status == OutboxStatus.NeedsManual || n.Status == OutboxStatus.GaveUp
                            || ((n.Status == OutboxStatus.Pending || n.Status == OutboxStatus.FailedRetry || n.Status == OutboxStatus.Sending)
                                && n.CreatedAt < stuckBefore)))
            .OrderBy(n => n.Id)
            .Take(50)
            .ToListAsync(ct);
        if (rows.Count == 0) return false;

        var since = now.AddMinutes(-Opt.AttentionMinIntervalMinutes);
        if (await db.NotificationLog.AnyAsync(l => l.Kind == "attention" && l.Via != "none" && l.SentAt > since, ct)) return false;

        string Describe(OutboxNotification n) =>
            $"[{(n.Status is OutboxStatus.NeedsManual or OutboxStatus.GaveUp ? n.Status : "stuck")}] {n.SubOrderId ?? n.OrderId ?? "alert"} {n.Channel}"
            + (n.LastError.Length > 0 ? $" ({n.LastError})" : "");
        var summary = $"{rows.Count} notification(s) need attention: " + string.Join("; ", rows.Take(5).Select(Describe))
                      + (rows.Count > 5 ? "; …" : "");
        var full = "These customer/shop notifications were NOT delivered automatically. Call the shop or customer, then fix the cause "
                   + "(missing WhatsApp/email, WhatsApp or SMTP settings).\n\n" + string.Join("\n", rows.Select(Describe)) + "\n\n" + Opt.PanelUrl;

        var wa = await send.WhatsAppAsync("attention", Opt.Owner.WhatsappE164, Opt.WhatsApp.TemplateOwnerAlert, [summary], null, ct);
        var ok = wa.IsSent;
        if (!ok)
        {
            var mail = await send.EmailAsync("attention", Opt.Owner.Email, $"[Action needed] {rows.Count} notification(s) not delivered", full, null, ct);
            ok = mail.IsSent;
            if (!ok) log.LogError("Attention digest could not reach the owner ({Wa}; {Mail}): {Summary}", wa.Detail, mail.Detail, summary);
        }
        if (!ok) return false;

        var ids = rows.Select(r => r.Id).ToList();
        await db.OutboxNotifications.Where(n => ids.Contains(n.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.AttentionAlertedAt, now), ct);
        return true;
    }

    // ------------------------------------------------------------------ daily interest digest (MP-008)

    async Task<int> DailyDigestAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var pkNow = TimeZoneHelper.ToPakistan(now);
        if (pkNow.Hour < Opt.DailyDigestHourPk) return 0;
        var day = DateOnly.FromDateTime(pkNow.DateTime);
        var dayStart = NotificationDispatcher.PakistanMidnightUtc(day);
        var dayEnd = NotificationDispatcher.PakistanMidnightUtc(day.AddDays(1));
        var dayText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var sellers = await db.Sellers.AsNoTracking().Where(s => s.Status == "active").OrderBy(s => s.Id).ToListAsync(ct);
        var sent = 0;
        foreach (var seller in sellers)
        {
            var key = $"digest:{seller.Id}:{dayText}";
            if (await send.AlreadySentAsync(key, ct)) continue;

            var evRows = await db.EventDaily.AsNoTracking().Where(e => e.Date == day && e.SellerId == seller.Id).ToListAsync(ct);
            var ev = evRows.Count == 0 ? null : new
            {
                Views = evRows.Sum(e => e.Views),
                Carts = evRows.Sum(e => e.AddToCart),
                Checkouts = evRows.Sum(e => e.CheckoutStarted),
                Wa = evRows.Sum(e => e.WhatsappClicks),
            };
            var orders = await db.SubOrders.CountAsync(s => s.SellerId == seller.Id && s.Order!.CreatedAt >= dayStart && s.Order.CreatedAt < dayEnd, ct);
            var views = ev?.Views ?? 0;
            var carts = ev?.Carts ?? 0;
            if (views == 0 && carts == 0 && orders == 0 && (ev?.Checkouts ?? 0) == 0 && (ev?.Wa ?? 0) == 0) continue; // only sellers with activity

            var wa = await send.WhatsAppAsync("digest", seller.WhatsappE164, Opt.WhatsApp.TemplateDailyDigest,
                [dayText, views.ToString(CultureInfo.InvariantCulture), carts.ToString(CultureInfo.InvariantCulture), orders.ToString(CultureInfo.InvariantCulture)], key, ct);
            if (wa.IsSent) { sent++; continue; }

            var body = $"Your products on CarInterior.pk today ({dayText}, approximate):\n\n"
                       + $"Product views: {views}\nAdded to cart: {carts}\nCheckouts started: {ev?.Checkouts ?? 0}\n"
                       + $"WhatsApp clicks: {ev?.Wa ?? 0}\nOrders: {orders}\n\nCounts are approximate (anonymous visitors, once per product per day).\n{Opt.PanelUrl}";
            var mail = await send.EmailAsync("digest", seller.Email, $"Your CarInterior.pk interest today ({dayText})", body, key, ct);
            if (mail.IsSent) { sent++; continue; }

            if (wa.Outcome == SendOutcome.Permanent && mail.Outcome == SendOutcome.Permanent)
            {
                // No channel can ever reach this seller today: record it so we don't retry every 15 s until midnight.
                log.LogInformation("Daily digest for {Seller} skipped: {Wa}; {Mail}", seller.Id, wa.Detail, mail.Detail);
                await send.MarkHandledAsync("digest_skipped", key, ct);
            }
        }
        return sent;
    }

    static string Rs(int amount) => "Rs " + amount.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>The saved delivery fee in words: a sub-order whose shop's items reached the free-delivery threshold has 0.</summary>
    static string Delivery(int fee) => fee == 0 ? "free delivery" : "delivery " + Rs(fee);

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
