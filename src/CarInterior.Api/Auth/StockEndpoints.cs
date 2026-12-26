using System.Text.Json.Serialization;
using CarInterior.Api.Web;
using CarInterior.Infrastructure.Panel;
using CarInterior.Infrastructure.Stock;

namespace CarInterior.Api.Auth;

/// <summary>
/// Stock counting, OWNER ONLY. These routes are mapped on the /api/v1/owner group, so every one needs the owner role and a
/// 2FA sign-in, and every write needs the antiforgery header. This is the only place purchase rates and supplier names
/// leave the database. Do not add a stock route to the seller group or to the public endpoints.
/// </summary>
public static class StockEndpoints
{
    public sealed class ItemRequest
    {
        [JsonPropertyName("code")] public string? Code { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("unit")] public string? Unit { get; set; }
        [JsonPropertyName("product_sku")] public string? ProductSku { get; set; }
        [JsonPropertyName("note")] public string? Note { get; set; }
        [JsonPropertyName("active")] public bool? Active { get; set; }
        [JsonPropertyName("sale_price")] public int? SalePrice { get; set; }
        [JsonPropertyName("on_rate_list")] public bool? OnRateList { get; set; }

        public StockItemInput ToInput() => new(Code, Name, Unit, ProductSku, Note, Active, SalePrice, OnRateList);
    }

    public sealed class PurchaseLineRequest
    {
        [JsonPropertyName("item_id")] public long? ItemId { get; set; }
        [JsonPropertyName("new_item")] public ItemRequest? NewItem { get; set; }
        [JsonPropertyName("qty")] public int Qty { get; set; }
        [JsonPropertyName("rate")] public int Rate { get; set; }
    }

    public sealed class PurchaseRequest
    {
        [JsonPropertyName("supplier")] public string? Supplier { get; set; }
        [JsonPropertyName("invoice_date")] public string? InvoiceDate { get; set; }
        [JsonPropertyName("paid")] public bool Paid { get; set; }
        [JsonPropertyName("note")] public string? Note { get; set; }
        [JsonPropertyName("lines")] public List<PurchaseLineRequest?>? Lines { get; set; }
    }

    public sealed class PurchaseUpdateRequest
    {
        [JsonPropertyName("paid")] public bool? Paid { get; set; }
        [JsonPropertyName("supplier")] public string? Supplier { get; set; }
        [JsonPropertyName("note")] public string? Note { get; set; }
    }

    public sealed class SaleRequest
    {
        [JsonPropertyName("item_id")] public long ItemId { get; set; }
        [JsonPropertyName("qty")] public int Qty { get; set; }
        [JsonPropertyName("channel")] public string? Channel { get; set; }
        [JsonPropertyName("price")] public int? Price { get; set; }
        [JsonPropertyName("note")] public string? Note { get; set; }
    }

    public sealed class CorrectionRequest
    {
        [JsonPropertyName("item_id")] public long ItemId { get; set; }
        [JsonPropertyName("counted")] public int Counted { get; set; }
        [JsonPropertyName("reason")] public string? Reason { get; set; }
    }

    static IResult Json(PanelResult r) => Results.Json(r.Body, statusCode: r.Status);
    static IResult Bad() => Results.Json(new { ok = false, error = "invalid_request" }, statusCode: 400);

    /// <summary><paramref name="owner"/> must be the /api/v1/owner group (owner role + 2FA).</summary>
    internal static void Map(RouteGroupBuilder owner)
    {
        var g = owner.MapGroup("/stock");

        g.MapGet("", async (StockService stock, IConfiguration config, CancellationToken ct) =>
            Results.Json(await stock.ListAsync(ct, Endpoints.RateListOptions.CleanPublicUrl(config["RateList:PublicUrl"]))));

        g.MapGet("/items/{id:long}", async (long id, StockService stock, CancellationToken ct) => Json(await stock.ItemAsync(id, ct)));

        g.MapPost("/items", async (HttpContext ctx, StockService stock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<ItemRequest>(ctx.Request, 4096, ct);
            if (!body.Ok) return Bad();
            return Json(await stock.CreateItemAsync(body.Value!.ToInput(), AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPut("/items/{id:long}", async (HttpContext ctx, long id, StockService stock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<ItemRequest>(ctx.Request, 4096, ct);
            if (!body.Ok) return Bad();
            return Json(await stock.UpdateItemAsync(id, body.Value!.ToInput(), AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapGet("/purchases", async (StockService stock, CancellationToken ct) => Results.Json(await stock.PurchasesAsync(ct)));

        g.MapPost("/purchases", async (HttpContext ctx, StockService stock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<PurchaseRequest>(ctx.Request, 64 * 1024, ct);
            if (!body.Ok) return Bad();
            var r = body.Value!;
            if (r.Lines != null && r.Lines.Any(l => l == null)) return Bad();
            var lines = (r.Lines ?? []).Select(l => new StockPurchaseLineInput(l!.ItemId, l.NewItem?.ToInput(), l.Qty, l.Rate)).ToList();
            return Json(await stock.AddPurchaseAsync(new StockPurchaseInput(r.Supplier, r.InvoiceDate, r.Paid, r.Note, lines), AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPut("/purchases/{id:long}", async (HttpContext ctx, long id, StockService stock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<PurchaseUpdateRequest>(ctx.Request, 2048, ct);
            if (!body.Ok) return Bad();
            var r = body.Value!;
            return Json(await stock.UpdatePurchaseAsync(id, r.Paid, r.Supplier, r.Note, AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/sales", async (HttpContext ctx, StockService stock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<SaleRequest>(ctx.Request, 2048, ct);
            if (!body.Ok) return Bad();
            var r = body.Value!;
            return Json(await stock.AddSaleAsync(new StockSaleInput(r.ItemId, r.Qty, r.Channel, r.Price, r.Note), AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/corrections", async (HttpContext ctx, StockService stock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<CorrectionRequest>(ctx.Request, 2048, ct);
            if (!body.Ok) return Bad();
            var r = body.Value!;
            return Json(await stock.CorrectAsync(new StockCorrectionInput(r.ItemId, r.Counted, r.Reason), AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/movements/{id:long}/undo", async (HttpContext ctx, long id, StockService stock, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<PanelEndpoints.ReasonRequest>(ctx.Request, 1024, ct);
            return Json(await stock.ReverseAsync(id, body.Value?.Reason, AuthSetup.ActorOf(ctx.User), ct));
        }).AddEndpointFilter(AuthSetup.RequireCsrf);
    }
}
