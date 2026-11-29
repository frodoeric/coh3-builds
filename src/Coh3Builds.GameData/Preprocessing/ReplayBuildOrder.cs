using Coh3Builds.GameData.BlueprintLookup;
using Coh3Builds.GameData.Replay;

namespace Coh3Builds.GameData.Preprocessing;

/// <param name="IsUnitProduction">
/// True for BuildSquad and for abilities that call a unit in (battlegroup call-ins).
/// </param>
public sealed record BuildOrderStep(
    double ApproxTickSeconds,
    string Kind,
    string UnitOrBuildingName,
    long Pbgid,
    bool IsUnitProduction = false);

/// <summary>One player of a replay with their named build order, in time order.</summary>
/// <param name="Team">The team as the replay writes it ("First", "Second").</param>
public sealed record PlayerBuildOrder(
    string Name,
    bool Human,
    string Team,
    string Faction,
    IReadOnlyList<BuildOrderStep> BuildOrder);

/// <param name="Mode">Team sizes, "1v1", "2v2" or "2v1" (see <see cref="ReplayBuildOrder.GameMode"/>).</param>
/// <param name="Players">Every player (AI included), in the replay's order.</param>
public sealed record MatchBuildOrders(
    string MapSlug,
    string Mode,
    double DurationSeconds,
    IReadOnlyList<PlayerBuildOrder> Players);

/// <summary>
/// Deterministic pass over a parsed replay: strips camera/bookkeeping noise and resolves pbgids into a named
/// build order per player, leaving out units and upgrades cancelled in the queue and base-building orders that
/// were cancelled and placed again. What the site's "import a build from a replay" reads. See CLAUDE.md
/// "Parser de replay".
/// </summary>
public static class ReplayBuildOrder
{
    /// <summary>
    /// CoH3's simulation tick rate. Assumed from the historical CoH engine convention
    /// (8 ticks/sec, same as CoH2) — not independently confirmed against an official
    /// source for CoH3. If build-order timings look systematically off once validated
    /// against real match VODs, revisit this constant first.
    /// </summary>
    public const double TicksPerSecond = 8.0;

    /// <summary>
    /// A battlegroup unlock shares its screen name with what it unlocks (both are "Kriegsmariner Squad"), so the
    /// distinction lives in the name itself.
    /// </summary>
    public const string UnlockPrefix = "Battlegroup unlock: ";

    private static readonly HashSet<string> NoiseActionTypes = ["DCMD_CameraTrack", "DCMD_COUNT"];

    /// <summary>The game mode from the size of each team: "1v1", "2v2", or "2v1" for an uneven match (bigger team first). Counts AI slots.</summary>
    public static string GameMode(ReplayData replay) =>
        string.Join("v", replay.Players.GroupBy(p => p.Team).Select(g => g.Count()).OrderByDescending(n => n));

    /// <summary>Every player's build order, plus the map, mode and length of the match.</summary>
    public static async Task<MatchBuildOrders> ReadAsync(
        ReplayData replay, IBlueprintNameResolver resolver, CancellationToken cancellationToken = default)
    {
        var players = new List<PlayerBuildOrder>();
        foreach (var player in replay.Players)
        {
            var buildOrder = await ForPlayerAsync(replay, player, resolver, cancellationToken);
            players.Add(new PlayerBuildOrder(player.Name, player.Human, player.Team, player.Faction, buildOrder));
        }
        return new MatchBuildOrders(replay.Map.Slug, GameMode(replay), replay.LengthTicks / TicksPerSecond, players);
    }

