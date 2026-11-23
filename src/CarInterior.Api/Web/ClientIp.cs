using System.Net;

namespace CarInterior.Api.Web;

/// <summary>
/// The visitor's IP for rate limiting and Turnstile. Cloudflare puts the real visitor IP in <c>CF-Connecting-IP</c>; the
/// header is trusted ONLY when the TCP peer is a trusted proxy (<see cref="TrustedProxies"/>: loopback for cloudflared on
/// the same server, plus any configured Docker network for nginx), so nobody on the internet can spoof it.
/// </summary>
public static class ClientIp
{
    public static string Get(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        var trusted = ctx.RequestServices.GetService<TrustedProxies>();
        var isTrusted = trusted?.IsTrusted(remote) ?? (remote != null && IPAddress.IsLoopback(remote));
        if (isTrusted
            && ctx.Request.Headers.TryGetValue("CF-Connecting-IP", out var cf)
            && IPAddress.TryParse(cf.ToString(), out var visitor))
        {
            return visitor.ToString();
        }
        if (remote is { IsIPv4MappedToIPv6: true }) remote = remote.MapToIPv4();
        return remote?.ToString() ?? "unknown";
    }
}
