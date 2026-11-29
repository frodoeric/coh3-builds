namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>
/// One entry scanned out of a coh3-data file (ebps.json/sbps.json/...). TechnicalName is
/// the blueprint's own key in the file (e.g. "polish_cavalry_uk"); ScreenNameLocstringId,
/// when present, is the locstring.json key for its localized display name. CallsInUnit is
/// true for abilities/upgrades whose cost_to_player.popcap is &gt; 0 — i.e. using them puts a
/// unit on the field (battlegroup call-ins such as Kriegsmariner Squad), which matters for
/// production-gap timing. Source is the file it came from ("sbps", "ebps", ...); Race and
/// Category are the two path segments above the blueprint ("afrika_korps", "infantry");
/// IconName is the ui extension's icon_name ("races/afrika_corps/infantry/panzergrenadier_ak"),
/// the path of the unit's portrait in the game's UI.sga. Cost is what a squad (from its loadout
/// and spawner) or a call-in ability (from its cost_to_player) costs; RootRace is the race folder
/// right under "races" for a call-in ability that is in the game, null for archetypes and cut ones.
/// </summary>
public sealed record BlueprintIndexEntry(
    long Pbgid,
    string TechnicalName,
    string? ScreenNameLocstringId,
    bool CallsInUnit = false,
    string? Source = null,
    string? Race = null,
    string? Category = null,
    string? IconName = null,
    UnitCost? Cost = null,
    string? RootRace = null);

/// <summary>
/// What fielding a unit costs, from coh3-data. BuildSeconds is null when it does not apply (a
/// call-in has no build queue). Source says how far to trust it: see <see cref="UnitCostSource"/>.
/// </summary>
public sealed record UnitCost(int Manpower, int Fuel, int Munitions, int Pop, double? BuildSeconds, string Source);

public static class UnitCostSource
{
    /// <summary>A building produces this squad: loadout plus the spawner's adjustment. Matches the in-game tooltip.</summary>
    public const string Production = "production";

    /// <summary>A battlegroup ability calls this unit in: the ability's cost_to_player, which is what the player pays.</summary>
    public const string CallIn = "callIn";

    /// <summary>No building or same-named call-in found: only the loadout sum, an estimate of what it really costs.</summary>
    public const string Loadout = "loadout";
}
