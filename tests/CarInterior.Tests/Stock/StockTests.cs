using System.Net;
using System.Text.Json;
using CarInterior.Infrastructure.Catalog;
using CarInterior.Tests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CarInterior.Tests.Infrastructure.PanelClient;

namespace CarInterior.Tests.Stock;

static class StockQa
{
    public const string Seller = "S001";

    public static async Task<PanelClient> OwnerAsync(WebApplicationFactory<Program> app)
    {
        var email = PanelUsers.Email("stockowner");
        var owner = await PanelUsers.CreateAsync(app, email, "owner", twoFactor: true);
        var key = await PanelUsers.AuthenticatorKeyAsync(app, owner.Id);
        var c = For(app);
        Assert.Equal(HttpStatusCode.OK, (await c.LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(key))).StatusCode);
        return c;
    }

    public static async Task<PanelClient> SellerAsync(WebApplicationFactory<Program> app)
    {
        var email = PanelUsers.Email("stockseller");
        await PanelUsers.CreateAsync(app, email, "seller", Seller);
        var c = For(app);
        Assert.Equal(HttpStatusCode.OK, (await c.LoginAsync(email, PanelUsers.Password)).StatusCode);
        return c;
    }

    /// <summary>A code no other test uses (the test database is shared by every test class).</summary>
    public static string Code(string prefix) => (prefix + "-" + Guid.NewGuid().ToString("N")[..8]).ToUpperInvariant();

    public static object NewLine(string code, string unit, int qty, int rate) =>
        new { new_item = new { code, name = "QA " + code, unit }, qty, rate };

    public static object Line(long itemId, int qty, int rate) => new { item_id = itemId, qty, rate };

    public static async Task<long> PurchaseAsync(PanelClient owner, string supplier, params object[] lines)
    {
        var res = await owner.PostAsync("/api/v1/owner/stock/purchases", new { supplier, invoice_date = "2026-12-21", paid = true, lines });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await Json(res)).GetProperty("id").GetInt64();
    }

    public static async Task<JsonElement> ItemAsync(PanelClient owner, string code)
    {
        var list = await Json(await owner.GetAsync("/api/v1/owner/stock"));
        return list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("code").GetString() == code);
    }

    public static async Task<JsonElement> PurchaseRowAsync(PanelClient owner, long purchaseId)
    {
        var list = await Json(await owner.GetAsync("/api/v1/owner/stock/purchases"));
        return list.GetProperty("purchases").EnumerateArray().Single(p => p.GetProperty("id").GetInt64() == purchaseId);
    }
}

