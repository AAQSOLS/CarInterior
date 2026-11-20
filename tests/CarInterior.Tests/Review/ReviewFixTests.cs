using System.Net;
using System.Text;
using System.Text.Json;
using CarInterior.Api.Web;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Events;
using CarInterior.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CarInterior.Tests.Infrastructure.TestApi;

namespace CarInterior.Tests.Review;

/// <summary>Regression tests for the end-to-end review findings fixed on 2026-11-20.</summary>
[Collection(DbCollection.Name)]
public class ReviewFixTests(PostgresFixture pg) : IAsyncLifetime
{
    Product _p = null!;

    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await EnsureCatalogAsync(pg);
        await using var db = Db(pg);
        _p = await db.Products.AsNoTracking().Where(p => p.Active && p.SellerId == "S001").OrderBy(p => p.Sku).FirstAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    [SkippableFact]
    public async Task Parallel_orders_from_one_phone_cannot_exceed_the_per_phone_limit()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var phone = Phone();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            PostOrderAsync(client, Order(phone, OrderId(), (_p.Sku, 1, _p.Price)))));
        Assert.Equal(3, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(5, results.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        await using var db = Db(pg);
        Assert.Equal(3, await db.Orders.CountAsync(o => o.CustomerPhone == phone));
    }

    [SkippableFact]
    public async Task A_resent_order_gets_its_saved_answer_even_after_the_turnstile_token_was_spent()
    {
        Ready();
        var stub = new SingleUseTurnstile();
        await using var app = Create(pg,
            new Dictionary<string, string?> { ["Turnstile:SecretKey"] = "test-secret-not-real" },
            s => s.AddHttpClient<TurnstileVerifier>().ConfigurePrimaryHttpMessageHandler(() => stub));
        var client = app.CreateClient();
        var body = Order(Phone(), OrderId(), (_p.Sku, 1, _p.Price));
        body["turnstile_token"] = "token-1";

        var first = await PostOrderAsync(client, body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var resend = await PostOrderAsync(client, body); // same token: Cloudflare would now say it is spent
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        var j = await JsonAsync(resend);
        Assert.True(j.GetProperty("duplicate_retry").GetBoolean());
        Assert.Equal((await JsonAsync(first)).GetProperty("order_id").GetString(), j.GetProperty("order_id").GetString());
        Assert.Equal(1, stub.Calls); // the resend never reached siteverify

        var fresh = Order(Phone(), OrderId(), (_p.Sku, 1, _p.Price));
        fresh["turnstile_token"] = "token-1"; // a NEW order with a spent token is still refused
        Assert.Equal(HttpStatusCode.BadRequest, (await PostOrderAsync(client, fresh)).StatusCode);
    }

    [SkippableFact]
    public async Task Double_clicked_seller_application_is_saved_once_with_one_owner_alert()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var phone = Phone();
        var body = JsonSerializer.Serialize(new
        {
            shop_name = "QA Race Motors", contact_person = "QA", contact_phone = phone, city = "Lahore", area = "Gulberg",
            categories = "LED", social_link = "", consent = true, website = "", hp_website = "",
        });
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            client.PostAsync("/api/v1/seller-applications", new StringContent(body, Encoding.UTF8, "text/plain"))));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        await using var db = Db(pg);
        Assert.Equal(1, await db.SellerApplications.CountAsync(a => a.Phone == phone));
        Assert.Equal(1, await db.OutboxNotifications.CountAsync(n => n.Channel == "alert_owner" && n.Payload.Contains(phone)));
    }

    [SkippableFact]
    public async Task Duplicate_beacons_do_not_use_up_the_hourly_event_budget()
    {
        Ready();
        await using var app = Create(pg, new Dictionary<string, string?>
        {
            ["Events:FlushSeconds"] = "3600",
            ["Events:GlobalPerHour"] = "3",
        });
        var counter = app.Services.GetRequiredService<EventCounter>();
        await counter.RefreshCatalogAsync(force: true, CancellationToken.None);
        var spammer = "spam" + Guid.NewGuid().ToString("N")[..16];
        for (var i = 0; i < 50; i++)
        {
            var counted = counter.Track("product_view", _p.Sku, spammer);
            Assert.Equal(i == 0, counted); // only the first one counts
        }
        // The budget of 3 is still there for real visitors: the spammer's 49 repeats were dropped before counting.
        Assert.True(counter.Track("product_view", _p.Sku, "real" + Guid.NewGuid().ToString("N")[..16]));
        Assert.True(counter.Track("product_view", _p.Sku, "real" + Guid.NewGuid().ToString("N")[..16]));
        Assert.False(counter.Track("product_view", _p.Sku, "real" + Guid.NewGuid().ToString("N")[..16])); // 4th: cap reached
    }

    /// <summary>Cloudflare siteverify stand-in: each token is valid exactly once.</summary>
    sealed class SingleUseTurnstile : HttpMessageHandler
    {
        readonly HashSet<string> _used = [];
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var form = await request.Content!.ReadAsStringAsync(ct);
            var token = form.Split('&').Select(Uri.UnescapeDataString).FirstOrDefault(x => x.StartsWith("response=", StringComparison.Ordinal)) ?? "";
            var ok = _used.Add(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ok ? "{\"success\":true}" : "{\"success\":false}", Encoding.UTF8, "application/json"),
            };
        }
    }
}
