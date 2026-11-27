using System.Text.Json;
using System.Text.RegularExpressions;
using CarInterior.Infrastructure.Orders;

namespace CarInterior.Tests.BeP2;

/// <summary>
/// S1, owner decision 5: delivery is charged per shop, Rs 250, and is free when that shop's items total Rs 3,000 or more.
/// These tests need no database (the API flow is in DeliveryFeeOrderTests).
/// </summary>
public class DeliveryFeeRuleTests
{
    static readonly OrderOptions Defaults = new();

    [Fact]
    public void Defaults_are_250_per_shop_and_free_from_3000()
    {
        Assert.Equal(250, Defaults.DeliveryFeePerSeller);
        Assert.Equal(3000, Defaults.FreeDeliveryFromPerSeller);
        Assert.Equal(3000, OrderService.FreeDeliveryThreshold(Defaults));
    }

    [Theory]
    [InlineData(650, 250)]
    [InlineData(2999, 250)] // just below
    [InlineData(3000, 0)]   // exactly at the threshold
    [InlineData(3001, 0)]   // above
    [InlineData(18000, 0)]
    public void One_shop_pays_250_below_3000_and_nothing_from_3000(int shopGoods, int expectedFee) =>
        Assert.Equal(expectedFee, OrderService.DeliveryFeeFor(shopGoods, Defaults));

    [Fact]
    public void Two_shops_4500_and_900_pay_250_in_total()
    {
        // The example in docs/seo/decisions.md: shop A Rs 4,500 (free) + shop B Rs 900 (Rs 250) = Rs 250 delivery.
        Assert.Equal(0, OrderService.DeliveryFeeFor(4500, Defaults));
        Assert.Equal(250, OrderService.DeliveryFeeFor(900, Defaults));
        Assert.Equal(250, new[] { 4500, 900 }.Sum(goods => OrderService.DeliveryFeeFor(goods, Defaults)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Threshold_of_0_or_less_means_delivery_is_never_free(int threshold)
    {
        var opt = new OrderOptions { FreeDeliveryFromPerSeller = threshold };
        Assert.Equal(250, OrderService.DeliveryFeeFor(3000, opt));
        Assert.Equal(250, OrderService.DeliveryFeeFor(1_000_000, opt));
        Assert.Equal(0, OrderService.FreeDeliveryThreshold(opt));
    }

    [Fact]
    public void Configured_fee_and_threshold_are_used()
    {
        var opt = new OrderOptions { DeliveryFeePerSeller = 300, FreeDeliveryFromPerSeller = 5000 };
        Assert.Equal(300, OrderService.DeliveryFeeFor(4999, opt));
        Assert.Equal(0, OrderService.DeliveryFeeFor(5000, opt));
        Assert.Equal(5000, OrderService.FreeDeliveryThreshold(opt));
    }

    [Fact]
    public void Price_changed_body_sends_the_threshold_next_to_the_fee()
    {
        var body = new PriceChangedResponse(false, OrderErrors.PriceChanged, new Dictionary<string, int> { ["CI-HL-001"] = 4500 },
            250, 3000, 4500);
        var json = JsonDocument.Parse(JsonSerializer.Serialize<object>(body)).RootElement;
        Assert.Equal(new[] { "ok", "error", "prices", "delivery_fee_per_seller", "free_delivery_from_per_seller", "total" },
            json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(250, json.GetProperty("delivery_fee_per_seller").GetInt32());
        Assert.Equal(3000, json.GetProperty("free_delivery_from_per_seller").GetInt32());
    }

    /// <summary>
    /// The storefront works out its own total with js/config.js and the API answers price_changed when it differs, so the
    /// repo's two copies of the rule must agree: js/config.js, the API appsettings.json and the production template.
    /// </summary>
    [Fact]
    public void Storefront_config_and_api_settings_use_the_same_fee_and_threshold()
    {
        var root = RepoRoot();
        var configJs = File.ReadAllText(Path.Combine(root, "js", "config.js"));
        var jsFee = JsNumber(configJs, "codDeliveryFee");
        var jsFrom = JsNumber(configJs, "freeDeliveryFromPerSeller");

        Assert.Equal(Defaults.DeliveryFeePerSeller, jsFee);
        Assert.Equal(Defaults.FreeDeliveryFromPerSeller, jsFrom);

        foreach (var settings in new[]
                 {
                     Path.Combine(root, "src", "CarInterior.Api", "appsettings.json"),
                     Path.Combine(root, "scripts", "deploy", "appsettings.Production.example.json"),
                 })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settings),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var orders = doc.RootElement.GetProperty("Orders");
            Assert.True(orders.GetProperty("DeliveryFeePerSeller").GetInt32() == jsFee, $"{settings}: DeliveryFeePerSeller differs from js/config.js codDeliveryFee");
            Assert.True(orders.GetProperty("FreeDeliveryFromPerSeller").GetInt32() == jsFrom, $"{settings}: FreeDeliveryFromPerSeller differs from js/config.js freeDeliveryFromPerSeller");
        }
    }

    static int JsNumber(string js, string key)
    {
        var m = Regex.Match(js, $@"\b{key}\s*:\s*(\d+)");
        Assert.True(m.Success, $"js/config.js has no numeric {key}");
        return int.Parse(m.Groups[1].Value);
    }

    static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CarInterior.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("CarInterior.slnx not found above " + AppContext.BaseDirectory);
    }
}
