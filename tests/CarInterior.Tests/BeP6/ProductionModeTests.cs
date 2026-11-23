using System.Net;
using CarInterior.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CarInterior.Tests.BeP6;

/// <summary>
/// BE-P6: behaviour outside Development (Secure cookies, HSTS, host filtering) as it runs behind Cloudflare Tunnel.
/// Regression for the dry-run finding: without forwarded-proto handling every panel request failed with 500.
/// </summary>
[Collection(DbCollection.Name)]
public class ProductionModeTests(PostgresFixture pg)
{
    sealed class RemoteIp(IPAddress ip) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) =>
            {
                ctx.Connection.RemoteIpAddress = ip;
                return n();
            });
            next(app);
        };
    }

    WebApplicationFactory<Program> App(IPAddress peer, params string[] trustedProxies) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        for (var i = 0; i < trustedProxies.Length; i++) b.UseSetting($"Network:TrustedProxies:{i}", trustedProxies[i]);
        b.UseEnvironment("Testing"); // non-Development: Secure-only cookies + HSTS; key persistence skipped for tests
        b.UseSetting("ConnectionStrings:Default", pg.ConnectionString);
        b.UseSetting("Notifications:WorkerEnabled", "false");
        b.UseSetting("AllowedHosts", "api.carinterior.pk;panel.carinterior.pk;localhost");
        b.UseSetting("CarInterior:LogDirectory", Path.Combine(Path.GetTempPath(), "carinterior-test-logs"));
        b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter>(new RemoteIp(peer)));
    });

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    static HttpRequestMessage Csrf(string? proto)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/csrf");
        if (proto != null) req.Headers.Add("X-Forwarded-Proto", proto);
        return req;
    }

    [SkippableFact]
    public async Task Https_forwarded_by_local_cloudflared_gets_secure_cookies_and_hsts()
    {
        Ready();
        await using var app = App(IPAddress.Loopback);
        var client = app.CreateClient();
        var res = await client.SendAsync(Csrf("https"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var cookie = res.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("ci_csrf="));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("max-age=31536000", res.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.False(res.Headers.Contains("Server"));
    }

    [SkippableFact]
    public async Task Forwarded_proto_from_a_non_local_peer_is_not_trusted()
    {
        Ready();
        await using var app = App(IPAddress.Parse("203.0.113.7"));
        var res = await app.CreateClient().SendAsync(Csrf("https"));
        Assert.NotEqual(HttpStatusCode.OK, res.StatusCode); // treated as plain HTTP → Secure-only antiforgery refuses
        Assert.DoesNotContain(res.Headers.TryGetValues("Set-Cookie", out var c) ? c : [], x => x.StartsWith("ci_csrf="));
    }

    // Docker: nginx in another container is the TCP peer; Kestrel on http://+:8080 reports it as ::ffff:172.18.0.5.
    static readonly IPAddress NginxContainer = IPAddress.Parse("172.18.0.5").MapToIPv6();

    [SkippableFact]
    public async Task Https_forwarded_by_nginx_on_a_trusted_docker_network_gets_secure_cookies()
    {
        Ready();
        await using var app = App(NginxContainer, "172.16.0.0/12");
        var res = await app.CreateClient().SendAsync(Csrf("https"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(res.Headers.GetValues("Set-Cookie"), c => c.StartsWith("ci_csrf=") && c.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [SkippableFact]
    public async Task Docker_network_is_not_trusted_unless_configured()
    {
        Ready();
        await using var app = App(NginxContainer);
        Assert.NotEqual(HttpStatusCode.OK, (await app.CreateClient().SendAsync(Csrf("https"))).StatusCode);
    }

    [SkippableFact]
    public async Task Unknown_host_headers_are_rejected()
    {
        Ready();
        await using var app = App(IPAddress.Loopback);
        var client = app.CreateClient();
        var evil = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health");
        evil.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(evil)).StatusCode);
        var good = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health");
        good.Headers.Host = "api.carinterior.pk";
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(good)).StatusCode);
    }
}