/// <summary>Stock counting: one shared count per item, kept as a ledger. Owner only.</summary>
[Collection(DbCollection.Name)]
public class StockTests(PostgresFixture pg) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await TestApi.EnsureCatalogAsync(pg);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    [SkippableFact]
    public async Task Stock_is_for_the_owner_only()
    {
        Ready();
        await using var app = TestApi.Create(pg);

        var anon = For(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/owner/stock")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/owner/stock/purchases")).StatusCode);

        var seller = await StockQa.SellerAsync(app);
        foreach (var path in new[] { "/api/v1/owner/stock", "/api/v1/owner/stock/purchases", "/api/v1/owner/stock/items/1" })
            Assert.Equal(HttpStatusCode.Forbidden, (await seller.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await seller.PostAsync("/api/v1/owner/stock/sales", new { item_id = 1, qty = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await seller.PostAsync("/api/v1/owner/stock/purchases", new { lines = new[] { StockQa.NewLine("X", "piece", 1, 1) } })).StatusCode);
        // Sellers have no stock screen at all.
        Assert.Equal(HttpStatusCode.NotFound, (await seller.GetAsync("/api/v1/seller/stock")).StatusCode);

        // An owner who has not passed the second factor cannot open it either.
        var email = PanelUsers.Email("no2fa");
        await PanelUsers.CreateAsync(app, email, "owner");
        var halfOwner = For(app);
        Assert.Equal(HttpStatusCode.OK, (await halfOwner.LoginAsync(email, PanelUsers.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await halfOwner.GetAsync("/api/v1/owner/stock")).StatusCode);
    }

    [SkippableFact]
    public async Task A_purchase_adds_the_items_and_shows_count_rate_and_value()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        string a = StockQa.Code("FOG"), b = StockQa.Code("SMALL");

        var first = await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.NewLine(a, "pair", 3, 12000), StockQa.NewLine(b, "piece", 6, 800));

        var itemA = await StockQa.ItemAsync(owner, a);
        Assert.Equal("pair", itemA.GetProperty("unit").GetString());
        Assert.Equal(3, itemA.GetProperty("on_hand").GetInt32());
        Assert.Equal(12000, itemA.GetProperty("last_rate").GetInt32());
        Assert.Equal(12000, itemA.GetProperty("avg_rate").GetInt64());
        Assert.Equal(36000, itemA.GetProperty("value").GetInt64());
        var itemB = await StockQa.ItemAsync(owner, b);
        Assert.Equal(6, itemB.GetProperty("on_hand").GetInt32());
        Assert.Equal(4800, itemB.GetProperty("value").GetInt64());

        var invoice = await StockQa.PurchaseRowAsync(owner, first);
        Assert.Equal("QA Wholesale", invoice.GetProperty("supplier").GetString());
        Assert.Equal("2026-12-21", invoice.GetProperty("invoice_date").GetString());
        Assert.True(invoice.GetProperty("paid").GetBoolean());
        Assert.Equal(40800, invoice.GetProperty("total").GetInt64());
        Assert.Equal(2, invoice.GetProperty("lines").GetArrayLength());

        // A second invoice at a new rate: count adds up, the last rate is the new one, the average sits between.
        await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.Line(itemA.GetProperty("id").GetInt64(), 1, 14000));
        itemA = await StockQa.ItemAsync(owner, a);
        Assert.Equal(4, itemA.GetProperty("on_hand").GetInt32());
        Assert.Equal(14000, itemA.GetProperty("last_rate").GetInt32());
        Assert.Equal(12500, itemA.GetProperty("avg_rate").GetInt64());
        Assert.Equal(50000, itemA.GetProperty("value").GetInt64());

        // The same new code written again (any letter case) is the same item, not a second one.
        await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.NewLine(b.ToLowerInvariant(), "piece", 2, 900));
        itemB = await StockQa.ItemAsync(owner, b);
        Assert.Equal(8, itemB.GetProperty("on_hand").GetInt32());

        // Marking an invoice unpaid/paid later.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync($"/api/v1/owner/stock/purchases/{first}", new { paid = false })).StatusCode);
        Assert.False((await StockQa.PurchaseRowAsync(owner, first)).GetProperty("paid").GetBoolean());
    }

    [SkippableFact]
    public async Task A_sale_reduces_the_count_and_is_never_refused()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var code = StockQa.Code("SALE");
        await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.NewLine(code, "pair", 1, 9500));
        var id = (await StockQa.ItemAsync(owner, code)).GetProperty("id").GetInt64();

        var shop = await Json(await owner.PostAsync("/api/v1/owner/stock/sales", new { item_id = id, qty = 1, price = 11900 }));
        Assert.Equal(0, shop.GetProperty("on_hand").GetInt32());

        // Nothing left on the shelf, but the shop can get more from the importer: the sale is still recorded.
        var online = await owner.PostAsync("/api/v1/owner/stock/sales", new { item_id = id, qty = 1, channel = "online" });
        Assert.Equal(HttpStatusCode.OK, online.StatusCode);
        Assert.Equal(-1, (await Json(online)).GetProperty("on_hand").GetInt32());
        var item = await StockQa.ItemAsync(owner, code);
        Assert.Equal(-1, item.GetProperty("on_hand").GetInt32());
        Assert.Equal(0, item.GetProperty("value").GetInt64());

        var history = (await Json(await owner.GetAsync($"/api/v1/owner/stock/items/{id}"))).GetProperty("movements").EnumerateArray().ToList();
        Assert.Equal(3, history.Count);
        Assert.Equal(new[] { "online", "shop" }, history.Where(m => m.GetProperty("kind").GetString() == "sale")
            .Select(m => m.GetProperty("channel").GetString()).ToArray());
        Assert.Equal(11900, history.Single(m => m.GetProperty("channel").GetString() == "shop").GetProperty("unit_price").GetInt32());
    }

    [SkippableFact]
    public async Task A_count_correction_sets_the_count_and_needs_a_reason()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var code = StockQa.Code("COUNT");
        await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.NewLine(code, "piece", 5, 900));
        var id = (await StockQa.ItemAsync(owner, code)).GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/v1/owner/stock/corrections", new { item_id = id, counted = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsync("/api/v1/owner/stock/corrections", new { item_id = id, counted = -1, reason = "x" })).StatusCode);

        var fixedCount = await Json(await owner.PostAsync("/api/v1/owner/stock/corrections", new { item_id = id, counted = 3, reason = "two broken" }));
        Assert.Equal(-2, fixedCount.GetProperty("changed_by").GetInt32());
        Assert.Equal(3, fixedCount.GetProperty("on_hand").GetInt32());

        // Counting again and finding the same number writes nothing.
        var same = await Json(await owner.PostAsync("/api/v1/owner/stock/corrections", new { item_id = id, counted = 3, reason = "weekly count" }));
        Assert.Equal(0, same.GetProperty("changed_by").GetInt32());
        var history = (await Json(await owner.GetAsync($"/api/v1/owner/stock/items/{id}"))).GetProperty("movements");
        Assert.Equal(2, history.GetArrayLength());
        Assert.Equal(3, (await StockQa.ItemAsync(owner, code)).GetProperty("on_hand").GetInt32());
    }

    [SkippableFact]
    public async Task A_wrong_entry_can_be_undone_once_and_then_drops_out_of_the_numbers()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var code = StockQa.Code("UNDO");
        await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.NewLine(code, "pair", 2, 1000));
        var id = (await StockQa.ItemAsync(owner, code)).GetProperty("id").GetInt64();
        var typo = await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.Line(id, 2, 9999));
        var wrong = (await StockQa.PurchaseRowAsync(owner, typo)).GetProperty("lines")[0].GetProperty("movement_id").GetInt64();

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync($"/api/v1/owner/stock/movements/{wrong}/undo", new { })).StatusCode);
        var undo = await owner.PostAsync($"/api/v1/owner/stock/movements/{wrong}/undo", new { reason = "typed the wrong rate" });
        Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
        var undoId = (await Json(undo)).GetProperty("id").GetInt64();

        var item = await StockQa.ItemAsync(owner, code);
        Assert.Equal(2, item.GetProperty("on_hand").GetInt32());
        Assert.Equal(1000, item.GetProperty("last_rate").GetInt32());
        Assert.Equal(1000, item.GetProperty("avg_rate").GetInt64());
        Assert.Equal(2000, item.GetProperty("value").GetInt64());

        var invoice = await StockQa.PurchaseRowAsync(owner, typo);
        Assert.Equal(0, invoice.GetProperty("total").GetInt64());
        Assert.True(invoice.GetProperty("lines")[0].GetProperty("reversed").GetBoolean());

        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/owner/stock/movements/{wrong}/undo", new { reason = "again" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync($"/api/v1/owner/stock/movements/{undoId}/undo", new { reason = "undo the undo" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync("/api/v1/owner/stock/movements/999999999/undo", new { reason = "x" })).StatusCode);

        // The wrong entry stays in the history, marked as undone.
        var history = (await Json(await owner.GetAsync($"/api/v1/owner/stock/items/{id}"))).GetProperty("movements").EnumerateArray().ToList();
        Assert.Equal(3, history.Count);
        Assert.True(history.Single(m => m.GetProperty("id").GetInt64() == wrong).GetProperty("reversed").GetBoolean());
        Assert.Equal(wrong, history.Single(m => m.GetProperty("id").GetInt64() == undoId).GetProperty("reverses_id").GetInt64());
    }

    [SkippableFact]
    public async Task Writes_need_the_csrf_header_and_bad_input_is_refused()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var code = StockQa.Code("BAD");
        var created = await owner.PostAsync("/api/v1/owner/stock/items", new { code, name = "QA item", unit = "piece" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var id = (await Json(created)).GetProperty("id").GetInt64();

        var noCsrf = await owner.PostAsync("/api/v1/owner/stock/sales", new { item_id = id, qty = 1 }, withCsrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        Assert.Equal("csrf_failed", (await Json(noCsrf)).GetProperty("error").GetString());

        async Task Refused(HttpStatusCode expected, string path, object body) =>
            Assert.Equal(expected, (await owner.PostAsync(path, body)).StatusCode);

        await Refused(HttpStatusCode.Conflict, "/api/v1/owner/stock/items", new { code = code.ToLowerInvariant(), name = "Again", unit = "piece" });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/items", new { code = StockQa.Code("U"), name = "Bad unit", unit = "box" });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/items", new { code = "", name = "No code", unit = "piece" });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/items", new { code = StockQa.Code("N"), name = " ", unit = "piece" });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/items", new { code = StockQa.Code("S"), name = "Bad link", unit = "piece", product_sku = "NO-SUCH-SKU" });

        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/purchases", new { supplier = "QA", lines = Array.Empty<object>() });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/purchases", new { lines = new[] { StockQa.Line(id, 0, 100) } });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/purchases", new { lines = new[] { StockQa.Line(id, 1, -5) } });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/purchases", new { lines = new[] { StockQa.Line(999999999, 1, 100) } });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/purchases", new { invoice_date = "21/12/2026", lines = new[] { StockQa.Line(id, 1, 100) } });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/purchases", new { invoice_date = "2099-01-01", lines = new[] { StockQa.Line(id, 1, 100) } });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/purchases", new { lines = new[] { new { qty = 1, rate = 100 } } });

        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/sales", new { item_id = id, qty = 0 });
        await Refused(HttpStatusCode.BadRequest, "/api/v1/owner/stock/sales", new { item_id = id, qty = 1, channel = "wholesale" });
        await Refused(HttpStatusCode.NotFound, "/api/v1/owner/stock/sales", new { item_id = 999999999, qty = 1 });
        await Refused(HttpStatusCode.NotFound, "/api/v1/owner/stock/corrections", new { item_id = 999999999, counted = 1, reason = "x" });

        // None of the refused calls left anything behind.
        Assert.Equal(0, (await StockQa.ItemAsync(owner, code)).GetProperty("on_hand").GetInt32());
        Assert.Equal(0, (await Json(await owner.GetAsync($"/api/v1/owner/stock/items/{id}"))).GetProperty("movements").GetArrayLength());
    }

    [SkippableFact]
    public async Task An_item_can_be_edited_hidden_and_linked_to_a_website_product()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        string code = StockQa.Code("EDIT"), other = StockQa.Code("OTHER");
        var id = (await Json(await owner.PostAsync("/api/v1/owner/stock/items", new { code, name = "First name", unit = "piece" }))).GetProperty("id").GetInt64();
        await owner.PostAsync("/api/v1/owner/stock/items", new { code = other, name = "Other", unit = "piece" });

        string sku;
        await using (var db = TestApi.Db(pg))
            sku = (await db.Products.AsNoTracking().FirstAsync(p => p.Active)).Sku;

        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync($"/api/v1/owner/stock/items/{id}", new { name = "Better name", unit = "pair", product_sku = sku, note = "top shelf" })).StatusCode);
        var item = await StockQa.ItemAsync(owner, code);
        Assert.Equal("Better name", item.GetProperty("name").GetString());
        Assert.Equal("pair", item.GetProperty("unit").GetString());
        Assert.Equal(sku, item.GetProperty("product_sku").GetString());
        Assert.Equal("top shelf", item.GetProperty("note").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsync($"/api/v1/owner/stock/items/{id}", new { code = other })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync($"/api/v1/owner/stock/items/{id}", new { product_sku = "NO-SUCH-SKU" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsync("/api/v1/owner/stock/items/999999999", new { name = "x" })).StatusCode);

        // Hide it, then unlink it; a field that is left out does not change.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync($"/api/v1/owner/stock/items/{id}", new { active = false, product_sku = "" })).StatusCode);
        item = await StockQa.ItemAsync(owner, code);
        Assert.False(item.GetProperty("active").GetBoolean());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("product_sku").ValueKind);
        Assert.Equal("Better name", item.GetProperty("name").GetString());

        // Buying it again brings it back onto the list.
        await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.Line(id, 1, 500));
        Assert.True((await StockQa.ItemAsync(owner, code)).GetProperty("active").GetBoolean());
    }

    [SkippableFact]
    public async Task The_catalogue_sync_never_touches_stock()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var code = StockQa.Code("SYNC");
        string sku;
        await using (var db = TestApi.Db(pg))
            sku = (await db.Products.AsNoTracking().FirstAsync(p => p.Active)).Sku;
        await StockQa.PurchaseAsync(owner, "QA Wholesale", StockQa.NewLine(code, "pair", 4, 2500));
        var id = (await StockQa.ItemAsync(owner, code)).GetProperty("id").GetInt64();
        await owner.PutAsync($"/api/v1/owner/stock/items/{id}", new { product_sku = sku });

        await using (var db = TestApi.Db(pg))
            await new CatalogImportService(db).ImportFromDefaultPathsAsync();
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/v1/owner/catalog/sync")).StatusCode);

        var item = await StockQa.ItemAsync(owner, code);
        Assert.Equal(4, item.GetProperty("on_hand").GetInt32());
        Assert.Equal(2500, item.GetProperty("last_rate").GetInt32());
        Assert.Equal(sku, item.GetProperty("product_sku").GetString());
    }
}

