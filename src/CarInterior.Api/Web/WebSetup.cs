using System.Threading.RateLimiting;
using CarInterior.Infrastructure.Orders;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Serilog.Context;

namespace CarInterior.Api.Web;

public sealed class RateLimitOptions
{
    public const string Section = "RateLimits";
    public int OrdersPerIpPerMinute { get; set; } = 10;
    public int PublicPostsPerIpPerMinute { get; set; } = 120;
}

/// <summary>CORS, per-IP rate limiting, generic errors with correlation IDs, and security headers (spec §4, §7).</summary>
public static class WebSetup
{
    public const string StorefrontCors = "storefront";
    public const string OrdersLimiter = "orders";
    public const string PublicLimiter = "public";
    public const string TooManyRequests = "Too many requests; please wait a minute and try again";

    public static WebApplicationBuilder AddCarInteriorWeb(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var config = builder.Configuration;

        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false; // BE-008
            k.Limits.MaxRequestBodySize = 64 * 1024; // public endpoints cap lower themselves; nothing needs more
            k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
            k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
        });

        services.Configure<OrderOptions>(config.GetSection(OrderOptions.Section));
        services.Configure<TurnstileOptions>(config.GetSection(TurnstileOptions.Section));
        services.Configure<RateLimitOptions>(config.GetSection(RateLimitOptions.Section));

        services.AddSingleton(TrustedProxies.FromConfig(config)); // fails at startup on a bad CIDR, not on first request
        services.AddHttpClient<TurnstileVerifier>(c => c.Timeout = TimeSpan.FromSeconds(10));

        var origins = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        services.AddCors(o => o.AddPolicy(StorefrontCors, p => p
            .WithOrigins(origins)
            .WithMethods("POST")
            .WithHeaders("Content-Type")
            .SetPreflightMaxAge(TimeSpan.FromHours(1))));

        var limits = config.GetSection(RateLimitOptions.Section).Get<RateLimitOptions>() ?? new RateLimitOptions();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.ContentType = "application/json";
                await ctx.HttpContext.Response.WriteAsJsonAsync(ErrorResponse.Of(TooManyRequests), ct);
            };
            o.AddPolicy(OrdersLimiter, http => RateLimitPartition.GetFixedWindowLimiter(
                "o:" + ClientIp.Get(http),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, limits.OrdersPerIpPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
            o.AddPolicy(PublicLimiter, http => RateLimitPartition.GetFixedWindowLimiter(
                "p:" + ClientIp.Get(http),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, limits.PublicPostsPerIpPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });

        return builder;
    }

    public static WebApplication UseCarInteriorWeb(this WebApplication app)
    {
        var isDev = app.Environment.IsDevelopment();

        // Behind Cloudflare Tunnel Kestrel sees plain HTTP from cloudflared (or from nginx in Docker). Trust
        // X-Forwarded-Proto ONLY from loopback (the defaults: 127.0.0.0/8 and ::1) plus Network:TrustedProxies, so
        // Request.IsHttps is true for real HTTPS visitors. Without this, Secure-only antiforgery refuses every panel
        // request (found in the BE-P6 production dry run).
        var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedProto };
        var trusted = app.Services.GetRequiredService<TrustedProxies>();
        foreach (var net in trusted.Networks) forwarded.KnownIPNetworks.Add(net);
        if (trusted.Networks.Count > 0)
            app.Logger.LogInformation("Trusting proxy headers from loopback and {Networks}", string.Join(", ", trusted.Networks));
        app.UseForwardedHeaders(forwarded);

        // Correlation ID on every response and every log line of the request.
        app.Use(async (ctx, next) =>
        {
            var id = ctx.TraceIdentifier;
            // OnStarting so the headers survive the exception handler clearing the response.
            ctx.Response.OnStarting(() =>
            {
                var h = ctx.Response.Headers;
                h["X-Correlation-Id"] = id;
                h["X-Content-Type-Options"] = "nosniff";
                h["Referrer-Policy"] = "no-referrer";
                h["X-Frame-Options"] = "DENY";
                if (!isDev) h["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
                return Task.CompletedTask;
            });
            using (LogContext.PushProperty("CorrelationId", id))
                await next();
        });

        // MP-019: never leak exception details. Known validation errors are returned by the endpoints themselves.
        app.UseExceptionHandler(errorApp => errorApp.Run(async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
            ctx.Response.ContentType = "application/json";
            var feature = ctx.Features.Get<IExceptionHandlerFeature>();
            if (feature != null)
                ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("CarInterior.Errors")
                    .LogError(feature.Error, "Unhandled error on {Path}", ctx.Request.Path);
            await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "server_error", correlation_id = ctx.TraceIdentifier });
        }));

        app.UseCors();
        app.UseRateLimiter();

        var turnstile = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TurnstileOptions>>().Value;
        if (!turnstile.Enabled && !isDev)
            app.Logger.LogWarning("Turnstile:SecretKey is not set: bot verification on public forms is OFF");

        return app;
    }
}
