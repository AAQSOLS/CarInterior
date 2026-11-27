using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CarInterior.Api.Web;
using CarInterior.Domain.Entities;
using CarInterior.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CarInterior.Tests.Infrastructure.TestApi;

namespace CarInterior.Tests.BeP2;

/// <summary>BE-P2: POST /api/v1/orders against real PostgreSQL. Ports the checkout scenarios from scripts/test-gas-backend.js.</summary>
[Collection(DbCollection.Name)]
public class OrderApiTests(PostgresFixture pg) : IAsyncLifetime
{
    const string SecondSellerId = "S9QA";
    const string SecondSku = "CI-QA-P2-S9";
    const int SecondPrice = 1234;

    List<Product> _catalog = [];

    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await EnsureCatalogAsync(pg);
        await using var db = Db(pg);
        _catalog = await db.Products.AsNoTracking().Where(p => p.Active && p.SellerId == "S001").OrderBy(p => p.Sku).ToListAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    Product P(int i) => _catalog[i];

    /// <summary>Owner decision 5, written out on its own: a shop's delivery is Rs 250, or free from Rs 3,000 of its items.</summary>
    static int Delivery(int shopGoods) => shopGoods >= 3000 ? 0 : 250;

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    // ---------------------------------------------------------------- schema (BE-006)

    [SkippableFact]
    public async Task Migrations_create_expected_tables_and_indexes()
    {
        Ready();
        await using var db = Db(pg);
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema='public'";
        var tables = new HashSet<string>();
        await using (var r = await cmd.ExecuteReaderAsync()) while (await r.ReadAsync()) tables.Add(r.GetString(0));
        foreach (var t in new[] { "sellers", "products", "orders", "sub_orders", "order_items", "outbox_notifications",
                     "seller_applications", "event_daily", "settlements", "audit_log", "AspNetUsers", "__EFMigrationsHistory" })
            Assert.Contains(t, tables);

        cmd.CommandText = "SELECT indexname FROM pg_indexes WHERE schemaname='public'";
        var indexes = new HashSet<string>();
        await using (var r = await cmd.ExecuteReaderAsync()) while (await r.ReadAsync()) indexes.Add(r.GetString(0));
        Assert.Contains("IX_orders_idempotency_key", indexes);
        Assert.Contains("IX_orders_CustomerPhone_created_at", indexes);
        Assert.Contains("IX_outbox_notifications_status_next_attempt_at", indexes);
    }

    // ---------------------------------------------------------------- happy path

    [SkippableFact]
    public async Task Creates_order_with_server_prices_items_and_outbox_rows()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var phone = Phone();
        var id = OrderId();
        var body = Order(phone, id, (P(0).Sku, 2, P(0).Price), (P(1).Sku, 1, P(1).Price));
        var expectedSubtotal = P(0).Price * 2 + P(1).Price;
        var fee = Delivery(expectedSubtotal);
        body["total"] = expectedSubtotal + fee;

        var res = await PostOrderAsync(client, body);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal(id, json.GetProperty("order_id").GetString());
        Assert.Equal(expectedSubtotal + fee, json.GetProperty("total").GetInt32());
        Assert.Equal(fee, json.GetProperty("delivery_fee_total").GetInt32());
        var sub = Assert.Single(json.GetProperty("sub_orders").EnumerateArray());
        Assert.Equal(id + "-S001", sub.GetProperty("order_id").GetString());
        Assert.Equal("S001", sub.GetProperty("seller_id").GetString());
        Assert.False(string.IsNullOrEmpty(sub.GetProperty("seller_name").GetString()));
        Assert.Equal(expectedSubtotal, sub.GetProperty("subtotal").GetInt32());
        Assert.Equal(fee, sub.GetProperty("shipping").GetInt32());
        Assert.Equal(expectedSubtotal + fee, sub.GetProperty("total").GetInt32());
        Assert.False(json.TryGetProperty("duplicate_retry", out _));

        await using var db = Db(pg);
        var order = await db.Orders.Include(o => o.SubOrders).ThenInclude(s => s.Items).SingleAsync(o => o.Id == id);
        Assert.Equal(phone, order.CustomerPhone);
        Assert.Equal("COD", order.PaymentMethod);
        Assert.Equal(expectedSubtotal + fee, order.Total);
        var so = Assert.Single(order.SubOrders);
        Assert.Equal("new", so.Status);
        Assert.Equal(2, so.Items.Count);
        var line = so.Items.Single(i => i.Sku == P(0).Sku);
        Assert.Equal(2, line.Qty);
        Assert.Equal(P(0).Price, line.UnitPrice);
        Assert.Equal(P(0).Price * 2, line.LineTotal);
        Assert.Equal(P(0).Name, line.Name);

