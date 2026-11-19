namespace CarInterior.Domain.Entities;

public class OrderItem
{
    public long Id { get; set; }
    public string SubOrderId { get; set; } = "";
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public int Qty { get; set; }
    public int UnitPrice { get; set; }
    public int LineTotal { get; set; }

    public SubOrder? SubOrder { get; set; }
    public Product? Product { get; set; }
}