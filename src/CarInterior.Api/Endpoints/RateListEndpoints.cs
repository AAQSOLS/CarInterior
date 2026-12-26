using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using CarInterior.Api.Web;
using CarInterior.Infrastructure.Stock;

namespace CarInterior.Api.Endpoints;

public sealed class RateListOptions
{
    public const string Section = "RateList";
    /// <summary>The shop name printed above the list.</summary>
    public string Brand { get; set; } = "CarInterior.pk";
    /// <summary>Where the button under the list goes. Empty, or not an http(s) address = no button.</summary>
    public string OrderUrl { get; set; } = "https://www.carinterior.pk/";
    public string OrderText { get; set; } = "Order at www.carinterior.pk";
    /// <summary>Host names whose front page ("/") IS the rate list, for example rates.carinterior.pk. Every other host goes to the panel.</summary>
    public string[] Hosts { get; set; } = [];
    /// <summary>The address customers are given. The owner's Stock screen shows and copies this one. Empty = this server's own /rates.</summary>
    public string PublicUrl { get; set; } = "";

    /// <summary><see cref="PublicUrl"/> when it is a real http(s) address, else null.</summary>
    public static string? CleanPublicUrl(string? value) =>
        Uri.TryCreate((value ?? "").Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
            ? u.AbsoluteUri : null;
}

/// <summary>
/// The customer rate list: a page anyone can open WITHOUT a login. It shows what the owner ticked in the Stock screen:
/// name, unit and SELLING price. Purchase rates, supplier names, counts, notes and codes never come here: this file only
/// knows <see cref="RateListRow"/>, which has three fields. The routes do not carry the word "stock" on purpose
/// (StockLeakGuardTests keeps every stock route inside the owner group).
/// </summary>
public static class RateListEndpoints
{
    public const string PagePath = "/rates";
    public const string JsonPath = "/api/v1/rate-list";

    // No script at all, and only this one style block may run: the hash below is its SHA-256.
    const string Css = """
        *{box-sizing:border-box}
        html{-webkit-text-size-adjust:100%}
        body{margin:0;font-family:system-ui,-apple-system,"Segoe UI",Roboto,Arial,sans-serif;background:#f3f4f6;color:#111827;line-height:1.45}
        main{max-width:680px;margin:0 auto;padding:20px 16px 40px}
        .brand{margin:0;font-size:14px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;color:#0f766e}
        h1{margin:4px 0 2px;font-size:28px;line-height:1.2}
        .date{margin:0 0 16px;font-size:14px;color:#4b5563}
        .card{background:#fff;border:1px solid #e5e7eb;border-radius:12px;overflow:hidden}
        table{width:100%;border-collapse:collapse}
        th,td{padding:12px 14px;text-align:left;vertical-align:top;border-bottom:1px solid #e5e7eb}
        tr:last-child td{border-bottom:0}
        th{font-size:12px;letter-spacing:.04em;text-transform:uppercase;color:#4b5563;background:#f9fafb}
        td.name{font-weight:600;overflow-wrap:anywhere}
        .sub{display:block;margin-top:2px;font-size:14px;font-weight:400;color:#4b5563}
        .num{text-align:right;white-space:nowrap}
        td.num{font-weight:700;font-variant-numeric:tabular-nums}
        .empty{padding:24px 14px;margin:0;color:#4b5563}
        .foot{margin:14px 2px 0;font-size:14px;color:#4b5563}
        .btn{display:inline-block;margin-top:16px;padding:12px 18px;border-radius:10px;background:#0f766e;color:#fff;font-weight:700;text-decoration:none}
        .btn:focus-visible{outline:3px solid #99f6e4;outline-offset:2px}
        @media (max-width:420px){h1{font-size:24px}th,td{padding:10px 10px}}
        @media (prefers-color-scheme:dark){
        body{background:#0b1220;color:#f3f4f6}
        .brand{color:#5eead4}
        .date,.foot,.sub,.empty{color:#cbd5e1}
        .card{background:#111827;border-color:#374151}
        th{background:#1f2937;color:#cbd5e1}
        th,td{border-bottom-color:#374151}
        .btn{background:#14b8a6;color:#042f2e}
        }
        @media print{body{background:#fff}.btn{display:none}}
        """;

