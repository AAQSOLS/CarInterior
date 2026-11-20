using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Events;
using CarInterior.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CarInterior.Tests.Infrastructure.TestApi;

namespace CarInterior.Tests.BeP5;

/// <summary>BE-P5: /events (in memory, flushed, never slows /orders) and /seller-applications (validation, limits, owner alert).</summary>
[Collection(DbCollection.Name)]
public class EventsAndApplicationsTests(PostgresFixture pg) : IAsyncLifetime
{
    Product _p = null!;
    DateOnly _today;

    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await EnsureCatalogAsync(pg);
        await using var db = Db(pg);
        // Pick the last SKU so these counts don't collide with other tests' orders on the first SKUs.
        _p = await db.Products.AsNoTracking().Where(p => p.Active && p.SellerId == "S001").OrderByDescending(p => p.Sku).FirstAsync();
        _today = TimeZoneHelper.PakistanToday(DateTimeOffset.UtcNow);
        await db.EventDaily.Where(e => e.Date == _today).ExecuteDeleteAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    static WebApplicationFactory<Program> App(PostgresFixture pg, IDictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { ["Events:FlushSeconds"] = "3600" }; // tests flush explicitly
        if (extra != null) foreach (var kv in extra) settings[kv.Key] = kv.Value;
        return Create(pg, settings);
    }

    static async Task<EventCounter> CounterAsync(WebApplicationFactory<Program> app)
    {
        var counter = app.Services.GetRequiredService<EventCounter>();
        await counter.RefreshCatalogAsync(force: true, CancellationToken.None);
        return counter;
    }

    static Task<HttpResponseMessage> Beacon(HttpClient c, string evt, string sku, string sid) =>
        c.PostAsync("/api/v1/events", new StringContent(JsonSerializer.Serialize(new { @event = evt, sku, sid }), Encoding.UTF8, "text/plain"));

    static string Sid() => Guid.NewGuid().ToString("N")[..24];

    async Task<EventDaily?> RowAsync()
    {
        await using var db = Db(pg);
        return await db.EventDaily.AsNoTracking().SingleOrDefaultAsync(e => e.Date == _today && e.Sku == _p.Sku);
    }

    // ------------------------------------------------------------------ /events

    [SkippableFact]
    public async Task Events_are_counted_once_per_session_and_flushed_to_event_daily()
    {
        Ready();
        await using var app = App(pg);
        var counter = await CounterAsync(app);
        var client = app.CreateClient();
        var sidA = Sid();

        Assert.Equal(HttpStatusCode.NoContent, (await Beacon(client, "product_view", _p.Sku, sidA)).StatusCode);
        await Beacon(client, "product_view", _p.Sku, sidA);          // same tab again → not counted
        await Beacon(client, "product_view", _p.Sku, Sid());         // another visitor
        await Beacon(client, "add_to_cart", _p.Sku, sidA);
        await Beacon(client, "whatsapp_click", _p.Sku, sidA);
        await Beacon(client, "checkout_started", _p.Sku, sidA);

        Assert.Null(await RowAsync()); // nothing touches the DB until the flush
        await counter.FlushAsync(CancellationToken.None);

        var row = await RowAsync();
        Assert.NotNull(row);
        Assert.Equal("S001", row!.SellerId);
        Assert.Equal(2, row.Views);
        Assert.Equal(1, row.AddToCart);
        Assert.Equal(1, row.WhatsappClicks);
        Assert.Equal(1, row.CheckoutStarted);

        await Beacon(client, "product_view", _p.Sku, Sid());
        await counter.FlushAsync(CancellationToken.None);
        Assert.Equal(3, (await RowAsync())!.Views); // second flush adds to the same row
    }

