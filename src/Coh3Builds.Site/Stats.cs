namespace Coh3Builds.Site;

/// <summary>One UTC day of the site: alarm starts and build page views, each counted once per visitor, build and day.</summary>
public sealed record StatsDay(string Day, int Uses, int Views);

/// <summary>What one build counted in the period; <paramref name="Title"/> is null for a build deleted since.</summary>
public sealed record StatsBuild(string Id, string? Title, int Uses, int Views);

public sealed record StatsReport(string From, string To, int Uses, int Views, IReadOnlyList<StatsDay> Days, IReadOnlyList<StatsBuild> Builds);

/// <summary>
/// The admins' statistics page (#/stats, pedido do dono, 25/12/2026): starts and views per day, from the daily counts the
/// stores keep since then (<see cref="IBuildStore.DailyCounts"/>). Nothing about who: only counts.
/// </summary>
public static class SiteStats
{
    public const int DefaultDays = 30, MaxDays = 365;

    /// <summary>The last <paramref name="days"/> UTC days up to today (clamped to 1..<see cref="MaxDays"/>), every day
    /// listed (zeros included), and the builds by starts, then views.</summary>
    public static StatsReport Report(IBuildStore store, int days, DateTimeOffset now)
    {
        days = Math.Clamp(days, 1, MaxDays);
        var first = now.AddDays(1 - days);
        var counts = store.DailyCounts(BuildStore.UseDay(first), BuildStore.UseDay(now));
        var byDay = counts.ToLookup(c => c.Day);
        var perDay = Enumerable.Range(0, days).Select(i => BuildStore.UseDay(first.AddDays(i)))
            .Select(day => new StatsDay(day, byDay[day].Sum(c => c.Uses), byDay[day].Sum(c => c.Views))).ToList();
        var builds = counts.GroupBy(c => c.BuildId)
            .Select(g => new StatsBuild(g.Key, store.Get(g.Key)?.Title, g.Sum(c => c.Uses), g.Sum(c => c.Views)))
            .OrderByDescending(b => b.Uses).ThenByDescending(b => b.Views).ThenBy(b => b.Id, StringComparer.Ordinal).ToList();
        return new StatsReport(perDay[0].Day, perDay[^1].Day, perDay.Sum(d => d.Uses), perDay.Sum(d => d.Views), perDay, builds);
    }
}
