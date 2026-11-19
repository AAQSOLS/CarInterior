namespace CarInterior.Infrastructure.Common;

public static class TimeZoneHelper
{
    static readonly TimeZoneInfo Pakistan = Find();

    static TimeZoneInfo Find()
    {
        foreach (var id in new[] { "Pakistan Standard Time", "Asia/Karachi" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("PKT", TimeSpan.FromHours(5), "PKT", "PKT");
    }

    public static TimeZoneInfo PakistanZone => Pakistan;

    public static DateTimeOffset ToPakistan(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Pakistan);

    public static DateOnly PakistanToday(DateTimeOffset utcNow) => DateOnly.FromDateTime(ToPakistan(utcNow).DateTime);
}
