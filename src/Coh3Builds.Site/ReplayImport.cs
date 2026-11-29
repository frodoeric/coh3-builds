using Coh3Builds.GameData.BlueprintLookup;
using Coh3Builds.GameData.Parsing;
using Coh3Builds.GameData.Preprocessing;

namespace Coh3Builds.Site;

/// <summary>One line of a player's full build order: when (seconds), what kind, what.</summary>
/// <param name="Kind">unit, building, upgrade, battlegroup, unlock or ability.</param>
public sealed record ImportedEvent(int At, string Kind, string Name);

/// <param name="Steps">The build as the editor takes it (at most <see cref="BuildValidator.MaxSteps"/>).</param>
/// <param name="Truncated">The match had more steps than a build holds: the first ones are kept.</param>
/// <param name="Timeline">Everything the player ordered, in order (the complete build sequence).</param>
public sealed record ImportedPlayer(
    string Name, int Team, string Faction, string? Battlegroup, IReadOnlyList<BuildStep> Steps, bool Truncated, IReadOnlyList<ImportedEvent> Timeline);

public sealed record ReplayImportResult(string Map, string Mode, int DurationSeconds, IReadOnlyList<ImportedPlayer> Players);

/// <summary>
/// A player's uploaded replay (.rec) → build order and a build to edit (feature "import from replay"). Parsed with the
/// replay-cli (tools/replay-cli) and <see cref="ReplayBuildOrder"/> (cancelled units and buildings already left out); nothing is kept: the file is
/// deleted right after, and the names in it go back only to the person who uploaded it.
/// </summary>
public static class ReplayImport
{
    /// <summary>Replays are a few MB (a 45-minute match is ~4 MB).</summary>
    public const long MaxBytes = 20 * 1024 * 1024;

    /// <summary>Reads the replay and turns each human player's build order into editor steps.</summary>
    public static async Task<ReplayImportResult> ReadAsync(string recFile, string replayCli, IBlueprintNameResolver resolver,
        SiteCatalogData catalog, CancellationToken cancellationToken)
    {
        var replay = await new SubprocessReplayParser(replayCli).ParseAsync(recFile, cancellationToken);
        var humans = replay.Players.Where(p => p.Human).ToList();
        if (humans.Count == 0)
            throw new ReplayParseException("The replay has no human player.");
        var firstTeam = replay.Players.Select(p => p.Team).Distinct().OrderBy(t => t, StringComparer.Ordinal).First();
        var match = await ReplayBuildOrder.ReadAsync(replay, resolver, cancellationToken);
        // The first human first, then their teammates, then the other team; within a team, the replay's order.
        var focus = humans[0];
        var players = replay.Players
            .Select((player, i) => (Player: player, Built: match.Players[i]))
            .OrderBy(x => ReferenceEquals(x.Player, focus) ? 0 : x.Player.Team == focus.Team ? 1 : 2)
            .Where(x => humans.Any(h => h.Name == x.Player.Name))
            .Select(x => ToPlayer(x.Built.Name, x.Built.Team == firstTeam ? 1 : 2, x.Built.Faction, x.Built.BuildOrder,
                catalog.Factions.FirstOrDefault(f => f.Faction == x.Built.Faction)))
            .OrderBy(p => p.Team)
            .ToList();
        return new ReplayImportResult(match.MapSlug, match.Mode, (int)Math.Round(match.DurationSeconds), players);
    }

