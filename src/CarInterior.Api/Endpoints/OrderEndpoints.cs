using CarInterior.Api.Web;
using CarInterior.Infrastructure.Orders;
using Microsoft.Extensions.Options;

namespace CarInterior.Api.Endpoints;

public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/orders", async (
                HttpContext ctx,
                OrderService orders,
                TurnstileVerifier turnstile,
                IOptions<OrderOptions> options,
                CancellationToken ct) =>
            {
                var body = await JsonBody.ReadAsync<OrderRequest>(ctx.Request, options.Value.MaxBodyBytes, ct);
                if (!body.Ok) return Results.Json(ErrorResponse.Of(body.Error), statusCode: body.Status);

                // A resend of an order that is already saved gets its original answer, even though the
                // single-use Turnstile token was spent by the first request.
                var replay = await orders.TryReplayAsync(body.Value!, ct);
                if (replay != null) return Results.Json(replay.Body, statusCode: replay.StatusCode);

                if (!await turnstile.VerifyAsync(body.Value!.TurnstileToken, ClientIp.Get(ctx), ct))
                    return Results.Json(ErrorResponse.Of(TurnstileVerifier.FailedMessage), statusCode: 400);

                var outcome = await orders.CreateAsync(body.Value, ct);
                return Results.Json(outcome.Body, statusCode: outcome.StatusCode);
            })
            .RequireCors(WebSetup.StorefrontCors)
            .RequireRateLimiting(WebSetup.OrdersLimiter);

        return app;
    }
}
