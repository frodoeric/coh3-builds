using System.Net;

namespace Coh3Builds.Site;

/// <summary>
/// The site's own domain (coh3builds.com) is a Cloudflare Worker that forwards every request to the host (its code
/// lives with the private deploy configuration). The host then sees a Cloudflare address, so every visitor would share one
/// network for the limits. The Worker sends the visitor's address in <c>X-Client-IP</c>; it is believed only when
/// Cloudflare itself marks the request as coming from a Worker of this zone (<c>CF-Worker</c>, which a Worker cannot
/// set) and the connection comes from Cloudflare's published ranges (so nobody can send both headers straight to the host).
/// </summary>
public static class EdgeProxy
{
    // https://www.cloudflare.com/ips-v4/ and /ips-v6/ (read 29/11/2026; they change rarely).
    private static readonly IPNetwork[] CloudflareRanges =
    [
        .. new[]
        {
            "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18", "108.162.192.0/18",
            "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17", "162.158.0.0/15", "104.16.0.0/13",
            "104.24.0.0/14", "172.64.0.0/13", "131.0.72.0/22",
            "2400:cb00::/32", "2606:4700::/32", "2803:f800::/32", "2405:b500::/32", "2405:8100::/32", "2a06:98c0::/29", "2c0f:f248::/32",
        }.Select(IPNetwork.Parse),
    ];

    public static bool IsCloudflare(IPAddress? address)
    {
        if (address is null)
            return false;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return CloudflareRanges.Any(range => range.Contains(address));
    }

    /// <summary>The visitor's address the Worker sent, when the request really came through it; otherwise null.</summary>
    /// <param name="zone">The zone the Worker runs on (<c>Site:EdgeZone</c>); null turns this off.</param>
    public static IPAddress? ClientAddress(string? zone, IPAddress? connectedFrom, string? cfWorker, string? clientIp) =>
        zone is { Length: > 0 } && string.Equals(cfWorker, zone, StringComparison.OrdinalIgnoreCase) && IsCloudflare(connectedFrom)
            && IPAddress.TryParse(clientIp, out var visitor)
            ? visitor
            : null;
}
