using CarInterior.Domain.Entities;
using CarInterior.Domain.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CarInterior.Infrastructure.Persistence;

public class AppDbContext : IdentityDbContext<ApplicationUser>
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Seller> Sellers => Set<Seller>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<SubOrder> SubOrders => Set<SubOrder>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OutboxNotification> OutboxNotifications => Set<OutboxNotification>();
    public DbSet<SellerApplication> SellerApplications => Set<SellerApplication>();
    public DbSet<EventDaily> EventDaily => Set<EventDaily>();
    public DbSet<Settlement> Settlements => Set<Settlement>();
    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();
    public DbSet<NotificationLog> NotificationLog => Set<NotificationLog>();
    // Stock counting: owner-only tables. Nothing public reads them (see StockService).
    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<StockPurchase> StockPurchases => Set<StockPurchase>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Seller>(e =>
        {
            e.ToTable("sellers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").HasMaxLength(16);
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(200);
            e.Property(x => x.City).HasColumnName("city").HasMaxLength(100);
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
            e.Property(x => x.CommissionPct).HasColumnName("commission_pct");
            e.Property(x => x.ConsentOnFile).HasColumnName("consent_on_file");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<Product>(e =>
        {
            e.ToTable("products");
            e.HasKey(x => x.Sku);
            e.Property(x => x.Sku).HasColumnName("sku").HasMaxLength(64);
            e.Property(x => x.SellerId).HasColumnName("seller_id").HasMaxLength(16);
            e.Property(x => x.Price).HasColumnName("price");
            e.Property(x => x.ImagesJson).HasColumnName("images").HasColumnType("jsonb");
            e.Property(x => x.SpecsJson).HasColumnName("specs").HasColumnType("jsonb");
            e.Property(x => x.Active).HasColumnName("active");
            e.HasOne(x => x.Seller).WithMany(s => s.Products).HasForeignKey(x => x.SellerId);
        });

        modelBuilder.Entity<Order>(e =>
        {
            e.ToTable("orders");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
            e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(64);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => new { x.CustomerPhone, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.PaymentMethod).HasColumnName("payment_method").HasMaxLength(16);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<SubOrder>(e =>
        {
            e.ToTable("sub_orders");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").HasMaxLength(96);
            e.Property(x => x.OrderId).HasColumnName("order_id").HasMaxLength(64);
            e.Property(x => x.SellerId).HasColumnName("seller_id").HasMaxLength(16);
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
            e.Property(x => x.DeliveredAt).HasColumnName("delivered_at");
            e.HasOne(x => x.Order).WithMany(o => o.SubOrders).HasForeignKey(x => x.OrderId);
            e.HasOne(x => x.Seller).WithMany(s => s.SubOrders).HasForeignKey(x => x.SellerId);
        });

        modelBuilder.Entity<OrderItem>(e =>
        {
            e.ToTable("order_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.SubOrderId).HasColumnName("sub_order_id").HasMaxLength(96);
            e.HasOne(x => x.SubOrder).WithMany(s => s.Items).HasForeignKey(x => x.SubOrderId);
            e.HasOne(x => x.Product).WithMany(p => p.OrderItems).HasForeignKey(x => x.Sku).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OutboxNotification>(e =>
        {
            e.ToTable("outbox_notifications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(32);
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
            e.Property(x => x.NextAttemptAt).HasColumnName("next_attempt_at");
            e.Property(x => x.ClaimedAt).HasColumnName("claimed_at");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.Property(x => x.Payload).HasColumnName("payload").HasMaxLength(2000);
            e.Property(x => x.SentVia).HasColumnName("sent_via").HasMaxLength(8);
            e.Property(x => x.SentAt).HasColumnName("sent_at");
            e.Property(x => x.AttentionAlertedAt).HasColumnName("attention_alerted_at");
        });

        modelBuilder.Entity<NotificationLog>(e =>
        {
            e.ToTable("notification_log");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(32);
            e.Property(x => x.Via).HasColumnName("via").HasMaxLength(8);
            e.Property(x => x.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(128);
            e.Property(x => x.SentAt).HasColumnName("sent_at");
            e.HasIndex(x => x.DedupeKey).IsUnique();
            e.HasIndex(x => new { x.Via, x.SentAt });
        });

        modelBuilder.Entity<SellerApplication>(e =>
        {
            e.ToTable("seller_applications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.DecidedAt).HasColumnName("decided_at");
        });

        modelBuilder.Entity<EventDaily>(e =>
        {
            e.ToTable("event_daily");
            e.HasKey(x => new { x.Date, x.Sku });
            e.Property(x => x.Date).HasColumnName("date");
            e.Property(x => x.Sku).HasColumnName("sku").HasMaxLength(64);
            e.Property(x => x.SellerId).HasColumnName("seller_id").HasMaxLength(16);
        });

        modelBuilder.Entity<Settlement>(e =>
        {
            e.ToTable("settlements");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.WeekStart).HasColumnName("week_start");
        });

        modelBuilder.Entity<AuditLogEntry>(e =>
        {
            e.ToTable("audit_log");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.At).HasColumnName("at");
        });

        modelBuilder.Entity<StockItem>(e =>
        {
            e.ToTable("stock_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Code).HasColumnName("code").HasMaxLength(40);
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(120);
            e.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(16);
            e.Property(x => x.ProductSku).HasColumnName("product_sku").HasMaxLength(64);
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(200);
            e.Property(x => x.Active).HasColumnName("active");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.SalePrice).HasColumnName("sale_price");
            e.Property(x => x.OnRateList).HasColumnName("on_rate_list");
            e.Property(x => x.PriceUpdatedAt).HasColumnName("price_updated_at");
            e.HasIndex(x => x.Code).IsUnique();
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductSku).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<StockPurchase>(e =>
        {
            e.ToTable("stock_purchases");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Supplier).HasColumnName("supplier").HasMaxLength(120);
            e.Property(x => x.InvoiceDate).HasColumnName("invoice_date");
            e.Property(x => x.Paid).HasColumnName("paid");
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(64);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<StockMovement>(e =>
        {
            e.ToTable("stock_movements");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.StockItemId).HasColumnName("stock_item_id");
            e.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(16);
            e.Property(x => x.Qty).HasColumnName("qty");
            e.Property(x => x.UnitCost).HasColumnName("unit_cost");
            e.Property(x => x.UnitPrice).HasColumnName("unit_price");
            e.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(16);
            e.Property(x => x.PurchaseId).HasColumnName("purchase_id");
            e.Property(x => x.ReversesId).HasColumnName("reverses_id");
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(200);
            e.Property(x => x.Who).HasColumnName("who").HasMaxLength(64);
            e.Property(x => x.At).HasColumnName("at");
            e.HasIndex(x => new { x.StockItemId, x.At });
            // A movement can be undone only once (NULLs do not collide in a PostgreSQL unique index).
            e.HasIndex(x => x.ReversesId).IsUnique();
            e.HasOne(x => x.Item).WithMany(i => i.Movements).HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Purchase).WithMany(p => p.Lines).HasForeignKey(x => x.PurchaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<StockMovement>().WithMany().HasForeignKey(x => x.ReversesId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}