    /// <summary>
    /// The editor's steps from a build order, in time order: units (a run of the same unit is one step with its count and the
    /// time of the first), base buildings and global upgrades the first time each, battlegroup unlocks and call-ins that are
    /// not units of the catalog as text steps. The battlegroup picked becomes the build's battlegroup.
    /// </summary>
    public static ImportedPlayer ToPlayer(string name, int team, string faction, IReadOnlyList<BuildOrderStep> buildOrder, FactionCatalog? catalog)
    {
        var ordered = buildOrder.OrderBy(s => s.ApproxTickSeconds).ToList();
        var buildings = new HashSet<string>(catalog?.Buildings ?? [], StringComparer.OrdinalIgnoreCase);
        var upgrades = (catalog?.Upgrades ?? []).Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? UnitName(string n) => catalog?.Units.FirstOrDefault(u => string.Equals(u.Name, n, StringComparison.OrdinalIgnoreCase))?.Name;
        string? BuildingOf(BuildOrderStep s) =>
            !s.IsUnitProduction && buildings.Contains(UnitCatalog.BuildingName(s.UnitOrBuildingName))
                ? catalog!.Buildings.First(b => string.Equals(b, UnitCatalog.BuildingName(s.UnitOrBuildingName), StringComparison.OrdinalIgnoreCase))
                : null;

        string KindOf(BuildOrderStep s) =>
            s.IsUnitProduction ? "unit"
            : s.UnitOrBuildingName.StartsWith(ReplayBuildOrder.UnlockPrefix, StringComparison.Ordinal) ? "unlock"
            : s.Kind == "SelectBattlegroup" ? "battlegroup"
            : BuildingOf(s) is not null || s.UnitOrBuildingName.StartsWith(UnitCatalog.ConstructPrefix, StringComparison.Ordinal) ? "building"
            : s.Kind == "BuildGlobalUpgrade" ? "upgrade"
            : "ability";
        var timeline = ordered.Select(s => new ImportedEvent(Seconds(s), KindOf(s), Shown(s.UnitOrBuildingName))).ToList();

        string? battlegroup = null;
        var steps = new List<BuildStep>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in ordered)
        {
            var at = Seconds(s);
            if (s.Kind == "SelectBattlegroup")
            {
                battlegroup ??= Battlegroup(catalog, s.UnitOrBuildingName);
                continue;
            }
            if (s.IsUnitProduction)
            {
                if (UnitName(s.UnitOrBuildingName) is { } unit)
                {
                    // The same unit queued back to back (within its build time, plus a little): one step with a count, which
                    // the alarm spaces by build time. Later ones get their own step, so their real time is kept.
                    var buildSeconds = catalog!.Units.First(u => u.Name == unit).BuildSeconds ?? 30;
                    if (steps.Count > 0 && steps[^1] is { Kind: "unit" } last && last.Name == unit && last.Quantity < BuildValidator.MaxQuantity
                        && at <= last.At + last.Quantity * buildSeconds + QueueSlackSeconds)
                        steps[^1] = last with { Quantity = last.Quantity + 1 };
                    else
                        steps.Add(new BuildStep(at, "unit", unit, 1));
                }
                else
                    steps.Add(Note(at, $"Call in {s.UnitOrBuildingName}"));
                continue;
            }
            if (s.UnitOrBuildingName.StartsWith(ReplayBuildOrder.UnlockPrefix, StringComparison.Ordinal))
            {
                steps.Add(Note(at, $"Unlock {s.UnitOrBuildingName[ReplayBuildOrder.UnlockPrefix.Length..]}"));
                continue;
            }
            if (BuildingOf(s) is { } building)
            {
                if (seen.Add("building:" + building))
                    steps.Add(new BuildStep(at, "building", building));
                continue;
            }
            if (s.Kind == "BuildGlobalUpgrade" && upgrades.Contains(s.UnitOrBuildingName) && seen.Add("upgrade:" + s.UnitOrBuildingName))
                steps.Add(new BuildStep(at, "upgrade", catalog!.Upgrades.First(u => string.Equals(u.Name, s.UnitOrBuildingName, StringComparison.OrdinalIgnoreCase)).Name));
        }

        var kept = steps.Where(s => s.At <= BuildValidator.MaxSeconds).Take(BuildValidator.MaxSteps).ToList();
        return new ImportedPlayer(name, team, faction, battlegroup, kept, kept.Count < steps.Count, timeline);
    }

    /// <summary>How late the next unit of a run may come and still count as queued with it.</summary>
    public const int QueueSlackSeconds = 15;

    /// <summary>
    /// The catalog battlegroup a SelectBattlegroup step names: by its name, or, for the few whose name in the game data is
    /// a technical one ("polish_cavalry_uk", "last_stand_ger"), by the battlegroup id it starts with.
    /// </summary>
    public static string? Battlegroup(FactionCatalog? catalog, string picked) =>
        catalog?.Battlegroups.FirstOrDefault(b => string.Equals(b.Name, picked, StringComparison.OrdinalIgnoreCase))?.Name
        ?? catalog?.Battlegroups
            .Where(b => string.Equals(picked, b.Id, StringComparison.OrdinalIgnoreCase) || picked.StartsWith(b.Id + "_", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.Id.Length)
            .FirstOrDefault()?.Name;

    private static int Seconds(BuildOrderStep s) => (int)Math.Round(s.ApproxTickSeconds);

    private static string Shown(string name) => name.StartsWith(ReplayBuildOrder.UnlockPrefix, StringComparison.Ordinal)
        ? name[ReplayBuildOrder.UnlockPrefix.Length..]
        : name;

    private static BuildStep Note(int at, string text) =>
        new(at, "note", text.Length > BuildValidator.MaxNoteLength ? text[..BuildValidator.MaxNoteLength] : text);
}