        var outbox = await db.OutboxNotifications.Where(n => n.OrderId == id).ToListAsync();
        Assert.Equal(2, outbox.Count);
        Assert.Contains(outbox, n => n.Channel == "wa_seller" && n.SubOrderId == so.Id && n.Status == "pending");
        Assert.Contains(outbox, n => n.Channel == "wa_owner" && n.SubOrderId == null && n.Status == "pending");
    }

    [SkippableFact]
    public async Task Price_is_optional_and_merged_lines_are_combined()
    {
        Ready();
        await using var app = Create(pg);
        var phone = Phone();
        var id = OrderId();
        var body = Order(phone, id, (P(0).Sku, 3, P(0).Price), (P(0).Sku, 2, P(0).Price));
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        await using var db = Db(pg);
        var item = await db.OrderItems.SingleAsync(i => i.SubOrderId == id + "-S001");
        Assert.Equal(5, item.Qty);
    }

    [SkippableFact]
    public async Task Splits_cart_by_seller_with_one_delivery_fee_each()
    {
        Ready();
        await using (var db = Db(pg))
        {
            if (await db.Sellers.FindAsync(SecondSellerId) == null)
                db.Sellers.Add(new Seller { Id = SecondSellerId, Name = "QA Second Shop", Slug = "qa-second", City = "Lahore", Status = "active", CreatedAt = DateTimeOffset.UtcNow });
            var p = await db.Products.FindAsync(SecondSku);
            if (p == null)
                db.Products.Add(new Product { Sku = SecondSku, SellerId = SecondSellerId, Name = "QA Seat Cover", Brand = "QA", Category = "covers", Socket = "", Tier = "", Price = SecondPrice, ImagesJson = "[]", SpecsJson = "[]", Cars = "", Active = true });
            else p.Active = true;
            await db.SaveChangesAsync();
        }

        try
        {
            await using var app = Create(pg);
            var id = OrderId();
            var body = Order(Phone(), id, (P(0).Sku, 1, P(0).Price), (SecondSku, 2, SecondPrice));
            // Each shop's fee depends only on its own items (today Rs 4,500 ships free, Rs 2,468 pays Rs 250).
            var delivery = Delivery(P(0).Price) + Delivery(SecondPrice * 2);
            var expected = P(0).Price + SecondPrice * 2 + delivery;
            body["total"] = expected;
            var res = await PostOrderAsync(app.CreateClient(), body);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var json = await JsonAsync(res);
            Assert.Equal(expected, json.GetProperty("total").GetInt32());
            Assert.Equal(delivery, json.GetProperty("delivery_fee_total").GetInt32());
            var subs = json.GetProperty("sub_orders").EnumerateArray().ToList();
            Assert.Equal(2, subs.Count);
            Assert.Contains(subs, s => s.GetProperty("order_id").GetString() == id + "-" + SecondSellerId
                                       && s.GetProperty("total").GetInt32() == SecondPrice * 2 + Delivery(SecondPrice * 2));

            await using var db = Db(pg);
            Assert.Equal(2, await db.SubOrders.CountAsync(s => s.OrderId == id));
            Assert.Equal(2, await db.OutboxNotifications.CountAsync(n => n.OrderId == id && n.Channel == "wa_seller"));
            Assert.Equal(1, await db.OutboxNotifications.CountAsync(n => n.OrderId == id && n.Channel == "wa_owner"));
        }
        finally
        {
            // Leave the QA product inactive so catalog import/verify tests are unaffected (order_items keep the FK).
            await using var db = Db(pg);
            var p = await db.Products.FindAsync(SecondSku);
            if (p != null) { p.Active = false; await db.SaveChangesAsync(); }
        }
    }

    // ---------------------------------------------------------------- price_changed

    [SkippableFact]
    public async Task Stale_item_price_returns_409_with_server_prices_and_saves_nothing()
    {
        Ready();
        await using var app = Create(pg);
        var id = OrderId();
        var res = await PostOrderAsync(app.CreateClient(), Order(Phone(), id, (P(0).Sku, 1, P(0).Price - 100), (P(1).Sku, 1, P(1).Price)));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("price_changed", json.GetProperty("error").GetString());
        Assert.Equal(P(0).Price, json.GetProperty("prices").GetProperty(P(0).Sku).GetInt32());
        Assert.Equal(P(1).Price, json.GetProperty("prices").GetProperty(P(1).Sku).GetInt32());
        Assert.Equal(250, json.GetProperty("delivery_fee_per_seller").GetInt32());
        Assert.Equal(3000, json.GetProperty("free_delivery_from_per_seller").GetInt32());
        Assert.Equal(P(0).Price + P(1).Price + Delivery(P(0).Price + P(1).Price), json.GetProperty("total").GetInt32());
        await using var db = Db(pg);
        Assert.False(await db.Orders.AnyAsync(o => o.Id == id));
    }

    [SkippableFact]
    public async Task Stale_total_returns_409()
    {
        Ready();
        await using var app = Create(pg);
        // A shop under Rs 3,000 still pays delivery, and this client forgot it.
        var cheap = _catalog.Where(p => p.Price < 3000).OrderBy(p => p.Price).First();
        var body = Order(Phone(), OrderId(), (cheap.Sku, 1, cheap.Price));
        body["total"] = cheap.Price;
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("price_changed", (await JsonAsync(res)).GetProperty("error").GetString());
    }

    // ---------------------------------------------------------------- idempotency (MP-010)

    [SkippableFact]
    public async Task Same_order_id_and_phone_returns_original_response_once()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var phone = Phone();
        var id = OrderId();
        var body = Order(phone, id, (P(0).Sku, 1, P(0).Price));

        var first = await PostOrderAsync(client, body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var second = await PostOrderAsync(client, body);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var j1 = await JsonAsync(first);
        var j2 = await JsonAsync(second);
        Assert.True(j2.GetProperty("ok").GetBoolean());
        Assert.True(j2.GetProperty("duplicate_retry").GetBoolean());
        Assert.Equal(j1.GetProperty("order_id").GetString(), j2.GetProperty("order_id").GetString());
        Assert.Equal(j1.GetProperty("total").GetInt32(), j2.GetProperty("total").GetInt32());
        Assert.Equal(j1.GetProperty("sub_orders")[0].GetProperty("order_id").GetString(),
                     j2.GetProperty("sub_orders")[0].GetProperty("order_id").GetString());

        await using var db = Db(pg);
        Assert.Equal(1, await db.Orders.CountAsync(o => o.CustomerPhone == phone));
        Assert.Equal(2, await db.OutboxNotifications.CountAsync(n => n.OrderId == id));
    }

    [SkippableFact]
    public async Task Concurrent_identical_retries_create_exactly_one_order()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var phone = Phone();
        var id = OrderId();
        var body = Order(phone, id, (P(0).Sku, 1, P(0).Price));

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PostOrderAsync(client, body)));
        foreach (var r in responses)
        {
            Assert.True(r.IsSuccessStatusCode, $"status {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
            Assert.Equal(id, (await JsonAsync(r)).GetProperty("order_id").GetString());
        }
        await using var db = Db(pg);
        Assert.Equal(1, await db.Orders.CountAsync(o => o.CustomerPhone == phone));
        Assert.Equal(1, await db.OutboxNotifications.CountAsync(n => n.OrderId == id && n.Channel == "wa_owner"));
    }

    [SkippableFact]
    public async Task Same_order_id_from_another_phone_gets_a_new_server_id()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var id = OrderId();
        var a = await PostOrderAsync(client, Order(Phone(), id, (P(0).Sku, 1, P(0).Price)));
        var b = await PostOrderAsync(client, Order(Phone(), id, (P(0).Sku, 1, P(0).Price)));
        Assert.Equal(HttpStatusCode.Created, a.StatusCode);
        Assert.Equal(HttpStatusCode.Created, b.StatusCode);
        var idA = (await JsonAsync(a)).GetProperty("order_id").GetString();
        var idB = (await JsonAsync(b)).GetProperty("order_id").GetString();
        Assert.Equal(id, idA);
        Assert.NotEqual(id, idB);
        Assert.StartsWith("CIPK-", idB);
    }

    [SkippableFact]
    public async Task Malformed_client_order_id_is_replaced_by_server_id()
    {
        Ready();
        await using var app = Create(pg);
        var res = await PostOrderAsync(app.CreateClient(), Order(Phone(), "<script>x", (P(0).Sku, 1, P(0).Price)));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Matches("^CIPK-\\d{6}-\\d{6}-[0-9A-F]{4}$", (await JsonAsync(res)).GetProperty("order_id").GetString()!);
    }

    // ---------------------------------------------------------------- caps + catalog (MP-014)

    [SkippableTheory]
    [InlineData(21)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Quantity_outside_1_to_20_is_rejected(int qty)
    {
        Ready();
        await using var app = Create(pg);
        var res = await PostOrderAsync(app.CreateClient(), Order(Phone(), OrderId(), (P(0).Sku, qty, P(0).Price)));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("Invalid quantity for " + P(0).Sku, (await JsonAsync(res)).GetProperty("error").GetString());
    }

    [SkippableFact]
    public async Task Fractional_quantity_and_merged_quantity_over_20_are_rejected()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var frac = Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price));
        ((List<Dictionary<string, object>>)frac["items"]!)[0]["qty"] = 1.5;
        var r1 = await PostOrderAsync(client, frac);
        Assert.Equal("Invalid quantity for " + P(0).Sku, (await JsonAsync(r1)).GetProperty("error").GetString());

        var merged = await PostOrderAsync(client, Order(Phone(), OrderId(), (P(0).Sku, 15, P(0).Price), (P(0).Sku, 6, P(0).Price)));
        Assert.Equal(HttpStatusCode.BadRequest, merged.StatusCode);
        Assert.Equal("Invalid quantity for " + P(0).Sku, (await JsonAsync(merged)).GetProperty("error").GetString());
    }

    [SkippableFact]
    public async Task More_than_30_lines_and_empty_cart_are_rejected()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var many = Order(Phone(), OrderId(), Enumerable.Range(0, 31).Select(_ => (P(0).Sku, 1, P(0).Price)).ToArray());
        Assert.Equal("Too many items in cart", (await JsonAsync(await PostOrderAsync(client, many))).GetProperty("error").GetString());

        var empty = Order(Phone(), OrderId());
        Assert.Equal("Cart is empty", (await JsonAsync(await PostOrderAsync(client, empty))).GetProperty("error").GetString());
        empty.Remove("items");
        Assert.Equal("Cart is empty", (await JsonAsync(await PostOrderAsync(client, empty))).GetProperty("error").GetString());
    }

    [SkippableFact]
    public async Task Unknown_or_inactive_sku_returns_unknown_sku_with_the_exact_sku()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var r = await PostOrderAsync(client, Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price), ("CI-NOPE-999", 1, 100)));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("unknown_sku: CI-NOPE-999", (await JsonAsync(r)).GetProperty("error").GetString());

        // The QA product from the split test is inactive outside that test.
        await using (var db = Db(pg))
        {
            if (await db.Products.AnyAsync(p => p.Sku == SecondSku && !p.Active))
            {
                var r2 = await PostOrderAsync(client, Order(Phone(), OrderId(), (SecondSku, 1, SecondPrice)));
                Assert.Equal("unknown_sku: " + SecondSku, (await JsonAsync(r2)).GetProperty("error").GetString());
            }
        }
    }

    [SkippableFact]
    public async Task Paused_seller_returns_seller_unavailable()
    {
        Ready();
        await using (var db = Db(pg))
        {
            var s = await db.Sellers.SingleAsync(x => x.Id == "S001");
            s.Status = "paused";
            await db.SaveChangesAsync();
        }
        try
        {
            await using var app = Create(pg);
            var r = await PostOrderAsync(app.CreateClient(), Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price)));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Equal("seller_unavailable: " + P(0).Sku, (await JsonAsync(r)).GetProperty("error").GetString());
        }
        finally
        {
            await using var db = Db(pg);
            var s = await db.Sellers.SingleAsync(x => x.Id == "S001");
            s.Status = "active";
            await db.SaveChangesAsync();
        }
    }

    // ---------------------------------------------------------------- validation + bots

    [SkippableTheory]
    [InlineData("customer_name", "", "customer_name required")]
    [InlineData("customer_phone", "0300123", "customer_phone must be 11 digits starting with 03")]
    [InlineData("customer_phone", "04001234567", "customer_phone must be 11 digits starting with 03")]
    [InlineData("customer_city", "  ", "customer_city required")]
    [InlineData("customer_address", "", "customer_address required")]
    [InlineData("customer_email", "not-an-email", "customer_email is not a valid email address")]
    [InlineData("payment_method", "Online (Safepay)", "online_payment_unavailable")]
    [InlineData("hp_website", "http://spam.example", "Rejected")]
    [InlineData("website", "x", "Rejected")]
    public async Task Invalid_fields_are_rejected_with_known_messages(string field, string value, string error)
    {
        Ready();
        await using var app = Create(pg);
        var phone = Phone();
        var body = Order(phone, OrderId(), (P(0).Sku, 1, P(0).Price));
        body[field] = value;
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(error, (await JsonAsync(res)).GetProperty("error").GetString());
        await using var db = Db(pg);
        Assert.False(await db.Orders.AnyAsync(o => o.CustomerPhone == phone));
    }

    [SkippableFact]
    public async Task Phone_with_spaces_is_normalised_and_text_fields_are_single_line()
    {
        Ready();
        await using var app = Create(pg);
        var digits = Phone();
        var id = OrderId();
        var body = Order(digits[..4] + " " + digits[4..], id, (P(0).Sku, 1, P(0).Price));
        body["customer_name"] = "Ali\r\nInjected: header";
        body["customer_address"] = new string('a', 600);
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        await using var db = Db(pg);
        var o = await db.Orders.SingleAsync(x => x.Id == id);
        Assert.Equal(digits, o.CustomerPhone);
        Assert.Equal("Ali Injected: header", o.CustomerName);
        Assert.Equal(400, o.Address.Length);
    }

    [SkippableFact]
    public async Task Bad_json_wrong_types_and_huge_bodies_get_generic_errors()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var bad = await client.PostAsync("/api/v1/orders", new StringContent("{not json", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("invalid_request", (await JsonAsync(bad)).GetProperty("error").GetString());

        var wrongType = await client.PostAsync("/api/v1/orders", new StringContent("{\"items\":\"abc\"}", Encoding.UTF8, "application/json"));
        Assert.Equal("invalid_request", (await JsonAsync(wrongType)).GetProperty("error").GetString());

        var huge = await client.PostAsync("/api/v1/orders", new StringContent("{\"x\":\"" + new string('a', 40_000) + "\"}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
        Assert.Equal("request_too_large", (await JsonAsync(huge)).GetProperty("error").GetString());
    }

    // ---------------------------------------------------------------- limits

    [SkippableFact]
    public async Task Fourth_order_from_same_phone_within_10_minutes_is_refused()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var phone = Phone();
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Created, (await PostOrderAsync(client, Order(phone, OrderId(), (P(0).Sku, 1, P(0).Price)))).StatusCode);
        var fourth = await PostOrderAsync(client, Order(phone, OrderId(), (P(0).Sku, 1, P(0).Price)));
        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.Equal("Too many orders from this number; try again in 10 minutes", (await JsonAsync(fourth)).GetProperty("error").GetString());
    }

    [SkippableFact]
    public async Task Idempotent_retry_still_works_after_the_phone_limit_is_reached()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var phone = Phone();
        var firstId = OrderId();
        var first = Order(phone, firstId, (P(0).Sku, 1, P(0).Price));
        await PostOrderAsync(client, first);
        await PostOrderAsync(client, Order(phone, OrderId(), (P(0).Sku, 1, P(0).Price)));
        await PostOrderAsync(client, Order(phone, OrderId(), (P(0).Sku, 1, P(0).Price)));
        var retry = await PostOrderAsync(client, first);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(firstId, (await JsonAsync(retry)).GetProperty("order_id").GetString());
    }

    [SkippableFact]
    public async Task Global_hourly_limit_refuses_with_the_busy_message()
    {
        Ready();
        int recent;
        await using (var db = Db(pg))
        {
            var since = DateTimeOffset.UtcNow.AddHours(-1);
            recent = await db.Orders.CountAsync(o => o.CreatedAt >= since);
        }
        await using var app = Create(pg, new Dictionary<string, string?> { ["Orders:GlobalPerHour"] = (recent + 1).ToString() });
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await PostOrderAsync(client, Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price)))).StatusCode);
        var refused = await PostOrderAsync(client, Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price)));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("We are receiving a lot of orders right now; please try again shortly", (await JsonAsync(refused)).GetProperty("error").GetString());
    }

    [SkippableFact]
    public async Task Per_ip_limiter_returns_429_json_the_storefront_can_show()
    {
        Ready();
        await using var app = Create(pg, new Dictionary<string, string?> { ["RateLimits:OrdersPerIpPerMinute"] = "2" });
        var client = app.CreateClient();
        await PostOrderAsync(client, Order(Phone(), OrderId()));
        await PostOrderAsync(client, Order(Phone(), OrderId()));
        var third = await PostOrderAsync(client, Order(Phone(), OrderId()));
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.StartsWith("Too many", (await JsonAsync(third)).GetProperty("error").GetString());
    }

    // ---------------------------------------------------------------- transaction rollback (MP-021/022)

    [SkippableFact]
    public async Task Failure_while_saving_rolls_back_everything_and_hides_details()
    {
        Ready();
        await using (var db = Db(pg))
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION ci_qa_fail_outbox() RETURNS trigger AS $$
                BEGIN RAISE EXCEPTION 'ci_qa forced outbox failure'; END $$ LANGUAGE plpgsql;
                DROP TRIGGER IF EXISTS ci_qa_fail_outbox ON outbox_notifications;
                CREATE TRIGGER ci_qa_fail_outbox BEFORE INSERT ON outbox_notifications
                    FOR EACH ROW EXECUTE FUNCTION ci_qa_fail_outbox();
                """);
        }
        try
        {
            await using var app = Create(pg);
            var id = OrderId();
            var res = await PostOrderAsync(app.CreateClient(), Order(Phone(), id, (P(0).Sku, 1, P(0).Price)));
            Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
            var text = await res.Content.ReadAsStringAsync();
            Assert.DoesNotContain("ci_qa", text);
            Assert.DoesNotContain("Exception", text);
            var json = JsonDocument.Parse(text).RootElement;
            Assert.Equal("server_error", json.GetProperty("error").GetString());
            Assert.False(string.IsNullOrEmpty(json.GetProperty("correlation_id").GetString()));
            Assert.True(res.Headers.Contains("X-Correlation-Id"));

            await using var db = Db(pg);
            Assert.False(await db.Orders.AnyAsync(o => o.Id == id));
            Assert.False(await db.SubOrders.AnyAsync(s => s.OrderId == id));
            Assert.False(await db.OrderItems.AnyAsync(i => i.SubOrderId.StartsWith(id)));
        }
        finally
        {
            await using var db = Db(pg);
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS ci_qa_fail_outbox ON outbox_notifications;
                DROP FUNCTION IF EXISTS ci_qa_fail_outbox();
                """);
        }
    }

    // ---------------------------------------------------------------- CORS, headers, Turnstile

    [SkippableFact]
    public async Task Cors_allows_only_configured_origins_and_security_headers_are_sent()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();

        async Task<HttpResponseMessage> Preflight(string origin)
        {
            var req = new HttpRequestMessage(HttpMethod.Options, "/api/v1/orders");
            req.Headers.Add("Origin", origin);
            req.Headers.Add("Access-Control-Request-Method", "POST");
            req.Headers.Add("Access-Control-Request-Headers", "content-type");
            return await client.SendAsync(req);
        }

        var ok = await Preflight("http://localhost:8777");
        Assert.Equal("http://localhost:8777", ok.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var evil = await Preflight("https://evil.example");
        Assert.False(evil.Headers.Contains("Access-Control-Allow-Origin"));

        var res = await client.GetAsync("/api/v1/health");
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.False(res.Headers.Contains("Server"));
    }

    [SkippableFact]
    public async Task Turnstile_when_enabled_requires_a_valid_token()
    {
        Ready();
        var stub = new StubHandler();
        await using var app = Create(pg,
            new Dictionary<string, string?> { ["Turnstile:SecretKey"] = "test-secret-not-real" },
            s => s.AddHttpClient<TurnstileVerifier>().ConfigurePrimaryHttpMessageHandler(() => stub));
        var client = app.CreateClient();

        var noToken = await PostOrderAsync(client, Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price)));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Equal(TurnstileVerifier.FailedMessage, (await JsonAsync(noToken)).GetProperty("error").GetString());

        stub.Success = false;
        var badBody = Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price));
        badBody["turnstile_token"] = "bad";
        Assert.Equal(HttpStatusCode.BadRequest, (await PostOrderAsync(client, badBody)).StatusCode);

        stub.Success = true;
        var goodBody = Order(Phone(), OrderId(), (P(0).Sku, 1, P(0).Price));
        goodBody["turnstile_token"] = "good";
        Assert.Equal(HttpStatusCode.Created, (await PostOrderAsync(client, goodBody)).StatusCode);
        Assert.Equal(2, stub.Calls);
        Assert.Contains("secret=test-secret-not-real", stub.LastBody);
    }

    sealed class StubHandler : HttpMessageHandler
    {
        public bool Success { get; set; }
        public int Calls { get; private set; }
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastBody = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Success ? "{\"success\":true}" : "{\"success\":false}", Encoding.UTF8, "application/json"),
            };
        }
    }
}