/// <summary>The customer rate list: no login, the selling price only, and only what the owner ticked.</summary>
[Collection(DbCollection.Name)]
public class RateListTests(PostgresFixture pg) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await TestApi.EnsureCatalogAsync(pg);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    static async Task<long> IdAsync(PanelClient owner, string code) => (await StockQa.ItemAsync(owner, code)).GetProperty("id").GetInt64();

    static Task<HttpResponseMessage> EditAsync(PanelClient owner, long id, object body) => owner.PutAsync($"/api/v1/owner/stock/items/{id}", body);

    /// <summary>The public list, read with no cookie at all.</summary>
    static async Task<List<JsonElement>> PublicAsync(WebApplicationFactory<Program> app)
    {
        var res = await For(app).GetAsync("/api/v1/rate-list");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await Json(res)).GetProperty("items").EnumerateArray().ToList();
    }

    static bool Has(List<JsonElement> items, string code) => items.Any(i => i.GetProperty("name").GetString() == "QA " + code);

    [SkippableFact]
    public async Task Customers_see_only_the_ticked_items_with_the_selling_price()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var shown = StockQa.Code("RL");
        var priced = StockQa.Code("RL");
        var plain = StockQa.Code("RL");
        await StockQa.PurchaseAsync(owner, "QA Supplier",
            StockQa.NewLine(shown, "pair", 3, 12000), StockQa.NewLine(priced, "piece", 6, 800), StockQa.NewLine(plain, "piece", 2, 500));
        var shownId = await IdAsync(owner, shown);

        // A tick needs a selling price, and a price must be a sane number.
        Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(owner, await IdAsync(owner, plain), new { on_rate_list = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(owner, shownId, new { sale_price = -5 })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, shownId, new { sale_price = 14500, on_rate_list = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, await IdAsync(owner, priced), new { sale_price = 1300 })).StatusCode); // a price, no tick

        var items = await PublicAsync(app);
        var row = items.Single(i => i.GetProperty("name").GetString() == "QA " + shown);
        Assert.Equal(14500, row.GetProperty("price").GetInt32());
        Assert.Equal("pair", row.GetProperty("unit").GetString());
        // Three public facts and nothing else: no code, no count, no rate.
        Assert.Equal(new[] { "name", "price", "unit" }, row.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.False(Has(items, priced), "an item without the tick is not on the list");
        Assert.False(Has(items, plain));

        // The owner's own list shows the price and the tick.
        var mine = await StockQa.ItemAsync(owner, shown);
        Assert.Equal(14500, mine.GetProperty("sale_price").GetInt32());
        Assert.True(mine.GetProperty("on_rate_list").GetBoolean());

        // A hidden item leaves the customer list, and comes back when it is shown again.
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, shownId, new { active = false })).StatusCode);
        Assert.False(Has(await PublicAsync(app), shown));
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, shownId, new { active = true })).StatusCode);
        Assert.True(Has(await PublicAsync(app), shown));

        // An edit that does not mention the price leaves it alone.
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, shownId, new { note = "recounted" })).StatusCode);
        Assert.True(Has(await PublicAsync(app), shown));

        // Price 0 means "no selling price": the item leaves the list and the tick goes off.
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, shownId, new { sale_price = 0 })).StatusCode);
        Assert.False(Has(await PublicAsync(app), shown));
        mine = await StockQa.ItemAsync(owner, shown);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("sale_price").ValueKind);
        Assert.False(mine.GetProperty("on_rate_list").GetBoolean());
    }

    [SkippableFact]
    public async Task The_page_opens_without_a_login_and_runs_no_script()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var code = StockQa.Code("RLP");
        await StockQa.PurchaseAsync(owner, "QA Supplier", StockQa.NewLine(code, "pair", 1, 9000));
        var name = "QA <b>bold</b> & \"quote\" " + code;
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, await IdAsync(owner, code), new { name, sale_price = 22500, on_rate_list = true })).StatusCode);

        var res = await For(app).GetAsync("/rates");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType!.MediaType);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("Rs 22,500", html);
        // A name is text, never markup.
        Assert.Contains("QA &lt;b&gt;bold&lt;/b&gt; &amp; &quot;quote&quot; " + code, html);
        Assert.DoesNotContain("<b>bold</b>", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("noindex", html);

        // Nothing may run or load except the page's own style block, and the policy names exactly that block.
        var csp = string.Join(" ", res.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", csp);
        Assert.DoesNotContain("script-src", csp);
        var style = html.Split("<style>")[1].Split("</style>")[0];
        var hash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(style)));
        Assert.Contains("'sha256-" + hash + "'", csp);

        Assert.Equal(HttpStatusCode.OK, (await For(app).GetAsync("/rates/")).StatusCode);
    }

    [SkippableFact]
    public async Task Customers_can_search_the_list()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var a = StockQa.Code("SRCH");
        var b = StockQa.Code("SRCH");
        await StockQa.PurchaseAsync(owner, "QA Supplier", StockQa.NewLine(a, "pair", 1, 9000), StockQa.NewLine(b, "piece", 1, 900));
        var tag = Guid.NewGuid().ToString("N")[..6];
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, await IdAsync(owner, a), new { name = $"Zq{tag} J-C22 bar light", sale_price = 2400, on_rate_list = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(owner, await IdAsync(owner, b), new { name = $"Zq{tag} round lamp", sale_price = 1300, on_rate_list = true })).StatusCode);

        async Task<string> Page(string q) => await (await For(app).GetAsync("/rates?q=" + Uri.EscapeDataString(q))).Content.ReadAsStringAsync();

        // Every word must match; spaces, dashes and case do not matter.
        var html = await Page($"zq{tag} jc22");
        Assert.Contains($"Zq{tag} J-C22 bar light", html);
        Assert.DoesNotContain($"Zq{tag} round lamp", html);
        Assert.Contains("1 item found", html);
        Assert.Contains($"Zq{tag} round lamp", await Page($"ZQ{tag} piece"));
        Assert.Contains("Nothing found", await Page($"zq{tag} nosuchword"));
        // A number is a whole number: "22" finds J-C22, "2" does not.
        Assert.Contains($"Zq{tag} J-C22 bar light", await Page($"zq{tag} 22"));
        Assert.Contains("Nothing found", await Page($"zq{tag} 2"));
        // What the customer typed comes back as text, never markup.
        var echo = await Page("<script>x</script>");
        Assert.DoesNotContain("<script>", echo);
        Assert.Contains("&lt;script&gt;", echo);
        // The search form may submit to this page only.
        var res = await For(app).GetAsync("/rates");
        Assert.Contains("form-action 'self'", string.Join(" ", res.Headers.GetValues("Content-Security-Policy")));
    }

    [SkippableFact]
    public async Task The_customers_address_opens_the_list_at_its_front_door_and_other_addresses_go_to_the_panel()
    {
        Ready();
        await using var app = TestApi.Create(pg).WithWebHostBuilder(b =>
        {
            b.UseSetting("RateList:Hosts:0", "rates.qa.test");
            b.UseSetting("RateList:PublicUrl", "https://rates.qa.test/");
        });
        var http = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Any other address: the front door leads to the panel, as it always did.
        var panel = await http.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, panel.StatusCode);
        Assert.Equal("/panel/", panel.Headers.Location!.OriginalString);

        // The customers' address: the front door is the rate list itself.
        var req = new HttpRequestMessage(HttpMethod.Get, "/");
        req.Headers.Host = "rates.qa.test";
        var front = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, front.StatusCode);
        Assert.Contains("<h1>Rate list</h1>", await front.Content.ReadAsStringAsync());
        Assert.Contains("default-src 'none'", string.Join(" ", front.Headers.GetValues("Content-Security-Policy")));

        // The owner's Stock screen is told which address to hand out.
        var owner = await StockQa.OwnerAsync(app);
        var list = await Json(await owner.GetAsync("/api/v1/owner/stock"));
        Assert.Equal("https://rates.qa.test/", list.GetProperty("rate_list_url").GetString());
    }
}

