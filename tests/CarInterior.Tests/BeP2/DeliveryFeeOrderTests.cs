using System.Net;
using CarInterior.Domain.Entities;
using CarInterior.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static CarInterior.Tests.Infrastructure.TestApi;

namespace CarInterior.Tests.BeP2;

/// <summary>
/// S1, owner decision 5, through POST /api/v1/orders against real PostgreSQL: each shop's delivery is Rs 250, or free when
/// that shop's items total Rs 3,000 or more. Uses two QA shops whose products have exact prices around the threshold.
/// </summary>
[Collection(DbCollection.Name)]
public class DeliveryFeeOrderTests(PostgresFixture pg) : IAsyncLifetime
{
    const string ShopA = "S5QA";
    const string ShopB = "S6QA";
    const string Sku2999 = "CI-QA-FD-2999";
    const string Sku3000 = "CI-QA-FD-3000";
    const string Sku1600 = "CI-QA-FD-1600";
    const string Sku4500 = "CI-QA-FD-4500";
    const string Sku900 = "CI-QA-FD-0900";

    static readonly (string Sku, string Seller, int Price)[] QaProducts =
    [
        (Sku2999, ShopA, 2999), (Sku3000, ShopA, 3000), (Sku1600, ShopA, 1600), (Sku4500, ShopA, 4500), (Sku900, ShopB, 900),
    ];

    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await using var db = Db(pg);
        foreach (var (id, name) in new[] { (ShopA, "QA Free Delivery Shop A"), (ShopB, "QA Free Delivery Shop B") })
        {
            var s = await db.Sellers.FindAsync(id);
            if (s == null)
                db.Sellers.Add(new Seller { Id = id, Name = name, Slug = name.ToLowerInvariant().Replace(' ', '-'), City = "Rawalpindi", Status = "active", CreatedAt = DateTimeOffset.UtcNow });
            else s.Status = "active";
        }
        await db.SaveChangesAsync();

