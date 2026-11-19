using System.Text.Json;
using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarInterior.Infrastructure.Catalog;

public sealed class CatalogMismatch
{
    public string Sku { get; init; } = "";
    public string Field { get; init; } = "";
    public string Expected { get; init; } = "";
    public string Actual { get; init; } = "";
}

public sealed class CatalogVerifyResult
{
    public bool Ok => Mismatches.Count == 0 && MissingInDb.Count == 0 && ExtraInDb.Count == 0;
    public List<CatalogMismatch> Mismatches { get; init; } = [];
    public List<string> MissingInDb { get; init; } = [];
    /// <summary>Active SKUs still in DB but removed from products.json (should be none after import deactivates).</summary>
    public List<string> ExtraInDb { get; init; } = [];
    /// <summary>Inactive SKUs no longer in products.json (informational).</summary>
    public List<string> DeactivatedNotInJson { get; init; } = [];
}

public sealed class CatalogVerifier(AppDbContext db)
{
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<CatalogVerifyResult> VerifyAgainstProductsJsonAsync(CancellationToken ct = default)
    {
        var expected = CatalogImportService.LoadProductsFromRepo();
        var bySku = expected.ToDictionary(p => p.Sku, StringComparer.OrdinalIgnoreCase);

        var actualRows = await db.Products.AsNoTracking().ToListAsync(ct);
        var actualSkus = actualRows.Select(p => p.Sku).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expectedSkus = bySku.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var result = new CatalogVerifyResult
        {
            MissingInDb = expectedSkus.Except(actualSkus, StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList(),
            ExtraInDb = actualRows
                .Where(r => r.Active && !expectedSkus.Contains(r.Sku))
                .Select(r => r.Sku)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            DeactivatedNotInJson = actualRows
                .Where(r => !r.Active && !expectedSkus.Contains(r.Sku))
                .Select(r => r.Sku)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };

        foreach (var row in actualRows.Where(r => expectedSkus.Contains(r.Sku)))
        {
            var dto = bySku[row.Sku];

            void Cmp(string field, string exp, string act)
            {
                if (exp != act)
                    result.Mismatches.Add(new CatalogMismatch { Sku = row.Sku, Field = field, Expected = exp, Actual = act });
            }

            Cmp("seller_id", dto.SellerId, row.SellerId);
            Cmp("name", dto.Name, row.Name);
            Cmp("brand", dto.Brand, row.Brand);
            Cmp("category", dto.Category, row.Category);
            Cmp("socket", dto.Socket, row.Socket);
            Cmp("tier", dto.Tier, row.Tier);
            Cmp("price", dto.Price.ToString(), row.Price.ToString());
            Cmp("cars", dto.Cars, row.Cars);
            Cmp("active", (dto.Active ?? true).ToString(), row.Active.ToString());

            if (!StringArraysEqual(dto.Images ?? [], row.ImagesJson))
                result.Mismatches.Add(new CatalogMismatch
                {
                    Sku = row.Sku,
                    Field = "images",
                    Expected = string.Join(", ", dto.Images ?? []),
                    Actual = string.Join(", ", ParseStringArray(row.ImagesJson)),
                });

            if (!StringArraysEqual(dto.Specs ?? [], row.SpecsJson))
                result.Mismatches.Add(new CatalogMismatch
                {
                    Sku = row.Sku,
                    Field = "specs",
                    Expected = string.Join(", ", dto.Specs ?? []),
                    Actual = string.Join(", ", ParseStringArray(row.SpecsJson)),
                });
        }

        return result;
    }

    static string[] ParseStringArray(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    static bool StringArraysEqual(string[] expected, string dbJson)
    {
        var actual = ParseStringArray(dbJson);
        if (expected.Length != actual.Length)
            return false;
        for (var i = 0; i < expected.Length; i++)
        {
            if (!string.Equals(expected[i], actual[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}