/// <summary>
/// The owner's hard rule: purchase rates and supplier names never appear outside the owner's stock screens.
/// These tests fail the build if a later change breaks that.
/// </summary>
[Collection(DbCollection.Name)]
public class StockLeakGuardTests(PostgresFixture pg) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await TestApi.EnsureCatalogAsync(pg);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    [SkippableFact]
    public async Task Every_stock_route_sits_in_the_owner_group()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        using var _ = app.CreateClient(); // builds the host, so the routes exist
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var stock = routes.Where(e => (e.RoutePattern.RawText ?? "").Contains("stock", StringComparison.OrdinalIgnoreCase)).ToList();

        Assert.True(stock.Count >= 9, "the stock routes should be mapped");
        foreach (var e in stock)
        {
            Assert.StartsWith("/api/v1/owner/stock", e.RoutePattern.RawText);
            Assert.Contains(e.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == "owner");
        }
    }

    [SkippableFact]
    public async Task Rates_and_supplier_names_stay_out_of_every_other_response_and_out_of_the_audit_log()
    {
        Ready();
        await using var app = TestApi.Create(pg);
        var owner = await StockQa.OwnerAsync(app);
        var seller = await StockQa.SellerAsync(app);
        var started = DateTimeOffset.UtcNow.AddSeconds(-5);

        // Markers that cannot appear by accident.
        var supplier = "ZZ Secret Supplier " + Guid.NewGuid().ToString("N")[..8];
        const int rate = 7654321;
        var code = StockQa.Code("LEAK");
        string sku;
        await using (var db = TestApi.Db(pg))
            sku = (await db.Products.AsNoTracking().FirstAsync(p => p.Active && p.SellerId == StockQa.Seller)).Sku;
        var purchase = await StockQa.PurchaseAsync(owner, supplier, StockQa.NewLine(code, "pair", 2, rate));
        var id = (await StockQa.ItemAsync(owner, code)).GetProperty("id").GetInt64();
        await owner.PutAsync($"/api/v1/owner/stock/items/{id}", new { product_sku = sku });
        await owner.PostAsync("/api/v1/owner/stock/sales", new { item_id = id, qty = 1, price = 8000000 });
        await owner.PostAsync("/api/v1/owner/stock/corrections", new { item_id = id, counted = 5, reason = "recount" });
        await owner.PutAsync($"/api/v1/owner/stock/purchases/{purchase}", new { paid = false });
        // The same item goes on the customer rate list, which anyone can read without a login.
        var privateNote = "ZZ private note " + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync($"/api/v1/owner/stock/items/{id}", new { note = privateNote, sale_price = 8111111, on_rate_list = true })).StatusCode);

        // The owner's stock screens do show them (otherwise this test proves nothing).
        var stockPage = await (await owner.GetAsync("/api/v1/owner/stock")).Content.ReadAsStringAsync();
        Assert.Contains(rate.ToString(), stockPage);
        Assert.Contains(supplier, await (await owner.GetAsync("/api/v1/owner/stock/purchases")).Content.ReadAsStringAsync());

        // An order for the linked product, so the order screens and the CSV have something to show.
        var order = await TestApi.PostOrderAsync(app.CreateClient(), TestApi.Order(TestApi.Phone(), TestApi.OrderId(), (sku, 1, await PriceAsync(sku))));
        var orderBody = await order.Content.ReadAsStringAsync();

        var checks = new List<(string Where, string Body)> { ("POST /orders", orderBody) };
        async Task Add(string where, PanelClient c, string path) => checks.Add((where, await (await c.GetAsync(path)).Content.ReadAsStringAsync()));
        await Add("seller orders", seller, "/api/v1/seller/orders");
        await Add("seller interest", seller, "/api/v1/seller/interest");
        await Add("seller profile", seller, "/api/v1/seller/profile");
        await Add("owner products", owner, "/api/v1/owner/products");
        await Add("owner orders", owner, "/api/v1/owner/orders");
        await Add("owner orders csv", owner, "/api/v1/owner/orders.csv");
        await Add("owner dashboard", owner, "/api/v1/owner/dashboard");
        await Add("owner sellers", owner, "/api/v1/owner/sellers");
        await Add("health", For(app), "/api/v1/health");
        await Add("rate list page", For(app), "/rates");
        await Add("rate list json", For(app), "/api/v1/rate-list");
        // The item is really on the public list (otherwise the two lines above prove nothing).
        Assert.Contains("QA " + code, checks.Single(c => c.Where == "rate list page").Body);
        Assert.Contains("8111111", checks.Single(c => c.Where == "rate list json").Body);

        foreach (var (where, body) in checks)
        {
            Assert.DoesNotContain(supplier, body);
            Assert.DoesNotContain(privateNote, body);
            Assert.DoesNotContain(rate.ToString(), body);
            Assert.False(body.Contains("unit_cost", StringComparison.OrdinalIgnoreCase), where + " mentions unit_cost");
            Assert.False(body.Contains("supplier", StringComparison.OrdinalIgnoreCase), where + " mentions supplier");
        }

        // audit_log keeps who did what, with ids and counts only.
        await using (var db = TestApi.Db(pg))
        {
            var audit = await db.AuditLog.AsNoTracking().Where(a => a.At >= started && a.Action.StartsWith("stock.")).ToListAsync();
            Assert.True(audit.Count >= 5, "stock actions should be audited");
            foreach (var a in audit)
            {
                var text = (a.BeforeJson ?? "") + (a.AfterJson ?? "") + a.EntityId;
                Assert.DoesNotContain(supplier, text);
                Assert.DoesNotContain(rate.ToString(), text);
                Assert.DoesNotContain("8000000", text);
            }
        }
    }

    async Task<int> PriceAsync(string sku)
    {
        await using var db = TestApi.Db(pg);
        return (await db.Products.AsNoTracking().SingleAsync(p => p.Sku == sku)).Price;
    }
}
