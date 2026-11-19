using System.Net;

namespace CarInterior.Api.Web;

/// <summary>
/// The visitor's IP for rate limiting. In production every request arrives through <c>cloudflared</c> running on the same
/// server (loopback), and Cloudflare puts the real visitor IP in <c>CF-Connecting-IP</c>. The header is trusted ONLY when the
/// TCP peer is loopback, so nobody on the internet can spoof it (the server has no open inbound ports, spec §1).
/// </summary>
public static class ClientIp
{
    public static string Get(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote != null && IPAddress.IsLoopback(remote)
            && ctx.Request.Headers.TryGetValue("CF-Connecting-IP", out var cf)
            && IPAddress.TryParse(cf.ToString(), out var visitor))
        {
            return visitor.ToString();
        }
        return remote?.ToString() ?? "unknown";
    }
}
