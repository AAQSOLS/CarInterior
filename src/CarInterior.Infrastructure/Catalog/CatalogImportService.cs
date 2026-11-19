using System.Text.Json;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarInterior.Infrastructure.Catalog;

public sealed class CatalogImportResult
{
    public int SellersUpserted { get; init; }
    public int ProductsUpserted { get; init; }
    public int ProductsDeactivated { get; init; }
}

public sealed class CatalogImportService(AppDbContext db)
{
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<CatalogImportResult> ImportFromDefaultPathsAsync(CancellationToken ct = default)
    {
        var sellersPath = CatalogPathResolver.ResolveRepoDataFile("sellers.json");
        var productsPath = CatalogPathResolver.ResolveRepoDataFile("products.json");
        return await ImportAsync(sellersPath, productsPath, ct);
    }

    public async Task<CatalogImportResult> ImportAsync(string sellersPath, string productsPath, CancellationToken ct = default)
    {
        await using var sellerStream = File.OpenRead(sellersPath);
        var sellerDtos = await JsonSerializer.DeserializeAsync<List<SellerJsonDto>>(sellerStream, JsonOptions, ct)
            ?? throw new InvalidOperationException("sellers.json is empty or invalid");

        await using var productStream = File.OpenRead(productsPath);
        var productDtos = await JsonSerializer.DeserializeAsync<List<ProductJsonDto>>(productStream, JsonOptions, ct)
            ?? throw new InvalidOperationException("products.json is empty or invalid");

        var now = DateTimeOffset.UtcNow;
        var sellerCount = 0;
        foreach (var dto in sellerDtos)
        {
            if (string.IsNullOrWhiteSpace(dto.SellerId))
                continue;

            var entity = await db.Sellers.FindAsync([dto.SellerId], ct);
            if (entity == null)
            {
                entity = new Seller { Id = dto.SellerId, CreatedAt = now };
                db.Sellers.Add(entity);
            }

            entity.Name = dto.Name;
            entity.Slug = dto.Slug;
            entity.City = dto.City;
            entity.Area = dto.Area;
            entity.Address = dto.Address;
            entity.Hours = dto.Hours;
            entity.FacebookUrl = dto.FacebookUrl;
            entity.PublicWhatsapp = dto.PublicWhatsapp;
            entity.ConsentOnFile = dto.ConsentOnFile;
            entity.Status = string.IsNullOrWhiteSpace(dto.Status) ? "active" : dto.Status;
            sellerCount++;
        }

        await db.SaveChangesAsync(ct);

        var productCount = 0;
        foreach (var dto in productDtos)
        {
            if (string.IsNullOrWhiteSpace(dto.Sku))
                continue;

            if (!await db.Sellers.AnyAsync(s => s.Id == dto.SellerId, ct))
                throw new InvalidOperationException($"Product {dto.Sku} references unknown seller {dto.SellerId}");

            var imagesJson = JsonSerializer.Serialize(dto.Images ?? []);
            var specsJson = JsonSerializer.Serialize(dto.Specs ?? []);
            var active = dto.Active ?? true;

            var entity = await db.Products.FindAsync([dto.Sku], ct);
            if (entity == null)
            {
                entity = new Product { Sku = dto.Sku };
                db.Products.Add(entity);
            }

            entity.SellerId = dto.SellerId;
            entity.Name = dto.Name;
            entity.Brand = dto.Brand;
            entity.Category = dto.Category;
            entity.Socket = dto.Socket;
            entity.Tier = dto.Tier;
            entity.Price = dto.Price;
            entity.ImagesJson = imagesJson;
            entity.SpecsJson = specsJson;
            entity.Cars = dto.Cars;
            entity.Active = active;
            productCount++;
        }

        await db.SaveChangesAsync(ct);

        var importedSkus = productDtos
            .Where(p => !string.IsNullOrWhiteSpace(p.Sku))
            .Select(p => p.Sku)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var skuList = importedSkus.ToList();
        var toDeactivate = await db.Products
            .Where(p => p.Active && !skuList.Contains(p.Sku))
            .ToListAsync(ct);
        foreach (var orphan in toDeactivate)
            orphan.Active = false;
        if (toDeactivate.Count > 0)
            await db.SaveChangesAsync(ct);

        return new CatalogImportResult
        {
            SellersUpserted = sellerCount,
            ProductsUpserted = productCount,
            ProductsDeactivated = toDeactivate.Count,
        };
    }

    public static IReadOnlyList<ProductJsonDto> LoadProductsFromRepo()
    {
        var path = CatalogPathResolver.ResolveRepoDataFile("products.json");
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<ProductJsonDto>>(json, JsonOptions)
            ?? throw new InvalidOperationException("products.json invalid");
    }
}