    static readonly string Csp =
        "default-src 'none'; style-src 'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Css))) +
        "'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    static readonly TimeSpan Pakistan = TimeSpan.FromHours(5); // no daylight saving
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static IEndpointRouteBuilder MapRateListEndpoints(this IEndpointRouteBuilder app)
    {
        var opt = app.ServiceProvider.GetRequiredService<IConfiguration>().GetSection(RateListOptions.Section).Get<RateListOptions>()
            ?? new RateListOptions();

        app.MapGet(JsonPath, async (HttpContext ctx, RateListService rates, CancellationToken ct) =>
            {
                var list = await rates.GetAsync(ct);
                ctx.Response.Headers.CacheControl = "public, max-age=60";
                return Results.Json(new
                {
                    ok = true,
                    updated_at = list.UpdatedAt,
                    items = list.Items.Select(i => new { name = i.Name, unit = i.Unit, price = i.Price }),
                });
            })
            .RequireRateLimiting(WebSetup.PublicLimiter);

        async Task<IResult> Page(HttpContext ctx, RateListService rates, CancellationToken ct)
        {
            var list = await rates.GetAsync(ct);
            var h = ctx.Response.Headers;
            h.ContentSecurityPolicy = Csp;
            h.CacheControl = "public, max-age=60";
            h["X-Robots-Tag"] = "noindex, nofollow";
            return Results.Content(Render(list, opt), "text/html; charset=utf-8");
        }

        app.MapGet(PagePath, Page).RequireRateLimiting(WebSetup.PublicLimiter);

        // The front door. On the customers' address (RateList:Hosts) it is the rate list itself, so the link is short.
        // On every other address it leads to the panel, as before.
        var rateHosts = (opt.Hosts ?? []).Select(h => (h ?? "").Trim()).Where(h => h.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        app.MapGet("/", (HttpContext ctx, RateListService rates, CancellationToken ct) =>
                rateHosts.Contains(ctx.Request.Host.Host) ? Page(ctx, rates, ct) : Task.FromResult(Results.Redirect("/panel/")))
            .RequireRateLimiting(WebSetup.PublicLimiter);

        return app;
    }

    static string E(string s) => HtmlEncoder.Default.Encode(s);

    static string UnitText(string unit) => unit == "pair" ? "Price for a pair" : "Price for 1 piece";

    internal static string Render(RateList list, RateListOptions opt)
    {
        var brand = string.IsNullOrWhiteSpace(opt.Brand) ? "Rate list" : opt.Brand.Trim();
        var date = list.UpdatedAt?.ToOffset(Pakistan).ToString("d MMM yyyy", Inv);
        var sb = new StringBuilder(4096);
        sb.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
          .Append("<meta name=\"robots\" content=\"noindex, nofollow\">\n")
          .Append("<title>Rate list | ").Append(E(brand)).Append("</title>\n")
          .Append("<meta name=\"description\" content=\"").Append(E(brand)).Append(" rate list. Prices in Pakistani rupees");
        if (date != null) sb.Append(", as of ").Append(E(date));
        sb.Append(".\">\n")
          .Append("<meta property=\"og:title\" content=\"Rate list | ").Append(E(brand)).Append("\">\n")
          .Append("<meta property=\"og:type\" content=\"website\">\n")
          .Append("<style>").Append(Css).Append("</style>\n</head>\n<body>\n<main>\n")
          .Append("<p class=\"brand\">").Append(E(brand)).Append("</p>\n<h1>Rate list</h1>\n");
        sb.Append("<p class=\"date\">").Append(date != null ? "Rates as of " + E(date) : "No rates are listed yet").Append("</p>\n");

        sb.Append("<div class=\"card\">\n");
        if (list.Items.Count == 0)
        {
            sb.Append("<p class=\"empty\">The rate list is empty right now. Please look again later.</p>\n");
        }
        else
        {
            sb.Append("<table>\n<thead><tr><th scope=\"col\">Item</th><th scope=\"col\" class=\"num\">Price</th></tr></thead>\n<tbody>\n");
            foreach (var i in list.Items)
            {
                // The unit sits under the name, so a phone shows it too (a third column does not fit there).
                sb.Append("<tr><td class=\"name\">").Append(E(i.Name)).Append("<span class=\"sub\">").Append(UnitText(i.Unit))
                  .Append("</span></td><td class=\"num\">Rs ").Append(i.Price.ToString("N0", Inv)).Append("</td></tr>\n");
            }
            sb.Append("</tbody>\n</table>\n");
        }
        sb.Append("</div>\n");

        if (list.Items.Count > 0)
        {
            sb.Append("<p class=\"foot\">Prices are in Pakistani rupees (Rs).");
            if (list.Items.Any(i => i.Unit == "pair")) sb.Append(" A pair is 2 pieces.");
            sb.Append("</p>\n");
        }

        if (Uri.TryCreate(opt.OrderUrl, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            && !string.IsNullOrWhiteSpace(opt.OrderText))
        {
            sb.Append("<a class=\"btn\" href=\"").Append(E(url.AbsoluteUri)).Append("\" rel=\"noopener\">").Append(E(opt.OrderText.Trim())).Append("</a>\n");
        }
        sb.Append("</main>\n</body>\n</html>\n");
        return sb.ToString();
    }
}
