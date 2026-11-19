using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace CarInterior.Tests.Infrastructure;

public sealed class PostgresFixture : IAsyncLifetime
{
    PostgreSqlContainer? _container;
    public string ConnectionString { get; private set; } = "";
    public bool IsReady { get; private set; }
    public string? SkipReason { get; private set; }

    static bool RequireDb =>
        string.Equals(Environment.GetEnvironmentVariable("CARINTERIOR_REQUIRE_DB"), "1", StringComparison.Ordinal);

    public async Task InitializeAsync()
    {
        var fromEnv = Environment.GetEnvironmentVariable("CARINTERIOR_TEST_PG");
        if (RequireDb && string.IsNullOrWhiteSpace(fromEnv))
        {
            throw new InvalidOperationException(
                "CARINTERIOR_REQUIRE_DB=1 but CARINTERIOR_TEST_PG is not set. Point it at a PostgreSQL 17+ test database.");
        }

        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            ConnectionString = fromEnv;
            await TestDatabaseReset.ResetIfDedicatedTestDatabaseAsync(ConnectionString);
            await MigrateAsync();
            IsReady = true;
            return;
        }

        try
        {
            _container = new PostgreSqlBuilder("postgres:17-alpine")
                .Build();
            await _container.StartAsync();
            ConnectionString = _container.GetConnectionString();
            await MigrateAsync();
            IsReady = true;
        }
        catch (Exception ex)
        {
            SkipReason = "Needs Docker (postgres:17) or set CARINTERIOR_TEST_PG. " + ex.GetType().Name;
            IsReady = false;
            if (RequireDb)
                throw new InvalidOperationException(SkipReason, ex);
        }
    }

    async Task MigrateAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ConnectionString, b => b.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options;

        await using var db = new AppDbContext(options);
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_container != null)
            await _container.DisposeAsync();
    }
}