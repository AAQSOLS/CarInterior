using System.Collections.Concurrent;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CarInterior.Infrastructure.Events;

public sealed class EventOptions
{
    public const string Section = "Events";
    public int FlushSeconds { get; set; } = 60;
    public int PerSessionPer6Hours { get; set; } = 150;
    public int GlobalPerHour { get; set; } = 1500;
    public int MaxPerSkuPerDay { get; set; } = 500;
    public int CatalogRefreshMinutes { get; set; } = 5;
}

/// <summary>
/// Anonymous interest counts (spec §4 /events, MP-006/013/025). Everything happens in memory (no DB call on the request
/// path), so a flood of events can never slow down /orders. Counts are flushed to <c>event_daily</c> every 60 s.
/// Stores no personal data: no IP, no user agent; the random per-tab <c>sid</c> lives only in memory for de-duplication.
/// </summary>
public sealed class EventCounter(IServiceScopeFactory scopes, IOptions<EventOptions> options, TimeProvider clock, ILogger<EventCounter> log)
{
    public static readonly IReadOnlyDictionary<string, string> Columns = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["product_view"] = "Views",
        ["add_to_cart"] = "AddToCart",
        ["checkout_started"] = "CheckoutStarted",
        ["whatsapp_click"] = "WhatsappClicks",
    };
    const string OrdersColumn = "Orders";

    public readonly record struct BufferKey(DateOnly Day, string Sku, string SellerId, string Column);

    readonly ConcurrentDictionary<BufferKey, int> _buffer = new();
    readonly ConcurrentDictionary<string, byte> _dedupe = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<(DateOnly, string), int> _skuDay = new();
    readonly ConcurrentDictionary<string, (DateTimeOffset Start, int Count)> _sessions = new(StringComparer.Ordinal);
    readonly object _globalLock = new();
    long _globalHour = -1;
    int _globalCount;

    volatile IReadOnlyDictionary<string, string> _catalog = new Dictionary<string, string>();
    DateTimeOffset _catalogLoadedAt = DateTimeOffset.MinValue;
    readonly SemaphoreSlim _catalogLock = new(1, 1);

    EventOptions Opt => options.Value;

    /// <summary>Returns true when counted. Never throws for bad input.</summary>
    public bool Track(string? evt, string? sku, string? sid)
    {
        if (evt == null || !Columns.TryGetValue(evt, out var column)) return false;
        if (string.IsNullOrEmpty(sku) || sku.Length > 64) return false;
        var catalog = _catalog;
        if (!catalog.TryGetValue(sku, out var sellerId)) return false;
        var cleanSid = new string((sid ?? "").Where(char.IsAsciiLetterOrDigit).Take(40).ToArray());
        if (cleanSid.Length < 12) return false;

        var now = clock.GetUtcNow();
        var day = TimeZoneHelper.PakistanToday(now);
        var dedupeKey = $"{day:yyyyMMdd}|{cleanSid}|{column}|{sku}";
        // Duplicates are dropped BEFORE they touch any counter, so repeats can't use up the hourly budget. The global cap
        // is checked before a session entry is created, and the session table is size-capped, so a flood of random tab
        // ids can't grow memory without limit or starve real visitors for long.
        if (_dedupe.ContainsKey(dedupeKey)) return false;
        if (!GlobalAllowed(now) || !SessionAllowed(cleanSid, now)) return false;
        if (!_dedupe.TryAdd(dedupeKey, 0)) return false;
        var total = _skuDay.AddOrUpdate((day, sku), 1, (_, n) => n + 1);
        if (total > Opt.MaxPerSkuPerDay) return false;

        _buffer.AddOrUpdate(new BufferKey(day, sku, sellerId, column), 1, (_, n) => n + 1);
        return true;
    }

    /// <summary>Called by OrderService after an order is saved (one per SKU line).</summary>
    public void RecordOrder(IEnumerable<(string Sku, string SellerId)> lines)
    {
        var day = TimeZoneHelper.PakistanToday(clock.GetUtcNow());
        foreach (var (sku, sellerId) in lines)
            _buffer.AddOrUpdate(new BufferKey(day, sku, sellerId, OrdersColumn), 1, (_, n) => n + 1);
    }

    const int MaxTrackedSessions = 50_000;

    bool SessionAllowed(string sid, DateTimeOffset now)
    {
        if (_sessions.Count >= MaxTrackedSessions && !_sessions.ContainsKey(sid)) return false;
        var entry = _sessions.AddOrUpdate(sid, (now, 1), (_, e) => now - e.Start > TimeSpan.FromHours(6) ? (now, 1) : (e.Start, e.Count + 1));
        return entry.Count <= Opt.PerSessionPer6Hours;
    }

    bool GlobalAllowed(DateTimeOffset now)
    {
        var hour = now.ToUnixTimeSeconds() / 3600;
        lock (_globalLock)
        {
            if (hour != _globalHour) { _globalHour = hour; _globalCount = 0; }
            return ++_globalCount <= Opt.GlobalPerHour;
        }
    }

    public int PendingKeys => _buffer.Count;

    /// <summary>Reloads SKU → seller from active products (cheap; every few minutes or on demand).</summary>
    public async Task RefreshCatalogAsync(bool force, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (!force && now - _catalogLoadedAt < TimeSpan.FromMinutes(Opt.CatalogRefreshMinutes)) return;
        await _catalogLock.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            _catalog = await db.Products.AsNoTracking().Where(p => p.Active)
                .ToDictionaryAsync(p => p.Sku, p => p.SellerId, StringComparer.Ordinal, ct);
            _catalogLoadedAt = now;
        }
        finally
        {
            _catalogLock.Release();
        }
    }

    /// <summary>Moves buffered counts to event_daily. On failure the counts go back into the buffer.</summary>
    public async Task<int> FlushAsync(CancellationToken ct)
    {
        var batch = new List<(BufferKey Key, int Count)>();
        foreach (var key in _buffer.Keys)
            if (_buffer.TryRemove(key, out var n) && n > 0) batch.Add((key, n));

        PruneOldDays();
        if (batch.Count == 0) return 0;

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            foreach (var (key, count) in batch)
            {
                int C(string column) => key.Column == column ? count : 0;
                // One statement, no dynamic SQL: the count goes into its column, 0 elsewhere, and is added on conflict.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO event_daily (date, sku, seller_id, "Views", "AddToCart", "CheckoutStarted", "Orders", "WhatsappClicks")
                    VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6}, {7})
                    ON CONFLICT (date, sku) DO UPDATE SET
                        seller_id = EXCLUDED.seller_id,
                        "Views" = event_daily."Views" + EXCLUDED."Views",
                        "AddToCart" = event_daily."AddToCart" + EXCLUDED."AddToCart",
                        "CheckoutStarted" = event_daily."CheckoutStarted" + EXCLUDED."CheckoutStarted",
                        "Orders" = event_daily."Orders" + EXCLUDED."Orders",
                        "WhatsappClicks" = event_daily."WhatsappClicks" + EXCLUDED."WhatsappClicks"
                    """,
                    [key.Day, key.Sku, key.SellerId, C("Views"), C("AddToCart"), C("CheckoutStarted"), C(OrdersColumn), C("WhatsappClicks")], ct);
            }
            await tx.CommitAsync(ct);
            return batch.Sum(b => b.Count);
        }
        catch (Exception ex) // any failure: put the counts back so nothing is lost (the batch was already removed from the buffer)
        {
            foreach (var (key, count) in batch) _buffer.AddOrUpdate(key, count, (_, n) => n + count);
            log.LogWarning(ex, "Event flush failed; {Keys} counters kept in memory for the next flush", batch.Count);
            if (ex is OperationCanceledException) throw;
            return 0;
        }
    }

    void PruneOldDays()
    {
        var today = TimeZoneHelper.PakistanToday(clock.GetUtcNow());
        var prefix = today.ToString("yyyyMMdd") + "|";
        foreach (var k in _dedupe.Keys) if (!k.StartsWith(prefix, StringComparison.Ordinal)) _dedupe.TryRemove(k, out _);
        foreach (var k in _skuDay.Keys) if (k.Item1 != today) _skuDay.TryRemove(k, out _);
        var now = clock.GetUtcNow();
        foreach (var (k, v) in _sessions) if (now - v.Start > TimeSpan.FromHours(6)) _sessions.TryRemove(k, out _);
    }
}
