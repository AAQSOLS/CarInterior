namespace CarInterior.Domain.Entities;

public class EventDaily
{
    public DateOnly Date { get; set; }
    public string Sku { get; set; } = "";
    public string SellerId { get; set; } = "";
    public int Views { get; set; }
    public int AddToCart { get; set; }
    public int CheckoutStarted { get; set; }
    public int Orders { get; set; }
    public int WhatsappClicks { get; set; }
}