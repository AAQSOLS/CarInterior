namespace CarInterior.Domain.Entities;

public class AuditLogEntry
{
    public long Id { get; set; }
    public string Who { get; set; } = "";
    public string Action { get; set; } = "";
    public string Entity { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public DateTimeOffset At { get; set; }
}