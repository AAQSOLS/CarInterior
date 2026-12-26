using CarInterior.Infrastructure.Applications;
using CarInterior.Infrastructure.Catalog;
using CarInterior.Infrastructure.Events;
using CarInterior.Infrastructure.Notifications;
using CarInterior.Infrastructure.Orders;
using CarInterior.Infrastructure.Persistence;
using CarInterior.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CarInterior.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCarInteriorInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));

        services.AddScoped<CatalogImportService>();
        services.AddScoped<CatalogVerifier>();
        services.AddScoped<OrderService>();
        services.AddSingleton(TimeProvider.System);

        services.Configure<NotificationOptions>(configuration.GetSection(NotificationOptions.Section));
        services.AddHttpClient<IWhatsAppSender, WhatsAppCloudSender>(c => c.Timeout = TimeSpan.FromSeconds(10));
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<NotificationProcessor>();
        services.AddSingleton<WorkerStatus>();

        services.Configure<EventOptions>(configuration.GetSection(EventOptions.Section));
        services.AddSingleton<EventCounter>();
        services.Configure<ApplicationOptions>(configuration.GetSection(ApplicationOptions.Section));
        services.AddScoped<SellerApplicationService>();
        services.AddScoped<StockService>();
        services.AddScoped<RateListService>();

        return services;
    }
}