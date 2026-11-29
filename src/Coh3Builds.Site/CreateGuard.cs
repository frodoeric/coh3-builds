using System.Net;
using System.Net.Sockets;

namespace Coh3Builds.Site;

/// <summary>What <see cref="IBuildStore.CountCreated"/> returns: visitor builds in all, since a moment, and from one network since then.</summary>
public sealed record CreatedCounts(int Total, int Since, int FromNetworkSince);

/// <summary>
/// How much the site takes in new builds, so a script cannot fill the database. Counted from the stored builds, so a
/// restart or a deploy does not reset them (the per-hour limit in Program.cs is in memory and only slows a burst).
/// </summary>
/// <param name="PerNetworkPerDay">New builds one network (<see cref="Networks.Of"/>) publishes in 24 hours.</param>
/// <param name="PerDay">New builds the whole site takes in 24 hours, from every network together (many addresses at once).</param>
/// <param name="MaxBuilds">Visitor builds the site keeps in all; past that, no new ones (editing still works).</param>
public sealed record CreateLimits(int PerNetworkPerDay = 20, int PerDay = 300, int MaxBuilds = 5000);

public enum CreateVerdict { Allowed, NetworkDailyLimit, SiteDailyLimit, SiteFull }

/// <summary>
/// Publishes a visitor's build only within <see cref="CreateLimits"/>. Checking and saving happen one at a time (the
/// site runs as one instance), so builds sent at the same moment cannot all pass a count taken before any was saved.
/// </summary>
public sealed class CreateGuard(IBuildStore store, CreateLimits limits)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CreateLimits Limits => limits;

    public async Task<(CreateVerdict Verdict, Build? Build, string? EditToken)> TryCreateAsync(
        BuildInput input, string network, DateTimeOffset now, CancellationToken cancellationToken, BuildOwner? owner = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var counts = store.CountCreated(network, now.AddDays(-1));
            var verdict = counts.Total >= limits.MaxBuilds ? CreateVerdict.SiteFull
                : counts.Since >= limits.PerDay ? CreateVerdict.SiteDailyLimit
                : counts.FromNetworkSince >= limits.PerNetworkPerDay ? CreateVerdict.NetworkDailyLimit
                : CreateVerdict.Allowed;
            if (verdict != CreateVerdict.Allowed)
                return (verdict, null, null);
            var (build, token) = store.Create(input, now, network, owner);
            return (CreateVerdict.Allowed, build, token);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Who a request comes from, for limits: the address, or for IPv6 its /64 (one home or phone gets a whole /64).</summary>
public static class Networks
{
    public static string Of(IPAddress? address)
    {
        if (address is null)
            return "unknown";
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