    [SkippableFact]
    public async Task Unknown_events_skus_short_sids_and_junk_bodies_are_ignored_with_204()
    {
        Ready();
        await using var app = App(pg);
        var counter = await CounterAsync(app);
        var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.NoContent, (await Beacon(client, "purchase_hack", _p.Sku, Sid())).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Beacon(client, "product_view", "CI-NOPE-1", Sid())).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Beacon(client, "product_view", _p.Sku, "short")).StatusCode);
        var junk = await client.PostAsync("/api/v1/events", new StringContent("{oops", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.NoContent, junk.StatusCode);
        var huge = await client.PostAsync("/api/v1/events", new StringContent(new string('a', 5000), Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.NoContent, huge.StatusCode);

        Assert.Equal(0, await counter.FlushAsync(CancellationToken.None));
        Assert.Null(await RowAsync());
    }

    [SkippableFact]
    public async Task Per_sku_daily_ceiling_and_per_session_ceiling_hold()
    {
        Ready();
        await using var app = App(pg, new Dictionary<string, string?>
        {
            ["Events:MaxPerSkuPerDay"] = "3",
            ["Events:PerSessionPer6Hours"] = "2",
        });
        var counter = await CounterAsync(app);
        var client = app.CreateClient();
        for (var i = 0; i < 6; i++) await Beacon(client, "product_view", _p.Sku, Sid());
        await counter.FlushAsync(CancellationToken.None);
        Assert.Equal(3, (await RowAsync())!.Views);

        // One session: 2 events allowed, the 3rd (different event type) is refused.
        var sid = Sid();
        var other = (await (Db(pg)).Products.AsNoTracking().Where(p => p.Active && p.Sku != _p.Sku).FirstAsync()).Sku;
        await Beacon(client, "product_view", other, sid);
        await Beacon(client, "add_to_cart", other, sid);
        await Beacon(client, "whatsapp_click", other, sid);
        await counter.FlushAsync(CancellationToken.None);
        await using var db = Db(pg);
        var row = await db.EventDaily.AsNoTracking().SingleAsync(e => e.Date == _today && e.Sku == other);
        Assert.Equal(1, row.Views);
        Assert.Equal(1, row.AddToCart);
        Assert.Equal(0, row.WhatsappClicks);
    }

    [SkippableFact]
    public async Task Orders_are_counted_per_sku()
    {
        Ready();
        await using var app = App(pg);
        var counter = await CounterAsync(app);
        var res = await PostOrderAsync(app.CreateClient(), Order(Phone(), OrderId(), (_p.Sku, 2, _p.Price)));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        await counter.FlushAsync(CancellationToken.None);
        Assert.Equal(1, (await RowAsync())!.Orders);
    }

    [SkippableFact]
    public async Task Failed_flush_keeps_counts_for_the_next_flush()
    {
        Ready();
        await using var app = App(pg);
        var counter = await CounterAsync(app);
        var client = app.CreateClient();
        await Beacon(client, "product_view", _p.Sku, Sid());
        await Beacon(client, "product_view", _p.Sku, Sid());

        await using (var db = Db(pg))
            await db.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION ci_qa_fail_events() RETURNS trigger AS $$
                BEGIN RAISE EXCEPTION 'ci_qa forced event failure'; END $$ LANGUAGE plpgsql;
                DROP TRIGGER IF EXISTS ci_qa_fail_events ON event_daily;
                CREATE TRIGGER ci_qa_fail_events BEFORE INSERT ON event_daily FOR EACH ROW EXECUTE FUNCTION ci_qa_fail_events();
                """);
        try
        {
            Assert.Equal(0, await counter.FlushAsync(CancellationToken.None));
            Assert.Null(await RowAsync());
        }
        finally
        {
            await using var db = Db(pg);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS ci_qa_fail_events ON event_daily; DROP FUNCTION IF EXISTS ci_qa_fail_events();");
        }
        Assert.Equal(2, await counter.FlushAsync(CancellationToken.None));
        Assert.Equal(2, (await RowAsync())!.Views);
    }

    [SkippableFact]
    public async Task Event_flood_does_not_slow_orders()
    {
        Ready();
        await using var app = App(pg);
        await CounterAsync(app);
        var client = app.CreateClient();

        // Baseline order latency.
        var baseline = Stopwatch.StartNew();
        Assert.Equal(HttpStatusCode.Created, (await PostOrderAsync(client, Order(Phone(), OrderId(), (_p.Sku, 1, _p.Price)))).StatusCode);
        baseline.Stop();

        using var cts = new CancellationTokenSource();
        var flood = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            var n = 0;
            while (!cts.IsCancellationRequested)
            {
                await Beacon(client, "product_view", _p.Sku, Sid());
                n++;
            }
            return n;
        })).ToList();

        await Task.Delay(200);
        var times = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            var res = await PostOrderAsync(client, Order(Phone(), OrderId(), (_p.Sku, 1, _p.Price)));
            sw.Stop();
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            times.Add(sw.ElapsedMilliseconds);
        }
        cts.Cancel();
        var beacons = (await Task.WhenAll(flood)).Sum();

        Assert.True(beacons > 500, $"flood too small to mean anything: {beacons}");
        Assert.True(times.Max() < 2000, $"order under event flood took {times.Max()} ms (baseline {baseline.ElapsedMilliseconds} ms, {beacons} beacons)");
    }

    // ------------------------------------------------------------------ /seller-applications

    static Dictionary<string, object?> Application(string phone) => new()
    {
        ["shop_name"] = "QA Auto Store",
        ["contact_person"] = "QA Person",
        ["contact_phone"] = phone,
        ["city"] = "Lahore",
        ["area"] = "McLeod Road",
        ["categories"] = "LED lights, seat covers",
        ["social_link"] = "https://www.facebook.com/qa-auto-store",
        ["consent"] = true,
        ["website"] = "",
        ["hp_website"] = "",
    };

    static Task<HttpResponseMessage> Apply(HttpClient c, object body) =>
        c.PostAsync("/api/v1/seller-applications", new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "text/plain"));

    [SkippableFact]
    public async Task Valid_application_is_saved_with_one_owner_alert_and_repeat_is_refused()
    {
        Ready();
        await using var app = App(pg);
        var client = app.CreateClient();
        var phone = Phone();

        var res = await Apply(client, Application(phone));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.True(json.GetProperty("ok").GetBoolean());
        var appId = json.GetProperty("application_id").GetString()!;
        Assert.Matches(@"^APP-\d{6}-\d{4,}$", appId);

        await using (var db = Db(pg))
        {
            var row = await db.SellerApplications.AsNoTracking().SingleAsync(a => a.Phone == phone);
            Assert.Equal("pending", row.Status);
            Assert.True(row.Consent);
            Assert.Equal("https://www.facebook.com/qa-auto-store", row.SocialLink);
            Assert.Single(await db.OutboxNotifications.Where(n => n.Channel == "alert_owner" && n.Payload.Contains(appId)).ToListAsync());
        }

        var again = await Apply(client, Application(phone));
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.Equal("We already received an application from this number in the last 10 minutes",
            (await JsonAsync(again)).GetProperty("error").GetString());
    }

    [SkippableTheory]
    [InlineData("shop_name", "", "Please fill in all required fields")]
    [InlineData("categories", "  ", "Please fill in all required fields")]
    [InlineData("contact_phone", "0300", "Mobile must be 11 digits starting with 03")]
    [InlineData("social_link", "http://facebook.com/x", "Social link must be an https:// Facebook or Instagram link")]
    [InlineData("social_link", "https://twitter.com/x", "Social link must be an https:// Facebook or Instagram link")]
    [InlineData("social_link", "https://facebook.com.evil.example/x", "Social link must be an https:// Facebook or Instagram link")]
    [InlineData("hp_website", "spam", "Rejected")]
    public async Task Invalid_applications_get_known_messages(string field, string value, string error)
    {
        Ready();
        await using var app = App(pg);
        var body = Application(Phone());
        body[field] = value;
        var res = await Apply(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(error, (await JsonAsync(res)).GetProperty("error").GetString());
    }

    [SkippableFact]
    public async Task Consent_is_required_and_empty_social_link_is_allowed()
    {
        Ready();
        await using var app = App(pg);
        var client = app.CreateClient();
        var noConsent = Application(Phone());
        noConsent["consent"] = false;
        Assert.Equal("Please agree to be contacted", (await JsonAsync(await Apply(client, noConsent))).GetProperty("error").GetString());

        var noLink = Application(Phone());
        noLink["social_link"] = "";
        Assert.Equal(HttpStatusCode.Created, (await Apply(client, noLink)).StatusCode);
    }

    [SkippableFact]
    public async Task Daily_application_limit_pauses_applications()
    {
        Ready();
        int today;
        await using (var db = Db(pg))
        {
            var start = CarInterior.Infrastructure.Notifications.NotificationDispatcher.PakistanMidnightUtc(_today);
            today = await db.SellerApplications.CountAsync(a => a.CreatedAt >= start);
        }
        await using var app = App(pg, new Dictionary<string, string?> { ["SellerApplications:PerDay"] = today.ToString() });
        var res = await Apply(app.CreateClient(), Application(Phone()));
        Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        Assert.Equal("Applications are temporarily paused; please try again later", (await JsonAsync(res)).GetProperty("error").GetString());
    }
}
