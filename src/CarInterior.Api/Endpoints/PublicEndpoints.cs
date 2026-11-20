using System.Text.Json.Serialization;
using CarInterior.Api.Web;
using CarInterior.Infrastructure.Applications;
using CarInterior.Infrastructure.Events;
using CarInterior.Infrastructure.Orders;

namespace CarInterior.Api.Endpoints;

public static class PublicEndpoints
{
    public sealed class EventRequest
    {
        [JsonPropertyName("event")] public string? Event { get; set; }
        [JsonPropertyName("sku")] public string? Sku { get; set; }
        [JsonPropertyName("sid")] public string? Sid { get; set; }
    }

    public static IEndpointRouteBuilder MapPublicEndpoints(this IEndpointRouteBuilder app)
    {
        // Beacons: always 204, never touches the database on the request path (MP-006).
        app.MapPost("/api/v1/events", async (HttpContext ctx, EventCounter counter, CancellationToken ct) =>
            {
                var body = await JsonBody.ReadAsync<EventRequest>(ctx.Request, 1024, ct);
                if (body.Ok) counter.Track(body.Value!.Event, body.Value.Sku, body.Value.Sid);
                return Results.NoContent();
            })
            .RequireCors(WebSetup.StorefrontCors)
            .RequireRateLimiting(WebSetup.PublicLimiter);

        app.MapPost("/api/v1/seller-applications", async (
                HttpContext ctx, SellerApplicationService apps, TurnstileVerifier turnstile, CancellationToken ct) =>
            {
                var body = await JsonBody.ReadAsync<SellerApplicationRequest>(ctx.Request, 8 * 1024, ct);
                if (!body.Ok) return Results.Json(ErrorResponse.Of(body.Error), statusCode: body.Status);
                if (!await turnstile.VerifyAsync(body.Value!.TurnstileToken, ClientIp.Get(ctx), ct))
                    return Results.Json(ErrorResponse.Of(TurnstileVerifier.FailedMessage), statusCode: 400);
                var outcome = await apps.CreateAsync(body.Value, ct);
                return Results.Json(outcome.Body, statusCode: outcome.StatusCode);
            })
            .RequireCors(WebSetup.StorefrontCors)
            .RequireRateLimiting(WebSetup.OrdersLimiter);

        return app;
    }
}
