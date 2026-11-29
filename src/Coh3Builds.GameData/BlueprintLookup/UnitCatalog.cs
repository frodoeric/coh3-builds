using System.Text.RegularExpressions;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <param name="Name">The in-game name, as the build order and the replay show it.</param>
/// <param name="Category">"infantry", "team_weapons" or "vehicles".</param>
/// <param name="IconName">Path of the portrait in the game's UI.sga (see GameAssets.GameIconStore).</param>
/// <param name="Cost">What fielding it costs; null when the game data does not say (a unit that only appears for free).</param>
/// <param name="Blueprint">Where the squad is in sbps.json under "races" ("british_africa/infantry/tommy_africa_uk").</param>
/// <param name="Upgrades">What the squad can be equipped with (its squad_upgrade_ext: Boys, Bren, Thompsons...).</param>
public sealed record UnitCatalogEntry(string Name, string Category, string IconName, UnitCost? Cost = null, string? Blueprint = null,
    IReadOnlyList<UpgradeCatalogEntry>? Upgrades = null);

/// <summary>The squads a faction can field — what a recommended build may be made of.</summary>
public interface IUnitCatalog
{
    Task<IReadOnlyList<UnitCatalogEntry>> ListSquadsAsync(string faction, CancellationToken cancellationToken = default);
}

/// <summary>
/// Picks a faction's fieldable squads out of the sbps index: same race folder, a real name
/// and a portrait, infantry/team weapons/vehicles only (aircraft and emplacements come from
/// abilities, not production), minus single-player/campaign/AI variants. One entry per name,
/// preferring the variant a building actually produces: squads sharing a name can cost very
/// different amounts (a recrewable or free copy). A unit no building produces takes its cost from
/// the same-named call-in ability of its own faction, when those abilities agree on one price.
/// </summary>
public static partial class UnitCatalog
{
    public sealed record Candidate(string? Source, string? Race, string? Category, string TechnicalName, string? DisplayName, string? IconName,
        UnitCost? Cost = null, string? RootRace = null);