    /// <summary>One player's named build order, in time order.</summary>
    public static async Task<IReadOnlyList<BuildOrderStep>> ForPlayerAsync(
        ReplayData replay, ReplayPlayer player, IBlueprintNameResolver resolver, CancellationToken cancellationToken = default)
    {
        var filtered = player.Commands
            .Where(c => !IsNoise(c))
            .OrderBy(c => c.Tick)
            .ToList();

        var buildOrder = new List<BuildOrderStep>();
        // Units and upgrades queued and then cancelled never came: leave them out of the build order.
        var cancelled = CancelledQueueItems(filtered);
        foreach (var command in filtered.Where((c, i) => c.Pbgid is not null && !cancelled.Contains(i)))
        {
            var lookup = await resolver.ResolveAsync(replay.BuildNumber.ToString(), command.Pbgid!.Value, cancellationToken);
            var name = lookup.Name ?? $"pbgid:{command.Pbgid.Value}";
            if (command.Kind == "SelectBattlegroupAbility")
                name = $"{UnlockPrefix}{name}";
            var isUnitProduction = command.Kind == "BuildSquad" || lookup.CallsInUnit;
            buildOrder.Add(new BuildOrderStep(command.Tick / TicksPerSecond, command.Kind, name, command.Pbgid.Value, isUnitProduction));
        }

        return DropCancelledConstructions(buildOrder,
            filtered.Where(c => c.Kind == "CancelConstruction").Select(c => c.Tick / TicksPerSecond).ToList());
    }

    /// <summary>
    /// Positions (in <paramref name="commands"/>) of the queued items a CancelProduction removed. Its
    /// queue_index counts, from 1, every BuildSquad and BuildGlobalUpgrade queued at that building
    /// (source_identifier) since the match began — not the item's place in the live queue. Checked on
    /// 149 real cancels: all resolve to an item queued at most 60 s earlier (146 the latest one, 3 the
    /// one before). A cancel that points past what was queued is ignored.
    /// </summary>
    internal static HashSet<int> CancelledQueueItems(IReadOnlyList<ReplayCommand> commands)
    {
        var queued = new Dictionary<long, List<int>>();
        var cancelled = new HashSet<int>();
        for (var i = 0; i < commands.Count; i++)
        {
            var command = commands[i];
            if (command.SourceIdentifier is not { } source)
                continue;
            if (command.Kind is "BuildSquad" or "BuildGlobalUpgrade")
            {
                if (!queued.TryGetValue(source, out var items))
                    queued[source] = items = [];
                items.Add(i);
            }
            else if (command.Kind == "CancelProduction" && command.QueueIndex is { } queueIndex
                && queued.TryGetValue(source, out var atSource) && queueIndex >= 1 && queueIndex <= atSource.Count)
            {
                cancelled.Add(atSource[(int)queueIndex - 1]);
            }
        }
        return cancelled;
    }

    /// <summary>How soon a building must be ordered again for the earlier order to count as cancelled.</summary>
    internal const double ReorderWindowSeconds = 60;

    /// <summary>
    /// Drops a base-building order that was cancelled and placed again: an order of X, a
    /// CancelConstruction, then another order of X within <see cref="ReorderWindowSeconds"/>. Seen in
    /// real replays (Section Command Post ordered at 0:10, cancelled at 0:26, placed at 0:30), where
    /// keeping the first order put the build's and the alarm's time too early. The cancel command
    /// names no building, so only this order–cancel–order pattern is trusted.
    /// </summary>
    internal static List<BuildOrderStep> DropCancelledConstructions(List<BuildOrderStep> buildOrder, IReadOnlyList<double> cancelSeconds)
    {
        if (cancelSeconds.Count == 0)
            return buildOrder;
        static bool IsBuilding(BuildOrderStep s) => !s.IsUnitProduction
            && (s.UnitOrBuildingName.StartsWith("Construct ", StringComparison.Ordinal) || s.UnitOrBuildingName.EndsWith(" Bunker", StringComparison.Ordinal));
        return buildOrder.Where((step, i) => !IsBuilding(step) || !buildOrder.Skip(i + 1).Any(next =>
                next.UnitOrBuildingName == step.UnitOrBuildingName
                && next.ApproxTickSeconds - step.ApproxTickSeconds <= ReorderWindowSeconds
                && cancelSeconds.Any(t => t >= step.ApproxTickSeconds && t <= next.ApproxTickSeconds)))
            .ToList();
    }

    private static bool IsNoise(ReplayCommand command) =>
        command.Kind == "Unknown" && command.ActionType is { } actionType && NoiseActionTypes.Contains(actionType);
}
