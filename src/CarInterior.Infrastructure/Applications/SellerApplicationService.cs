using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Notifications;
using CarInterior.Infrastructure.Orders;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarInterior.Infrastructure.Applications;

public sealed class ApplicationOptions
{
    public const string Section = "SellerApplications";
    public int PerPhoneWindowMinutes { get; set; } = 10;
    public int PerDay { get; set; } = 50;
}

public sealed class SellerApplicationRequest
{
    [JsonPropertyName("shop_name")] public string? ShopName { get; set; }
    [JsonPropertyName("contact_person")] public string? ContactPerson { get; set; }
    [JsonPropertyName("contact_phone")] public string? ContactPhone { get; set; }
    [JsonPropertyName("city")] public string? City { get; set; }
    [JsonPropertyName("area")] public string? Area { get; set; }
    [JsonPropertyName("categories")] public string? Categories { get; set; }
    [JsonPropertyName("social_link")] public string? SocialLink { get; set; }
    [JsonPropertyName("consent")] public bool? Consent { get; set; }
    [JsonPropertyName("website")] public string? Website { get; set; }
    [JsonPropertyName("hp_website")] public string? HpWebsite { get; set; }
    [JsonPropertyName("company")] public string? Company { get; set; }
    [JsonPropertyName("turnstile_token")] public string? TurnstileToken { get; set; }
}

public sealed record ApplicationCreatedResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("application_id")] string ApplicationId);

/// <summary>POST /api/v1/seller-applications: GAS validation (03 mobile, https FB/IG only, consent), limits (MP-020), one owner alert.</summary>
public sealed partial class SellerApplicationService(
    AppDbContext db,
    IOptions<ApplicationOptions> options,
    TimeProvider clock,
    ILogger<SellerApplicationService> log)
{
    public const string FillAll = "Please fill in all required fields";
    public const string PhoneInvalid = "Mobile must be 11 digits starting with 03";
    public const string ConsentRequired = "Please agree to be contacted";
    public const string SocialInvalid = "Social link must be an https:// Facebook or Instagram link";
    public const string PerPhone = "We already received an application from this number in the last 10 minutes";
    public const string Paused = "Applications are temporarily paused; please try again later";

    /// <summary>pg_advisory_xact_lock key that serialises application intake ("CIAPPLY").</summary>
    const long ApplicationLockKey = 0x43494150504C59;

    public static string PublicId(SellerApplication a) => $"APP-{TimeZoneHelper.ToPakistan(a.CreatedAt):yyMMdd}-{a.Id:D4}";

    public async Task<OrderOutcome> CreateAsync(SellerApplicationRequest req, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(req.Website) || !string.IsNullOrWhiteSpace(req.HpWebsite) || !string.IsNullOrWhiteSpace(req.Company))
            return OrderOutcome.Fail(400, OrderErrors.Rejected);

        var app = new SellerApplication
        {
            ShopName = TextClean.Line(req.ShopName, 80),
            ContactPerson = TextClean.Line(req.ContactPerson, 60),
            Phone = TextClean.PkMobile(req.ContactPhone),
            City = TextClean.Line(req.City, 60),
            Area = TextClean.Line(req.Area, 120),
            Categories = TextClean.Line(req.Categories, 200),
            Consent = req.Consent == true,
            Status = "pending",
        };
        if (app.ShopName.Length == 0 || app.ContactPerson.Length == 0 || app.City.Length == 0 || app.Area.Length == 0 || app.Categories.Length == 0)
            return OrderOutcome.Fail(400, FillAll);
        if (app.Phone.Length == 0) return OrderOutcome.Fail(400, PhoneInvalid);
        if (!app.Consent) return OrderOutcome.Fail(400, ConsentRequired);
        var link = (req.SocialLink ?? "").Trim();
        if (link.Length > 0)
        {
            if (!SocialRegex().IsMatch(link)) return OrderOutcome.Fail(400, SocialInvalid);
            app.SocialLink = TextClean.Line(link, 200);
        }

        var now = clock.GetUtcNow();
        // Checks, the application row and its owner alert happen in ONE transaction under an advisory lock: a double
        // click can't create two applications, the daily cap holds under bursts, and the application is never saved
        // without its owner alert.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [ApplicationLockKey], ct);
        var phoneSince = now.AddMinutes(-options.Value.PerPhoneWindowMinutes);
        if (await db.SellerApplications.AnyAsync(a => a.Phone == app.Phone && a.CreatedAt >= phoneSince, ct))
            return OrderOutcome.Fail(429, PerPhone);
        var dayStart = NotificationDispatcher.PakistanMidnightUtc(TimeZoneHelper.PakistanToday(now));
        if (await db.SellerApplications.CountAsync(a => a.CreatedAt >= dayStart, ct) >= options.Value.PerDay)
        {
            log.LogWarning("Seller application daily limit reached ({Limit})", options.Value.PerDay);
            return OrderOutcome.Fail(429, Paused);
        }

        app.CreatedAt = now;
        db.SellerApplications.Add(app);
        await db.SaveChangesAsync(ct);

        var publicId = PublicId(app);
        var linkText = app.SocialLink.Length > 0 ? ", " + app.SocialLink : "";
        db.OutboxNotifications.Add(new OutboxNotification
        {
            Channel = OutboxChannels.AlertOwner,
            Status = OutboxStatus.Pending,
            NextAttemptAt = now,
            CreatedAt = now,
            Payload = TextClean.Line(
                $"New seller application {publicId}: {app.ShopName} ({app.City}, {app.Area}), {app.ContactPerson} {app.Phone}, "
                + $"categories: {app.Categories}{linkText}. Review it in the panel.", 1900),
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        log.LogInformation("Seller application {Id} received from {Phone}", publicId, TextClean.MaskPhone(app.Phone));
        return new OrderOutcome(201, new ApplicationCreatedResponse(true, publicId));
    }

    [GeneratedRegex("^https://(www\\.|m\\.)?(facebook|instagram)\\.com/[^\\s\"'<>]{1,150}$", RegexOptions.IgnoreCase)]
    private static partial Regex SocialRegex();
}