    // Replay faction name -> sbps race folder. Multiplayer British squads are in british_africa:
    // the "british" folder holds other versions (M4A4 Firefly) and lacks real ones (Sherman VC
    // Firefly). In 62 real replays, all 833 squads built by British players came from british_africa.
    private static readonly Dictionary<string, string> RaceOfFaction = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AfrikaKorps"] = "afrika_korps",
        ["Wehrmacht"] = "german",
        ["Americans"] = "american",
        ["British"] = "british_africa",
        ["BritishAfrica"] = "british_africa",
    };

    public static readonly IReadOnlyList<string> PlayableFactions = ["AfrikaKorps", "Wehrmacht", "Americans", "British"];

    private static readonly string[] FieldableCategories = ["infantry", "team_weapons", "vehicles"];

    [GeneratedRegex(@"(^|_)(sp|campaign|ai|dev|test|tutorial|deployment|dummy|mp|hoff)(_|\d|$)", RegexOptions.IgnoreCase)]
    private static partial Regex NonMultiplayerVariant();

    // Call-in abilities are foldered by faction, and british_africa's are under "british".
    internal static string AbilityRootOf(string race) => race == "british_africa" ? "british" : race;

    public static string? RaceOf(string faction) => RaceOfFaction.GetValueOrDefault(faction);

    /// <summary>
    /// The faction's base buildings and bunkers, named as a build step says them ("Barracks", "MG 42
    /// Bunker"): the "Construct ..." abilities and upgrades of its race folder (the prefix dropped) and
    /// its "... Bunker" upgrades, minus single-player/campaign variants. In replays these appear as the
    /// same names (UseAbility "Construct Barracks", BuildGlobalUpgrade "MG 42 Bunker").
    /// </summary>
    public static IReadOnlyList<string> Buildings(string faction, IEnumerable<Candidate> index) =>
        BuildingCandidates(faction, index)
            .Select(c => BuildingName(c.DisplayName!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Each building's icon in UI.sga (the "Construct ..." button: "races/british/buildings/barracks_africa_uk"),
    /// keyed by the name <see cref="Buildings"/> gives it. When two blueprints of one name disagree, a
    /// faction folder's icon wins over a shared "common/" one.
    /// </summary>
    public static IReadOnlyDictionary<string, string> BuildingIcons(string faction, IEnumerable<Candidate> index) =>
        BuildingCandidates(faction, index)
            .Where(c => !string.IsNullOrWhiteSpace(c.IconName))
            .GroupBy(c => BuildingName(c.DisplayName!), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(c => c.IconName!.StartsWith("races/", StringComparison.Ordinal) ? 0 : 1)
                    .ThenBy(c => c.TechnicalName, StringComparer.Ordinal)
                    .First().IconName!,
                StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<Candidate> BuildingCandidates(string faction, IEnumerable<Candidate> index)
    {
        if (RaceOf(faction) is not { } race)
            return [];
        return index
            .Where(c => c.Race == race && c.Source is "abilities" or "upgrade" && !string.IsNullOrWhiteSpace(c.DisplayName))
            .Where(c => !NonMultiplayerVariant().IsMatch(c.TechnicalName))
            .Where(c => c.DisplayName!.StartsWith(ConstructPrefix, StringComparison.Ordinal)
                || (c.Source == "upgrade" && c.DisplayName.EndsWith(" Bunker", StringComparison.Ordinal)));
    }

    public const string ConstructPrefix = "Construct ";

    /// <summary>"Construct Barracks" -> "Barracks"; other names as they are.</summary>
    public static string BuildingName(string name) =>
        name.StartsWith(ConstructPrefix, StringComparison.Ordinal) ? name[ConstructPrefix.Length..] : name;

    public static IReadOnlyList<UnitCatalogEntry> Squads(string faction, IEnumerable<Candidate> index)
    {
        if (RaceOf(faction) is not { } race)
            return [];

        var all = index as IReadOnlyCollection<Candidate> ?? index.ToList();
        var callIns = all
            .Where(c => c.Source == "abilities" && c.RootRace == AbilityRootOf(race) && c.Cost is not null && !string.IsNullOrWhiteSpace(c.DisplayName))
            .GroupBy(c => c.DisplayName!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(c => c.Cost).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Cost!, StringComparer.OrdinalIgnoreCase);

        return all
            .Where(c => c.Source == "sbps" && c.Race == race && c.Category is { } category && FieldableCategories.Contains(category))
            .Where(c => !string.IsNullOrWhiteSpace(c.DisplayName) && !string.IsNullOrWhiteSpace(c.IconName))
            .Where(c => !NonMultiplayerVariant().IsMatch(c.TechnicalName))
            // Helper squads whose only name is a UI action ("Reinforce", "Veterancy 1").
            .Where(c => c.DisplayName != "Reinforce" && !c.DisplayName!.StartsWith("Veterancy", StringComparison.Ordinal))
            // Unfinished placeholders ("!Churchill ARV") and emplacements with a building portrait ("HMG Nest").
            .Where(c => !c.DisplayName!.StartsWith('!') && !c.IconName!.Contains("/buildings/", StringComparison.Ordinal))
            .GroupBy(c => c.DisplayName!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g
                .OrderBy(c => c.Cost?.Source == UnitCostSource.Production ? 0 : 1)
                .ThenBy(c => c.TechnicalName.Length)
                .ThenBy(c => c.TechnicalName, StringComparer.Ordinal)
                .First())
            .Select(c => new UnitCatalogEntry(c.DisplayName!, c.Category!, c.IconName!,
                c.Cost?.Source == UnitCostSource.Production ? c.Cost : callIns.GetValueOrDefault(c.DisplayName!) ?? c.Cost,
                $"{c.Race}/{c.Category}/{c.TechnicalName}"))
            .OrderBy(e => Array.IndexOf(FieldableCategories, e.Category))
            .ThenBy(e => e.Name, StringComparer.Ordinal)
            .ToList();
    }
}
