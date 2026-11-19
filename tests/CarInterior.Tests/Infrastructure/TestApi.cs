using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CarInterior.Infrastructure.Catalog;
using CarInterior.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CarInterior.Tests.Infrastructure;

/// <summary>Helpers for API tests against the real PostgreSQL test DB.</summary>
public static class TestApi
{
    /// <summary>API with generous limits so tests don't trip each other; pass overrides for limit tests.</summary>
    public static WebApplicationFactory<Program> Create(
        PostgresFixture pg,
        IDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("ConnectionStrings:Default", pg.ConnectionString);
            b.UseSetting("RateLimits:OrdersPerIpPerMinute", "100000");
            b.UseSetting("RateLimits:PublicPostsPerIpPerMinute", "100000");
            b.UseSetting("Orders:GlobalPerHour", "100000");
            b.UseSetting("Notifications:WorkerEnabled", "false"); // tests drive NotificationProcessor directly
            b.UseSetting("CarInterior:LogDirectory", Path.Combine(Path.GetTempPath(), "carinterior-test-logs"));
            if (settings != null)
                foreach (var kv in settings) b.UseSetting(kv.Key, kv.Value);
            if (services != null) b.ConfigureTestServices(services);
        });
    }

    public static AppDbContext Db(PostgresFixture pg) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(pg.ConnectionString).Options);

    public static async Task EnsureCatalogAsync(PostgresFixture pg)
    {
        await using var db = Db(pg);
        await new CatalogImportService(db).ImportFromDefaultPathsAsync();
    }

    public static string Phone() => "03" + RandomNumberGenerator.GetInt32(100_000_000, 999_999_999).ToString();

    public static string OrderId() => "CIPK-QA-" + RandomNumberGenerator.GetHexString(8, lowercase: false);

    /// <summary>A valid storefront-shaped order body (same fields index.html sends).</summary>
    public static Dictionary<string, object?> Order(string phone, string? orderId, params (string Sku, int Qty, int Price)[] lines)
    {
        var subtotal = lines.Sum(l => l.Qty * l.Price);
        return new Dictionary<string, object?>
        {
            ["action"] = "create_order",
            ["order_id"] = orderId,
            ["channel"] = "website",
            ["payment_method"] = "Cash on Delivery",
            ["items"] = lines.Select(l => new Dictionary<string, object> { ["sku"] = l.Sku, ["qty"] = l.Qty, ["price"] = l.Price }).ToList(),
            ["subtotal"] = subtotal,
            ["customer_name"] = "QA Tester",
            ["customer_phone"] = phone,
            ["customer_email"] = "qa@example.com",
            ["customer_city"] = "Rawalpindi",
            ["customer_address"] = "House 1, Street 2, Saddar",
            ["car_model"] = "Civic 2019",
            ["page_url"] = "http://localhost:8777/",
            ["utm_source"] = "qa",
            ["website"] = "",
            ["hp_website"] = "",
        };
    }

    /// <summary>Posts like the storefront does: JSON body with Content-Type text/plain (no CORS preflight).</summary>
    public static Task<HttpResponseMessage> PostOrderAsync(HttpClient client, object body) =>
        client.PostAsync("/api/v1/orders",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "text/plain"));

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>());
}
