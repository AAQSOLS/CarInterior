using CarInterior.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace CarInterior.Tests.BeP1;

public class HealthEndpointTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [SkippableFact]
    public async Task Health_returns_ok_when_database_up()
    {
        Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:Default", pg.ConnectionString);
            });

        var client = factory.CreateClient();
        var root = await client.GetAsync("/health");
        Assert.Equal(System.Net.HttpStatusCode.OK, root.StatusCode);

        var api = await client.GetAsync("/api/v1/health");
        Assert.Equal(System.Net.HttpStatusCode.OK, api.StatusCode);
    }
}