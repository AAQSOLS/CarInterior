using CarInterior.Api.Endpoints;
using CarInterior.Api.Web;
using CarInterior.Infrastructure;
using CarInterior.Infrastructure.Catalog;
using CarInterior.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Serilog;

Directory.SetCurrentDirectory(AppContext.BaseDirectory);

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    if (args.Contains("import-catalog", StringComparer.OrdinalIgnoreCase))
    {
        await RunCatalogImportAsync(args);
        return;
    }

    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseWindowsService();
    builder.Host.UseSerilog((ctx, services, configuration) =>
    {
        var logDir = ctx.Configuration["CarInterior:LogDirectory"];
        if (string.IsNullOrWhiteSpace(logDir))
        {
            logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "CarInterior",
                "logs");
        }
        else
        {
            logDir = Environment.ExpandEnvironmentVariables(logDir);
        }

        Directory.CreateDirectory(logDir);
        var logPath = Path.Combine(logDir, "carinterior-.log");

        configuration.ReadFrom.Configuration(ctx.Configuration)
            .Enrich.FromLogContext()
            .WriteTo.File(logPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14);
    });

    builder.Services.AddCarInteriorInfrastructure(builder.Configuration);
    builder.AddCarInteriorWeb();
    builder.Services.AddHostedService<CarInterior.Infrastructure.Notifications.NotificationWorker>();
    builder.Services.AddHostedService<CarInterior.Infrastructure.Events.EventFlushWorker>();
    builder.Services.AddHealthChecks()
        .AddNpgSql(builder.Configuration.GetConnectionString("Default")!);

    var app = builder.Build();

    app.UseCarInteriorWeb();
    app.UseSerilogRequestLogging();

    app.MapHealthChecks("/health", new HealthCheckOptions
    {
        Predicate = _ => true,
    });

    app.MapGet("/api/v1/health", async (AppDbContext db, CancellationToken ct) =>
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
            return Results.Ok(new { status = "ok" });
        }
        catch
        {
            return Results.StatusCode(503);
        }
    });

    app.MapOrderEndpoints();
    app.MapPublicEndpoints();

    if (app.Environment.IsDevelopment())
        app.MapGet("/", () => Results.Redirect("/api/v1/health"));

    await app.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static async Task RunCatalogImportAsync(string[] args)
{
    var envName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
    var config = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true)
        .AddJsonFile($"appsettings.{envName}.json", optional: true)
        .AddEnvironmentVariables()
        .Build();

    var services = new ServiceCollection();
    services.AddCarInteriorInfrastructure(config);
    await using var provider = services.BuildServiceProvider();

    await using var scope = provider.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();

    var import = scope.ServiceProvider.GetRequiredService<CatalogImportService>();
    var verify = scope.ServiceProvider.GetRequiredService<CatalogVerifier>();

    var result = await import.ImportFromDefaultPathsAsync();
    var check = await verify.VerifyAgainstProductsJsonAsync();

    Console.WriteLine($"Imported {result.SellersUpserted} sellers, {result.ProductsUpserted} products.");
    if (result.ProductsDeactivated > 0)
        Console.WriteLine($"Deactivated {result.ProductsDeactivated} product(s) no longer in products.json.");
    if (!check.Ok)
    {
        foreach (var sku in check.MissingInDb)
            Console.Error.WriteLine($"Missing in DB: {sku}");
        foreach (var sku in check.ExtraInDb)
            Console.Error.WriteLine($"Extra in DB: {sku}");
        foreach (var m in check.Mismatches)
            Console.Error.WriteLine($"{m.Sku} {m.Field}: expected {m.Expected} actual {m.Actual}");
        Environment.ExitCode = 1;
        return;
    }

    Console.WriteLine("Catalog matches products.json.");
    if (args.Any(a => string.Equals(a, "--verify-only", StringComparison.OrdinalIgnoreCase)))
        return;
}