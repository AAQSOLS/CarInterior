using CarInterior.Api.Auth;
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

    if (args.Contains("migrate", StringComparer.OrdinalIgnoreCase))
    {
        // Deploy step: apply EF migrations with the app's own (non-superuser) connection, then exit.
        await RunMigrateAsync();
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
    builder.AddCarInteriorAuth();
    builder.Services.AddHostedService<CarInterior.Infrastructure.Notifications.NotificationWorker>();
    builder.Services.AddHostedService<CarInterior.Infrastructure.Events.EventFlushWorker>();
    builder.Services.AddHealthChecks()
        .AddNpgSql(builder.Configuration.GetConnectionString("Default")!);

    var app = builder.Build();

    var reset2fa = Array.FindIndex(args, a => string.Equals(a, "reset-2fa", StringComparison.OrdinalIgnoreCase));
    if (reset2fa >= 0)
    {
        await ResetTwoFactorAsync(app, reset2fa + 1 < args.Length ? args[reset2fa + 1] : "");
        return;
    }

    var createOwner = Array.FindIndex(args, a => string.Equals(a, "create-owner", StringComparison.OrdinalIgnoreCase));
    if (createOwner >= 0)
    {
        await CreateOwnerAsync(app, createOwner + 1 < args.Length ? args[createOwner + 1] : "");
        return;
    }

    await AuthSetup.EnsureRolesAsync(app.Services);

    app.UseCarInteriorWeb();
    app.UseSerilogRequestLogging();
    app.UsePanelStaticFiles();
    app.UseAuthentication();
    app.UseAuthorization();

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
    app.MapRateListEndpoints();
    app.MapAuthEndpoints();
    app.MapPanelEndpoints();
    // "/" is mapped by MapRateListEndpoints: the rate list on the customers' host, the panel everywhere else.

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
    var envName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production"; // same default as the service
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
// Owner bootstrap: `CarInterior.Api.exe create-owner owner@example.com` prints a one-time link to set the password.
// No password ever goes on the command line or into logs. The owner then must enrol 2FA before owner screens open.
static async Task CreateOwnerAsync(WebApplication app, string email)
{
    if (!email.Contains('@'))
    {
        Console.Error.WriteLine("Usage: CarInterior.Api create-owner <email>");
        Environment.ExitCode = 2;
        return;
    }
    await using (var migrateScope = app.Services.CreateAsyncScope())
        await migrateScope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    await AuthSetup.EnsureRolesAsync(app.Services);

    await using var scope = app.Services.CreateAsyncScope();
    var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<CarInterior.Domain.Identity.ApplicationUser>>();
    var opt = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AuthOptions>>().Value;
    var user = await users.FindByEmailAsync(email);
    if (user == null)
    {
        user = new CarInterior.Domain.Identity.ApplicationUser { UserName = email, Email = email, LockoutEnabled = true };
        var created = await users.CreateAsync(user);
        if (!created.Succeeded)
        {
            Console.Error.WriteLine(string.Join("; ", created.Errors.Select(e => e.Description)));
            Environment.ExitCode = 1;
            return;
        }
    }
    if (!await users.IsInRoleAsync(user, Roles.Owner)) await users.AddToRoleAsync(user, Roles.Owner);
    Console.WriteLine($"Owner account ready. Open this link within {opt.InviteDays} day(s) to set the password, then set up 2FA:");
    Console.WriteLine(await AuthEndpoints.InviteLinkAsync(users, user, opt));
}

static async Task RunMigrateAsync()
{
    var envName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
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
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
    await db.Database.MigrateAsync();
    Console.WriteLine(pending.Count == 0 ? "Database is up to date." : $"Applied {pending.Count} migration(s): {string.Join(", ", pending)}");
}

// Lost authenticator AND recovery codes: an administrator on the server turns 2FA off for that user and ends their sessions.
// The owner must enrol 2FA again before any owner screen opens (the Owner policy requires it).
static async Task ResetTwoFactorAsync(WebApplication app, string email)
{
    await using var scope = app.Services.CreateAsyncScope();
    var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<CarInterior.Domain.Identity.ApplicationUser>>();
    var user = email.Contains('@') ? await users.FindByEmailAsync(email) : null;
    if (user == null)
    {
        Console.Error.WriteLine("Usage: CarInterior.Api reset-2fa <email of an existing user>");
        Environment.ExitCode = 2;
        return;
    }
    await users.SetTwoFactorEnabledAsync(user, false);
    await users.ResetAuthenticatorKeyAsync(user);
    await users.UpdateSecurityStampAsync(user);
    Console.WriteLine("2FA reset. Sign in with the password, then scan the new QR code.");
}