        foreach (var (sku, seller, price) in QaProducts)
        {
            var p = await db.Products.FindAsync(sku);
            if (p == null)
                db.Products.Add(new Product { Sku = sku, SellerId = seller, Name = "QA item Rs " + price, Brand = "", Category = "qa", Socket = "", Tier = "", Price = price, ImagesJson = "[]", SpecsJson = "[]", Cars = "", Active = true });
            else { p.SellerId = seller; p.Price = price; p.Active = true; }
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!pg.IsReady) return;
        // Leave the QA products inactive so the catalog import/verify tests see only products.json (order_items keep the FK).
        await using var db = Db(pg);
        var skus = QaProducts.Select(p => p.Sku).ToList();
        await db.Products.Where(p => skus.Contains(p.Sku)).ExecuteUpdateAsync(u => u.SetProperty(p => p.Active, false));
    }

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    /// <summary>The saved order, its sub-orders and outbox rows all carry the same fees the response showed.</summary>
    async Task AssertSavedAsync(string orderId, int delivery, params (string Seller, int Goods, int Shipping)[] subs)
    {
        await using var db = Db(pg);
        var order = await db.Orders.Include(o => o.SubOrders).SingleAsync(o => o.Id == orderId);
        Assert.Equal(subs.Sum(s => s.Goods), order.Subtotal);
        Assert.Equal(delivery, order.DeliveryTotal);
        Assert.Equal(order.Subtotal + delivery, order.Total);
        Assert.Equal(subs.Length, order.SubOrders.Count);
        foreach (var (seller, goods, shipping) in subs)
        {
            var so = Assert.Single(order.SubOrders, s => s.SellerId == seller);
            Assert.Equal(goods, so.Subtotal);
            Assert.Equal(shipping, so.Shipping);
            Assert.Equal(goods + shipping, so.Total);
        }
        Assert.Equal(subs.Length, await db.OutboxNotifications.CountAsync(n => n.OrderId == orderId && n.Channel == "wa_seller"));
    }

    // ---------------------------------------------------------------- one shop

    [SkippableFact]
    public async Task One_shop_just_below_3000_pays_250()
    {
        Ready();
        await using var app = Create(pg);
        var id = OrderId();
        var body = Order(Phone(), id, (Sku2999, 1, 2999));
        body["total"] = 2999 + 250;
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.Equal(3249, json.GetProperty("total").GetInt32());
        Assert.Equal(250, json.GetProperty("delivery_fee_total").GetInt32());
        var sub = Assert.Single(json.GetProperty("sub_orders").EnumerateArray());
        Assert.Equal(2999, sub.GetProperty("subtotal").GetInt32());
        Assert.Equal(250, sub.GetProperty("shipping").GetInt32());
        Assert.Equal(3249, sub.GetProperty("total").GetInt32());
        await AssertSavedAsync(id, delivery: 250, (ShopA, 2999, 250));
    }

    [SkippableFact]
    public async Task One_shop_at_exactly_3000_ships_free_and_a_resend_says_the_same()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();
        var id = OrderId();
        var body = Order(Phone(), id, (Sku3000, 1, 3000));
        body["total"] = 3000;
        var res = await PostOrderAsync(client, body);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.Equal(3000, json.GetProperty("total").GetInt32());
        Assert.Equal(0, json.GetProperty("delivery_fee_total").GetInt32());
        var sub = Assert.Single(json.GetProperty("sub_orders").EnumerateArray());
        Assert.Equal(0, sub.GetProperty("shipping").GetInt32());
        Assert.Equal(3000, sub.GetProperty("total").GetInt32());
        await AssertSavedAsync(id, delivery: 0, (ShopA, 3000, 0));

        // An identical retry is answered from the saved rows (MP-010): still free.
        var resend = await PostOrderAsync(client, body);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        var again = await JsonAsync(resend);
        Assert.True(again.GetProperty("duplicate_retry").GetBoolean());
        Assert.Equal(3000, again.GetProperty("total").GetInt32());
        Assert.Equal(0, again.GetProperty("delivery_fee_total").GetInt32());
        Assert.Equal(0, again.GetProperty("sub_orders")[0].GetProperty("shipping").GetInt32());
    }

    [SkippableFact]
    public async Task One_shop_above_3000_ships_free_counting_quantities_and_all_its_lines()
    {
        Ready();
        await using var app = Create(pg);
        var client = app.CreateClient();

        var byQty = OrderId(); // 2 x Rs 1,600 = Rs 3,200
        var b1 = Order(Phone(), byQty, (Sku1600, 2, 1600));
        b1["total"] = 3200;
        var r1 = await PostOrderAsync(client, b1);
        Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
        Assert.Equal(0, (await JsonAsync(r1)).GetProperty("delivery_fee_total").GetInt32());
        await AssertSavedAsync(byQty, delivery: 0, (ShopA, 3200, 0));

        var byLines = OrderId(); // Rs 1,600 + Rs 2,999 = Rs 4,599: each line is under Rs 3,000, the shop's total is not
        var b2 = Order(Phone(), byLines, (Sku1600, 1, 1600), (Sku2999, 1, 2999));
        b2["total"] = 4599;
        var r2 = await PostOrderAsync(client, b2);
        Assert.Equal(HttpStatusCode.Created, r2.StatusCode);
        Assert.Equal(4599, (await JsonAsync(r2)).GetProperty("total").GetInt32());
        await AssertSavedAsync(byLines, delivery: 0, (ShopA, 4599, 0));
    }

    // ---------------------------------------------------------------- two shops

    [SkippableFact]
    public async Task Two_shops_4500_and_900_pay_250_delivery_in_total()
    {
        Ready();
        await using var app = Create(pg);
        var id = OrderId();
        var body = Order(Phone(), id, (Sku4500, 1, 4500), (Sku900, 1, 900));
        body["total"] = 4500 + 900 + 250;
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.Equal(5650, json.GetProperty("total").GetInt32());
        Assert.Equal(250, json.GetProperty("delivery_fee_total").GetInt32());
        var subs = json.GetProperty("sub_orders").EnumerateArray().ToList();
        Assert.Equal(2, subs.Count);
        var a = Assert.Single(subs, s => s.GetProperty("seller_id").GetString() == ShopA);
        Assert.Equal(id + "-" + ShopA, a.GetProperty("order_id").GetString());
        Assert.Equal(0, a.GetProperty("shipping").GetInt32());
        Assert.Equal(4500, a.GetProperty("total").GetInt32());
        var b = Assert.Single(subs, s => s.GetProperty("seller_id").GetString() == ShopB);
        Assert.Equal(250, b.GetProperty("shipping").GetInt32());
        Assert.Equal(1150, b.GetProperty("total").GetInt32());
        await AssertSavedAsync(id, delivery: 250, (ShopA, 4500, 0), (ShopB, 900, 250));
    }

    // ---------------------------------------------------------------- price_changed with the new rule

    [SkippableFact]
    public async Task Total_with_the_old_flat_fee_gets_price_changed_with_the_new_total()
    {
        Ready();
        await using var app = Create(pg);
        var id = OrderId();
        var body = Order(Phone(), id, (Sku4500, 1, 4500), (Sku900, 1, 900));
        body["total"] = 4500 + 900 + 2 * 250; // a storefront that still charges Rs 250 for every shop
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("price_changed", json.GetProperty("error").GetString());
        Assert.Equal(4500, json.GetProperty("prices").GetProperty(Sku4500).GetInt32());
        Assert.Equal(900, json.GetProperty("prices").GetProperty(Sku900).GetInt32());
        Assert.Equal(250, json.GetProperty("delivery_fee_per_seller").GetInt32());
        Assert.Equal(3000, json.GetProperty("free_delivery_from_per_seller").GetInt32());
        Assert.Equal(5650, json.GetProperty("total").GetInt32());
        await using var db = Db(pg);
        Assert.False(await db.Orders.AnyAsync(o => o.Id == id));
    }

    [SkippableFact]
    public async Task Stale_price_that_takes_a_shop_below_3000_brings_the_fee_back_in_the_409_total()
    {
        Ready();
        await using var app = Create(pg);
        var id = OrderId();
        // The browser still shows Rs 3,000 (free delivery), but the price is now Rs 2,999, so delivery is Rs 250 again.
        var body = Order(Phone(), id, (Sku2999, 1, 3000));
        body["total"] = 3000;
        var res = await PostOrderAsync(app.CreateClient(), body);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.Equal("price_changed", json.GetProperty("error").GetString());
        Assert.Equal(2999, json.GetProperty("prices").GetProperty(Sku2999).GetInt32());
        Assert.Equal(2999 + 250, json.GetProperty("total").GetInt32());
        await using var db = Db(pg);
        Assert.False(await db.Orders.AnyAsync(o => o.Id == id));
    }

    // ---------------------------------------------------------------- configuration

    [SkippableFact]
    public async Task Threshold_set_to_0_makes_every_shop_pay_delivery()
    {
        Ready();
        await using var app = Create(pg, new Dictionary<string, string?> { ["Orders:FreeDeliveryFromPerSeller"] = "0" });
        var client = app.CreateClient();
        var id = OrderId();
        var body = Order(Phone(), id, (Sku4500, 1, 4500));
        body["total"] = 4500 + 250;
        Assert.Equal(HttpStatusCode.Created, (await PostOrderAsync(client, body)).StatusCode);
        await AssertSavedAsync(id, delivery: 250, (ShopA, 4500, 250));

        var free = Order(Phone(), OrderId(), (Sku4500, 1, 4500));
        free["total"] = 4500;
        var res = await PostOrderAsync(client, free);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var json = await JsonAsync(res);
        Assert.Equal(0, json.GetProperty("free_delivery_from_per_seller").GetInt32());
        Assert.Equal(4750, json.GetProperty("total").GetInt32());
    }
}
