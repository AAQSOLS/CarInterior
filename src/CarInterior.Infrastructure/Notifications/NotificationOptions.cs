namespace CarInterior.Infrastructure.Notifications;

/// <summary>
/// Bound from "Notifications". SECRETS (WhatsApp AccessToken, SMTP Password) come only from environment variables
/// (<c>Notifications__WhatsApp__AccessToken</c>, <c>Notifications__Email__Password</c>) or an ACL-restricted
/// appsettings.Production.json outside the repo (spec §2), never from the repo.
/// </summary>
public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    public bool WorkerEnabled { get; set; } = true;
    public int PollSeconds { get; set; } = 15;
    public int BatchSize { get; set; } = 20;
    public int MaxAttempts { get; set; } = 5;
    /// <summary>Rows left in <c>sending</c> longer than this go back to <c>pending</c> (MP-032).</summary>
    public int ReclaimSendingAfterMinutes { get; set; } = 10;
    /// <summary>Unsent rows older than this count as "stuck" for the attention digest (MP-023).</summary>
    public int StuckAfterMinutes { get; set; } = 15;
    public int AttentionMinIntervalMinutes { get; set; } = 60;
    /// <summary>Hour (Pakistan time) the daily interest digest goes out (MP-008).</summary>
    public int DailyDigestHourPk { get; set; } = 21;
    /// <summary>Shown in seller emails: where they manage the order.</summary>
    public string PanelUrl { get; set; } = "https://panel.carinterior.pk";

    public WhatsAppOptions WhatsApp { get; set; } = new();
    public EmailOptions Email { get; set; } = new();
    public OwnerOptions Owner { get; set; } = new();
    public CapOptions Caps { get; set; } = new();
}

public sealed class WhatsAppOptions
{
    public string ApiBaseUrl { get; set; } = "https://graph.facebook.com/v21.0";
    public string PhoneNumberId { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string TemplateLanguage { get; set; } = "en";
    public string TemplateNewOrderSeller { get; set; } = "new_order_seller";
    public string TemplateNewOrderOwner { get; set; } = "new_order_owner";
    public string TemplateOwnerAlert { get; set; } = "owner_attention";
    public string TemplateDailyDigest { get; set; } = "daily_interest_seller";

    public bool Configured => !string.IsNullOrWhiteSpace(PhoneNumberId) && !string.IsNullOrWhiteSpace(AccessToken);
}

public sealed class EmailOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    /// <summary>"StartTls" (587) or "SslOnConnect" (465).</summary>
    public string Security { get; set; } = "StartTls";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "orders@carinterior.pk";
    public string FromName { get; set; } = "CarInterior.pk Orders";

    public bool Configured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
}

public sealed class OwnerOptions
{
    /// <summary>Owner's WhatsApp, digits only, 92XXXXXXXXXX.</summary>
    public string WhatsappE164 { get; set; } = "";
    public string Email { get; set; } = "";
}

/// <summary>Per-channel send caps (MP-031). Hitting a cap delays a message; it never uses up an attempt.</summary>
public sealed class CapOptions
{
    public int WhatsAppPerHour { get; set; } = 60;
    public int WhatsAppPerDay { get; set; } = 300;
    public int EmailPerHour { get; set; } = 60;
    public int EmailPerDay { get; set; } = 400;
}
