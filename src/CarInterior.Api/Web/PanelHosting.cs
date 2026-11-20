using Microsoft.AspNetCore.StaticFiles;

namespace CarInterior.Api.Web;

/// <summary>
/// Serves the built React panel from wwwroot/panel (spec §1 "one deployable"). Strict CSP: no inline scripts, same-origin only
/// (spec §7). The panel uses hash routing, so only /panel/ and its assets exist on the server.
/// </summary>
public static class PanelHosting
{
    public const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; " +
        "frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    public static WebApplication UsePanelStaticFiles(this WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/panel"))
            {
                ctx.Response.OnStarting(() =>
                {
                    ctx.Response.Headers.ContentSecurityPolicy = Csp;
                    ctx.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
                    return Task.CompletedTask;
                });
            }
            await next();
        });

        app.UseDefaultFiles(new DefaultFilesOptions { RequestPath = "" });
        app.UseStaticFiles(new StaticFileOptions
        {
            ContentTypeProvider = new FileExtensionContentTypeProvider(),
            OnPrepareResponse = c =>
            {
                var path = c.Context.Request.Path.Value ?? "";
                // Vite assets have content hashes → cache forever; index.html must always be fresh.
                c.Context.Response.Headers.CacheControl = path.Contains("/assets/", StringComparison.Ordinal)
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
            },
        });
        return app;
    }
}
