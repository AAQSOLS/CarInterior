using System.Net;

namespace CarInterior.Api.Web;

/// <summary>
/// Which TCP peers may tell the API the visitor's protocol (<c>X-Forwarded-Proto</c>) and IP (<c>CF-Connecting-IP</c>).
/// Loopback is always trusted (cloudflared on the same server, the Windows-service setup). <c>Network:TrustedProxies</c>
/// adds networks in CIDR form, e.g. the Docker network the nginx container runs on. Only list networks the internet
/// cannot reach directly: a trusted peer can claim any visitor IP.
/// </summary>
public sealed class TrustedProxies
{
    public const string Section = "Network:TrustedProxies";

    public IReadOnlyList<IPNetwork> Networks { get; }

    public TrustedProxies(IEnumerable<string> cidrs)
    {
        var list = new List<IPNetwork>();
        foreach (var raw in cidrs)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!IPNetwork.TryParse(raw.Trim(), out var net))
                throw new InvalidOperationException($"{Section} has an invalid network '{raw}' (expected CIDR, e.g. 172.16.0.0/12)");
            if (net.PrefixLength == 0)
                throw new InvalidOperationException($"{Section} must not trust every address ('{raw}')");
            list.Add(net);
        }
        Networks = list;
    }

    public static TrustedProxies FromConfig(IConfiguration config) =>
        new(config.GetSection(Section).Get<string[]>() ?? []);

    public bool IsTrusted(IPAddress? ip)
    {
        if (ip == null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4(); // Kestrel on http://+:8080 reports IPv4 peers as ::ffff:a.b.c.d
        if (IPAddress.IsLoopback(ip)) return true;
        foreach (var net in Networks)
            if (net.Contains(ip)) return true;
        return false;
    }
}
