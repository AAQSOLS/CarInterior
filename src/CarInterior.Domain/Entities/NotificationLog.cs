namespace CarInterior.Domain.Entities;

/// <summary>
/// One row per message actually sent. Used to enforce per-channel hourly/daily caps (MP-031) and to make digests
/// idempotent (unique <see cref="DedupeKey"/>, e.g. <c>digest:S001:2026-11-19</c>) (MP-008).
/// </summary>
public class NotificationLog
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>"wa" or "email".</summary>
    public string Via { get; set; } = "";
    public string? DedupeKey { get; set; }
    public DateTimeOffset SentAt { get; set; }
}
