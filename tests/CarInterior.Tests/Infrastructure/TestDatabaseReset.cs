using CarInterior.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CarInterior.Tests.Infrastructure;

public static class TestDatabaseReset
{
    /// <summary>
    /// BE-011: wipes and re-migrates ONLY when all three hold: the database name ends with "_test", the host is this machine
    /// (localhost / 127.0.0.1 / ::1), and CARINTERIOR_ALLOW_DB_RESET=1 (set by scripts/verify-backend.ps1).
    /// </summary>
    public static bool IsResetAllowed(string connectionString)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        var host = (b.Host ?? "").Trim().ToLowerInvariant();
        return !string.IsNullOrWhiteSpace(b.Database)
            && b.Database.EndsWith("_test", StringComparison.OrdinalIgnoreCase)
            && host is "localhost" or "127.0.0.1" or "::1"
            && Environment.GetEnvironmentVariable("CARINTERIOR_ALLOW_DB_RESET") == "1";
    }

    public static async Task ResetIfDedicatedTestDatabaseAsync(string connectionString, CancellationToken ct = default)
    {
        if (!IsResetAllowed(connectionString)) return;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, b => b.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options;

        await using var db = new AppDbContext(options);
        await db.Database.ExecuteSqlRawAsync(
            """
            DROP SCHEMA IF EXISTS public CASCADE;
            CREATE SCHEMA public;
            GRANT ALL ON SCHEMA public TO public;
            """, ct);
        await db.Database.MigrateAsync(ct);
    }
}