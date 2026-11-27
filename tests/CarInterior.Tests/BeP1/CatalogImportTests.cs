using System.Text.Json;
using System.Text.Json.Nodes;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Catalog;
using CarInterior.Infrastructure.Persistence;
using CarInterior.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CarInterior.Tests.BeP1;

[Collection(DbCollection.Name)]
public class CatalogImportTests(PostgresFixture pg)
{
    [SkippableFact]
    public async Task Import_matches_products_json_exactly()
    {
        Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

        await using var provider = BuildProvider(pg.ConnectionString);
        await using var scope = provider.CreateAsyncScope();

        var import = scope.ServiceProvider.GetRequiredService<CatalogImportService>();
        var verify = scope.ServiceProvider.GetRequiredService<CatalogVerifier>();

        var expectedCount = CatalogImportService.LoadProductsFromRepo().Count;
        var importResult = await import.ImportFromDefaultPathsAsync();
        Assert.Equal(expectedCount, importResult.ProductsUpserted);

        var check = await verify.VerifyAgainstProductsJsonAsync();
        Assert.True(check.Ok, FormatVerifyErrors(check));
    }

    [SkippableFact]
    public async Task Migrations_create_core_tables()
    {
        Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

        await using var db = new AppDbContext(CreateOptions(pg.ConnectionString));
        Assert.True(await db.Database.CanConnectAsync());
        Assert.NotNull(db.Model.FindEntityType(typeof(CarInterior.Domain.Entities.Seller)));
        Assert.NotNull(db.Model.FindEntityType(typeof(CarInterior.Domain.Entities.Order)));
    }

    public const string OrphanTestSku = "CI-QA-ORPHAN-TEST";

    [SkippableFact]
    public async Task Import_deactivates_skus_removed_from_json()
    {
        Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

        await using var provider = BuildProvider(pg.ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<CatalogImportService>();
        var verify = scope.ServiceProvider.GetRequiredService<CatalogVerifier>();

        try
        {
            await import.ImportFromDefaultPathsAsync();
            db.Products.Add(new Product
            {
                Sku = OrphanTestSku,
                SellerId = "S001",
                Name = "orphan",
                Brand = "x",
                Category = "x",
                Socket = "",
                Tier = "",
                Price = 1,
                ImagesJson = "[]",
                SpecsJson = "[]",
                Cars = "",
                Active = true,
            });
            await db.SaveChangesAsync();

            var second = await import.ImportFromDefaultPathsAsync();
            Assert.Equal(1, second.ProductsDeactivated);

            var orphan = await db.Products.AsNoTracking().SingleAsync(p => p.Sku == OrphanTestSku);
            Assert.False(orphan.Active);

            var check = await verify.VerifyAgainstProductsJsonAsync();
            Assert.True(check.Ok, FormatVerifyErrors(check));
            Assert.Contains(OrphanTestSku, check.DeactivatedNotInJson);
        }
        finally
        {
            var rows = await db.Products.Where(p => p.Sku == OrphanTestSku).ToListAsync();
            if (rows.Count > 0)
            {
                db.Products.RemoveRange(rows);
                await db.SaveChangesAsync();
            }
        }
    }

    [SkippableFact]
    public async Task Import_makes_status_inactive_products_unorderable()
    {
        Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

        await using var provider = BuildProvider(pg.ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<CatalogImportService>();

        // The repo's products.json with its first product retired the way the site build reads it.
        var products = JsonNode.Parse(File.ReadAllText(CatalogPathResolver.ResolveRepoDataFile("products.json")))!.AsArray();
        var sku = products[0]!["sku"]!.GetValue<string>();
        products[0]!["status"] = "inactive";
        var retiredJson = Path.Combine(Path.GetTempPath(), $"ci-products-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(retiredJson, products.ToJsonString());
        try
        {
            await import.ImportAsync(CatalogPathResolver.ResolveRepoDataFile("sellers.json"), retiredJson);
            var row = await db.Products.AsNoTracking().SingleAsync(p => p.Sku == sku);
            Assert.False(row.Active);
        }
        finally
        {
            File.Delete(retiredJson);
            await import.ImportFromDefaultPathsAsync(); // back to the repo catalogue for the other tests
        }

        var restored = await db.Products.AsNoTracking().SingleAsync(p => p.Sku == sku);
        Assert.True(restored.Active);
    }

    [Theory]
    [InlineData("""{"sku":"X"}""", true)]
    [InlineData("""{"sku":"X","status":"active"}""", true)]
    [InlineData("""{"sku":"X","status":" Active "}""", true)]
    [InlineData("""{"sku":"X","status":"inactive"}""", false)]
    [InlineData("""{"sku":"X","status":"paused"}""", false)]
    [InlineData("""{"sku":"X","status":"active","active":false}""", false)]
    [InlineData("""{"sku":"X","status":"inactive","active":true}""", false)]
    public void Product_status_decides_whether_it_can_be_ordered(string json, bool orderable)
    {
        var dto = JsonSerializer.Deserialize<ProductJsonDto>(json)!;
        Assert.Equal(orderable, dto.IsActive);
    }

    [Fact]
    public void Products_json_loads_and_resolves_from_repo_root()
    {
        var products = CatalogImportService.LoadProductsFromRepo();
        Assert.NotEmpty(products);
        Assert.All(products, p => Assert.False(string.IsNullOrWhiteSpace(p.Sku)));
        Assert.All(products, p => Assert.False(string.IsNullOrWhiteSpace(p.SellerId)));
    }

    static string FormatVerifyErrors(CatalogVerifyResult check)
    {
        if (check.Ok) return "";
        var parts = check.MissingInDb.Select(s => "missing:" + s)
            .Concat(check.ExtraInDb.Select(s => "extra:" + s))
            .Concat(check.Mismatches.Select(m => $"{m.Sku}.{m.Field} exp={m.Expected} act={m.Actual}"));
        return string.Join("; ", parts);
    }

    static ServiceProvider BuildProvider(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o =>
            o.UseNpgsql(connectionString, b => b.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));
        services.AddScoped<CatalogImportService>();
        services.AddScoped<CatalogVerifier>();
        return services.BuildServiceProvider();
    }

    static DbContextOptions<AppDbContext> CreateOptions(string cs) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(cs, b => b.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options;
}