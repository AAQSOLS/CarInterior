namespace CarInterior.Infrastructure.Orders;

/// <summary>Bound from the "Orders" section of appsettings. Every cap lives here, not in code (spec §7).</summary>
public sealed class OrderOptions
{
    public const string Section = "Orders";

    /// <summary>COD courier fee per seller sub-order (each shop ships separately). Must match js/config.js codDeliveryFee.</summary>
    public int DeliveryFeePerSeller { get; set; } = 250;
    /// <summary>
    /// A seller's sub-order ships free (fee 0) when that seller's items total at least this many rupees; 0 or less means
    /// delivery is never free. Must match js/config.js freeDeliveryFromPerSeller, or every such order gets price_changed.
    /// </summary>
    public int FreeDeliveryFromPerSeller { get; set; } = 3000;
    public int MaxCartLines { get; set; } = 30;
    public int MaxLineQty { get; set; } = 20;
    public int PerPhoneMax { get; set; } = 3;
    public int PerPhoneWindowMinutes { get; set; } = 10;
    public int GlobalPerHour { get; set; } = 60;
    /// <summary>Largest request body accepted by POST /orders, in bytes.</summary>
    public int MaxBodyBytes { get; set; } = 32 * 1024;
}
