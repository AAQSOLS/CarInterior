using System.Net;
using CarInterior.Api.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace CarInterior.Tests.Web;

/// <summary>Docker deployment: CF-Connecting-IP is believed only from loopback or a configured proxy network.</summary>
public class TrustedProxyTests
{
    static HttpContext Request(string peer, string? cfIp, params string[] trusted)
    {
        var ctx = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(new TrustedProxies(trusted)).BuildServiceProvider(),
        };
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        if (cfIp != null) ctx.Request.Headers["CF-Connecting-IP"] = cfIp;
        return ctx;
    }

    [Fact]
    public void Visitor_ip_from_nginx_on_the_trusted_docker_network_is_used() =>
        Assert.Equal("198.51.100.20", ClientIp.Get(Request("::ffff:172.18.0.5", "198.51.100.20", "172.16.0.0/12")));

    [Fact]
    public void Visitor_ip_from_an_untrusted_peer_is_ignored() =>
        Assert.Equal("172.18.0.5", ClientIp.Get(Request("::ffff:172.18.0.5", "198.51.100.20")));

    [Fact]
    public void Loopback_is_always_trusted() =>
        Assert.Equal("198.51.100.20", ClientIp.Get(Request("127.0.0.1", "198.51.100.20")));

    [Fact]
    public void Internet_peer_cannot_spoof_its_ip_even_with_docker_networks_trusted() =>
        Assert.Equal("203.0.113.7", ClientIp.Get(Request("203.0.113.7", "198.51.100.20", "172.16.0.0/12")));

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("not-a-network")]
    public void Unsafe_or_invalid_networks_stop_the_app_at_startup(string cidr) =>
        Assert.Throws<InvalidOperationException>(() => new TrustedProxies([cidr]));
}
