using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CarInterior.Infrastructure.Notifications;

/// <summary>
/// The only way the app sends anything. Checks configuration first (a permanent problem wins over a cap), then the
/// per-channel caps (MP-031), sends, and records every successful send in <c>notification_log</c>.
/// </summary>
public sealed class NotificationDispatcher(
    AppDbContext db,
    IWhatsAppSender whatsApp,
    IEmailSender email,
    IOptions<NotificationOptions> options,
    TimeProvider clock,
    ILogger<NotificationDispatcher> log)
{
    public const string ViaWhatsApp = "wa";
    public const string ViaEmail = "email";

    NotificationOptions Opt => options.Value;

    /// <summary>WhatsApp template parameters: one line, no tabs/newlines, max 200 chars, never empty (MP-018).</summary>
    public static string Param(string? value)
    {
        var s = TextClean.Line(value, 200);
        return s.Length == 0 ? "-" : s;
    }

    public async Task<SendResult> WhatsAppAsync(string kind, string? toE164, string template, IEnumerable<string?> parameters,
        string? dedupeKey, CancellationToken ct)
    {
        if (!Opt.WhatsApp.Configured) return SendResult.Permanent("whatsapp_not_configured");
        if (string.IsNullOrWhiteSpace(toE164) || toE164.Count(char.IsAsciiDigit) < 10) return SendResult.Permanent("no_whatsapp_number");
        var capped = await CapAsync(ViaWhatsApp, Opt.Caps.WhatsAppPerHour, Opt.Caps.WhatsAppPerDay, ct);
        if (capped != null) return capped;

        var result = await whatsApp.SendTemplateAsync(toE164, template, parameters.Select(Param).ToList(), ct);
        if (result.IsSent) await RecordAsync(kind, ViaWhatsApp, dedupeKey, ct);
        return result;
    }

    public async Task<SendResult> EmailAsync(string kind, string? to, string subject, string body, string? dedupeKey, CancellationToken ct)
    {
        if (!Opt.Email.Configured) return SendResult.Permanent("email_not_configured");
        if (string.IsNullOrWhiteSpace(to) || !TextClean.IsEmail(to)) return SendResult.Permanent("no_email_address");
        var capped = await CapAsync(ViaEmail, Opt.Caps.EmailPerHour, Opt.Caps.EmailPerDay, ct);
        if (capped != null) return capped;

        var result = await email.SendAsync(to, subject, body, ct);
        if (result.IsSent) await RecordAsync(kind, ViaEmail, dedupeKey, ct);
        return result;
    }

    public Task<bool> AlreadySentAsync(string dedupeKey, CancellationToken ct) =>
        db.NotificationLog.AnyAsync(l => l.DedupeKey == dedupeKey, ct);

    /// <summary>Records a decision (e.g. "digest skipped: no channel") so it is not retried all evening.</summary>
    public Task MarkHandledAsync(string kind, string dedupeKey, CancellationToken ct) => RecordAsync(kind, "none", dedupeKey, ct);

    async Task<SendResult?> CapAsync(string via, int perHour, int perDay, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (perHour <= 0 || perDay <= 0) return new SendResult(SendOutcome.Capped, $"{via}_cap_zero", now.AddHours(1));
        var hourAgo = now.AddHours(-1);
        var lastHour = await db.NotificationLog.Where(l => l.Via == via && l.SentAt > hourAgo)
            .OrderBy(l => l.SentAt).Select(l => l.SentAt).ToListAsync(ct);
        if (lastHour.Count >= perHour)
            return new SendResult(SendOutcome.Capped, $"{via}_hourly_cap", lastHour[^perHour].AddHours(1));

        var pkToday = TimeZoneHelper.PakistanToday(now);
        var dayStart = PakistanMidnightUtc(pkToday);
        var today = await db.NotificationLog.CountAsync(l => l.Via == via && l.SentAt >= dayStart, ct);
        if (today >= perDay)
            return new SendResult(SendOutcome.Capped, $"{via}_daily_cap", PakistanMidnightUtc(pkToday.AddDays(1)));
        return null;
    }

    public static DateTimeOffset PakistanMidnightUtc(DateOnly pkDate)
    {
        var local = pkDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var offset = TimeZoneHelper.PakistanZone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    async Task RecordAsync(string kind, string via, string? dedupeKey, CancellationToken ct)
    {
        var row = new NotificationLog { Kind = kind, Via = via, DedupeKey = dedupeKey, SentAt = clock.GetUtcNow() };
        db.NotificationLog.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The message WAS delivered: never let a bookkeeping failure turn that into a retry (a duplicate send),
            // and never leave the failed row in the context to poison the next SaveChanges in this batch.
            db.Entry(row).State = EntityState.Detached;
            if (ex is not DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } })
                log.LogError(ex, "Sent {Kind} via {Via} but could not record it in notification_log (caps may undercount)", kind, via);
        }
    }
}
