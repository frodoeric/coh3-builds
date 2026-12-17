using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>One choice in a battlegroup's tree. Requires, RequiresAnyOf and Excludes hold other unlocks' names.</summary>
/// <param name="CommandPoints">What taking it costs, 0 for the free first unlocks.</param>
/// <param name="Effect">The game's description, with its number placeholders written as "X".</param>
public sealed record BattlegroupUnlock(
    string Id,
    string Name,
    int CommandPoints,
    string? Effect,
    IReadOnlyList<string> Requires,
    IReadOnlyList<string> RequiresAnyOf,
    IReadOnlyList<string> Excludes);

/// <summary>
/// A call-in of the battlegroup. Its name often differs from the squad it brings ("Towed ML
/// 4.2-inch Heavy Mortar" brings the "ML 4.2-inch Heavy Mortar Team"), which is the name builds use.
/// </summary>
/// <param name="Squad">The squad it brings, as the unit catalog names it; null when it is not clear.</param>
/// <param name="Cost">What calling it in costs (the ability's cost_to_player).</param>
/// <param name="UnlockedBy">The unlock of the tree that gives it.</param>
public sealed record BattlegroupCallIn(string Name, string? Squad, UnitCost? Cost, string? UnlockedBy);

/// <param name="Id">The game's folder name ("kriegsmarine").</param>
/// <param name="Name">The in-game name ("Kriegsmarine Battlegroup").</param>
/// <param name="GatedUnits">Squads only this battlegroup gives: its call-ins, the squads they bring and the production it unlocks.</param>
/// <param name="ProductionGated">
/// The part of GatedUnits a building produces only once one of this battlegroup's upgrades is taken
/// (the Semovente). A building-produced squad a call-in also brings (the Canadian Shock's Royal
/// Engineers) is not gated by it.
/// </param>
/// <param name="InMultiplayer">
/// False for a tree upgrade.json has but players cannot pick (Royal Engineers, Canadian Vanguard, Blocking Force,
/// Defense, Italian Airborne, Brazilian in 3.0.6): coh3-data's battlegroup.json does not list it. Kept for
/// <see cref="BattlegroupCatalog.UnitsWith"/>, since what it calls in is still nobody's unit, but never shown as a choice.
/// </param>
public sealed record Battlegroup(
    string Id,
    string Name,
    string Faction,
    IReadOnlyList<BattlegroupUnlock> Unlocks,
    IReadOnlyList<string> GatedUnits,
    IReadOnlyList<BattlegroupCallIn>? CallIns = null,
    IReadOnlyList<string>? ProductionGated = null,
    bool InMultiplayer = true)
{
    public IReadOnlyList<BattlegroupCallIn> CallIns { get; init; } = CallIns ?? [];
    public IReadOnlyList<string> ProductionGated { get; init; } = ProductionGated ?? [];
}

/// <summary>A battlegroup as the agents see it: each unlock with what it costs, needs, rules out and calls in.</summary>
public sealed record BattlegroupForPrompt(string Name, IReadOnlyList<BattlegroupForPrompt.Unlock> Unlocks)
{
    /// <param name="CallsIn">The unit it calls in, named as in AvailableUnits; null when it calls in none.</param>
    public sealed record Unlock(
        string Name, int CommandPoints, string? Effect, IReadOnlyList<string> Requires,
        IReadOnlyList<string> RequiresAnyOf, IReadOnlyList<string> Excludes, string? CallsIn);

    public static BattlegroupForPrompt From(Battlegroup battlegroup) => new(battlegroup.Name, battlegroup.Unlocks
        .Select(u => new Unlock(u.Name, u.CommandPoints, u.Effect, u.Requires, u.RequiresAnyOf, u.Excludes,
            battlegroup.CallIns.FirstOrDefault(c => c.UnlockedBy == u.Name) is { } callIn ? callIn.Squad ?? callIn.Name : null))
        .ToList());
}

/// <summary>
/// Reads each battlegroup's tree from coh3-data's upgrade.json: what each unlock costs, needs and
/// rules out. Which squads it gates comes from abilities.json (call-ins in its folder) and sbps.json
/// (squads whose production requires one of its upgrades, like the Semovente).
/// </summary>
public static partial class BattlegroupCatalog
{
    private const string UpgradeRequirement = "required_player_upgrade";
    private const string AnyRequirement = "required_any_in_list";
    private const string RootRequirement = "required_is_equipped_army_techtree_unlock";
    private const string ResourcesRequirement = "required_player_resources";

    [GeneratedRegex(@"%\d+%%?")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <param name="abilityUnit">An ability's technical name to the unit it calls in, or null when it calls in none.</param>
    /// <param name="squadName">A squad's technical name to its in-game name, or null.</param>
    /// <param name="abilityCost">A call-in ability's technical name to what it costs, when known.</param>
    /// <param name="multiplayer">coh3-data's battlegroup.json: the battlegroups players can pick. Null marks all as pickable.</param>
    public static IReadOnlyList<Battlegroup> Read(
        JsonNode upgrades, JsonNode abilities, JsonNode squads, string faction,
        IReadOnlyDictionary<string, string> locstrings, Func<string, string?> abilityUnit, Func<string, string?> squadName,
        Func<string, UnitCost?>? abilityCost = null, JsonNode? multiplayer = null)
    {
        if (UnitCatalog.RaceOf(faction) is not { } race)
            return [];
        var root = UnitCatalog.AbilityRootOf(race);
        if (upgrades[root]?["battlegroups"] is not JsonObject folders)
            return [];

        var gatedSquads = GatedSquads(squads["races"]?[race], root, squadName);
        var pickable = multiplayer?["races"]?[root] is JsonObject listed ? listed.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal) : null;
        var result = new List<Battlegroup>();
        foreach (var (id, folder) in folders)
        {
            var items = TreeItems(folder).ToList();
            var rootItem = items.FirstOrDefault(i => Requirements(i.Node).Any(r => TemplateIs(r, RootRequirement)));
            if (rootItem.Node is null)
                continue;

            var candidates = items.Where(i => i.Id != rootItem.Id && IsTreePosition(i.Node) && RequiredUpgrades(i.Node, true).Contains(rootItem.Id)).ToList();
            var names = candidates.ToDictionary(i => i.Id, i => Text(i.Node, "screen_name", locstrings) ?? i.Id);
            var requires = candidates.ToDictionary(i => i.Id, i => RequiredUpgrades(i.Node, true).Where(names.ContainsKey).ToList());
            var anyOf = candidates.ToDictionary(i => i.Id, i => AnyOf(i.Node).Where(names.ContainsKey).ToList());
            var unlocks = candidates.Select(i => new BattlegroupUnlock(
                    i.Id,
                    names[i.Id],
                    CommandCost(i.Node),
                    Text(i.Node, "help_text", locstrings),
                    requires[i.Id].Select(r => names[r]).ToList(),
                    anyOf[i.Id].Select(r => names[r]).ToList(),
                    // An unlock also blocks what it is a prerequisite of, once that is taken: not a real choice.
                    RequiredUpgrades(i.Node, false)
                        .Where(x => x != i.Id && names.ContainsKey(x) && !requires[x].Contains(i.Id) && !anyOf[x].Contains(i.Id))
                        .Select(x => names[x]).ToList()))
                .ToList();
            if (unlocks.Count == 0)
                continue;

            var callIns = Leaves(abilities["races"]?[root]?["battlegroups"]?[id])
                .Select(l => (l.Id, l.Node, Name: abilityUnit(l.Id)))
                .Where(c => c.Name is not null)
                .Select(c => new BattlegroupCallIn(
                    c.Name!,
                    CalledSquad(c.Name!, c.Node, squadName),
                    abilityCost?.Invoke(c.Id),
                    // The unlock and its ability share the technical name; otherwise, the in-game name.
                    (unlocks.FirstOrDefault(u => u.Id == c.Id)
                        ?? unlocks.FirstOrDefault(u => string.Equals(u.Name, c.Name, StringComparison.OrdinalIgnoreCase)))?.Name))
                .ToList();
            var gated = callIns.SelectMany(c => c.Squad is null ? [c.Name] : new[] { c.Name, c.Squad })
                .Concat(gatedSquads.GetValueOrDefault(id) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            result.Add(new Battlegroup(id, Text(rootItem.Node, "screen_name", locstrings) ?? Humanized(id), faction, unlocks, gated, callIns,
                gatedSquads.GetValueOrDefault(id) ?? [], pickable?.Contains(id) ?? true));
        }

        // The game data can give two battlegroups one name (Italian Airborne says "Elite Forces").
        var repeated = result.GroupBy(b => b.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return result.Select(b => repeated.Contains(b.Name) ? b with { Name = Humanized(b.Id) } : b).ToList();
    }

    private static string Humanized(string id) =>
        string.Join(' ', id.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(word => char.ToUpperInvariant(word[0]) + word[1..]));

    /// <summary>Matches "Kriegsmarine", "kriegsmarine" or "Kriegsmarine Battlegroup", spaces and case aside.</summary>
    public static Battlegroup? Find(IEnumerable<Battlegroup> battlegroups, string name)
    {
        var wanted = Normalized(name);
        return battlegroups.FirstOrDefault(b =>
            Normalized(b.Id) == wanted || Normalized(b.Name) == wanted
            || Normalized(b.Name).Replace("battlegroup", "", StringComparison.Ordinal) == wanted);
    }

    /// <summary>
    /// The faction's squads minus those only another battlegroup gives. A squad a building produces
    /// stays unless its production needs that battlegroup's upgrade: another battlegroup calling it in
    /// too (the Canadian Shock's Royal Engineers) does not take it away. A squad the chosen
    /// battlegroup calls in takes the call-in's cost: the catalog only had an estimate for it,
    /// because no building produces it and the call-in has another name.
    /// </summary>
    public static IReadOnlyList<UnitCatalogEntry> UnitsWith(
        IReadOnlyList<UnitCatalogEntry> units, Battlegroup chosen, IEnumerable<Battlegroup> factionBattlegroups)
    {
        var mine = chosen.GatedUnits.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = factionBattlegroups.Where(b => b.Id != chosen.Id).ToList();
        var otherGated = others.SelectMany(b => b.GatedUnits).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var otherProductionGated = others.SelectMany(b => b.ProductionGated).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool OnlyAnotherGives(UnitCatalogEntry u) =>
            otherGated.Contains(u.Name) && (u.Cost?.Source != "production" || otherProductionGated.Contains(u.Name));
        return units
            .Where(u => mine.Contains(u.Name) || !OnlyAnotherGives(u))
            .Select(u => u.Cost?.Source != "production"
                && chosen.CallIns.FirstOrDefault(c => c.Cost is not null && string.Equals(c.Squad, u.Name, StringComparison.OrdinalIgnoreCase)) is { } callIn
                    ? u with { Cost = callIn.Cost }
                    : u)
            .ToList();
    }

    // The squad a call-in brings: one its ability references (a towed gun also references its
    // truck), named like the call-in, or the only one it references.
    private static string? CalledSquad(string callIn, JsonNode ability, Func<string, string?> squadName)
    {
        var squads = SquadReferences(ability).Select(r => squadName(r.Split('/')[^1])).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        static string Core(string name)
        {
            foreach (var suffix in new[] { " Squad", " Team", " Section" })
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return name[..^suffix.Length];
            return name;
        }
        return squads.FirstOrDefault(s => string.Equals(s, callIn, StringComparison.OrdinalIgnoreCase))
            ?? squads.FirstOrDefault(s => callIn.Contains(Core(s), StringComparison.OrdinalIgnoreCase))
            ?? (squads.Count == 1 ? squads[0] : null);
    }

    private static IEnumerable<string> SquadReferences(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var reference in array.SelectMany(SquadReferences))
                    yield return reference;
                break;
            case JsonObject item:
                foreach (var (_, value) in item)
                    foreach (var reference in SquadReferences(value))
                        yield return reference;
                break;
            case JsonValue value when value.TryGetValue<string>(out var text) && text.StartsWith("sbps/", StringComparison.Ordinal):
                yield return text;
                break;
        }
    }

    /// <summary>
    /// The model's unlock order with only what the game allows: names from the tree, in an order
    /// that meets each prerequisite, never two that exclude each other. Anything else is dropped.
    /// </summary>
    public static IReadOnlyList<BattlegroupUnlock> Legal(IEnumerable<string> names, Battlegroup battlegroup)
    {
        var taken = new List<BattlegroupUnlock>();
        foreach (var name in names)
        {
            var unlock = battlegroup.Unlocks.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));
            if (unlock is null || taken.Contains(unlock))
                continue;
            var takenNames = taken.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var excluded = unlock.Excludes.Any(takenNames.Contains) || taken.Any(t => t.Excludes.Contains(unlock.Name, StringComparer.OrdinalIgnoreCase));
            var prerequisitesMet = unlock.Requires.All(takenNames.Contains) && (unlock.RequiresAnyOf.Count == 0 || unlock.RequiresAnyOf.Any(takenNames.Contains));
            if (!excluded && prerequisitesMet)
                taken.Add(unlock);
        }
        return taken;
    }

    private static string Normalized(string text) =>
        new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    // The tree sits directly in the battlegroup's folder or in its left/right folders; the others
    // (buffs, ability states, cut content) are not choices.
    private static IEnumerable<(string Id, JsonNode Node)> TreeItems(JsonNode? folder)
    {
        if (folder is not JsonObject items)
            yield break;
        foreach (var (key, value) in items)
        {
            if (value is not JsonObject child)
                continue;
            if (child.ContainsKey("pbgid"))
                yield return (key, child);
            else if (key is "left" or "right")
                foreach (var nested in TreeItems(child))
                    yield return nested;
        }
    }

    private static IEnumerable<(string Id, JsonNode Node)> Leaves(JsonNode? node)
    {
        if (node is not JsonObject items)
            yield break;
        foreach (var (key, value) in items)
        {
            if (value is not JsonObject child)
                continue;
            if (child.ContainsKey("pbgid"))
                yield return (key, child);
            else
                foreach (var nested in Leaves(child))
                    yield return nested;
        }
    }

    private static Dictionary<string, List<string>> GatedSquads(JsonNode? raceSquads, string root, Func<string, string?> squadName)
    {
        var prefix = $"upgrade/{root}/battlegroups/";
        var gated = new Dictionary<string, List<string>>();
        foreach (var (id, squad) in Leaves(raceSquads))
        {
            if (squadName(id) is not { } name)
                continue;
            foreach (var reference in ProductionRequirements(squad))
            {
                if (!reference.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                var battlegroup = reference[prefix.Length..].Split('/')[0];
                if (!gated.TryGetValue(battlegroup, out var list))
                    gated[battlegroup] = list = [];
                list.Add(name);
            }
        }
        return gated;
    }

    // "usage_and_display" is how a squad's production asks for an upgrade; its other mentions of
    // battlegroup upgrades are veterancy and combat modifiers.
    private static IEnumerable<string> ProductionRequirements(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var reference in array.SelectMany(ProductionRequirements))
                    yield return reference;
                break;
            case JsonObject item:
                if (TemplateValueOf(item)?.EndsWith(UpgradeRequirement, StringComparison.Ordinal) == true
                    && Value(item["is_present"]) == "True"
                    && Value(item["reason"]) == "usage_and_display"
                    && Value(item["upgrade_name"]?["instance_reference"]) is { } required)
                    yield return required;
                foreach (var (_, value) in item)
                    foreach (var reference in ProductionRequirements(value))
                        yield return reference;
                break;
        }
    }

    private static IEnumerable<JsonNode> Requirements(JsonNode item) =>
        (item["upgrade_bag"]?["requirements"] as JsonArray ?? []).Select(r => r?["required"]).OfType<JsonNode>();

    private static List<string> RequiredUpgrades(JsonNode item, bool present) =>
        Requirements(item)
            .Where(r => TemplateIs(r, UpgradeRequirement) && Value(r["is_present"]) == (present ? "True" : "False"))
            .Select(UpgradeId)
            .OfType<string>()
            .ToList();

    private static IEnumerable<string> AnyOf(JsonNode item) =>
        Requirements(item)
            .Where(r => TemplateIs(r, AnyRequirement))
            .SelectMany(r => r["requirements"] as JsonArray ?? [])
            .Select(r => r?["requirement"])
            .OfType<JsonNode>()
            .Where(r => TemplateIs(r, UpgradeRequirement) && Value(r["is_present"]) == "True")
            .Select(UpgradeId)
            .OfType<string>();

    private static int CommandCost(JsonNode item) =>
        Requirements(item).Where(r => TemplateIs(r, ResourcesRequirement))
            .Select(r => (int?)r["resource"]?["command"]?.GetValue<double>())
            .FirstOrDefault(c => c is not null) ?? 0;

    private static bool IsTreePosition(JsonNode item) =>
        item["upgrade_bag"]?["ui_position"]?["ui_position_row"]?.GetValue<double>() >= 1;

    private static string? UpgradeId(JsonNode requirement) =>
        Value(requirement["upgrade_name"]?["instance_reference"])?.Split('/')[^1];

    private static bool TemplateIs(JsonNode requirement, string template) =>
        TemplateValueOf(requirement)?.EndsWith(template, StringComparison.Ordinal) == true;

    private static string? TemplateValueOf(JsonNode node) => Value(node["template_reference"]?["value"]);

    private static string? Value(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? Text(JsonNode item, string field, IReadOnlyDictionary<string, string> locstrings)
    {
        var id = Value(item["upgrade_bag"]?["ui_info"]?[field]?["locstring"]?["value"]);
        if (id is null || !locstrings.TryGetValue(id, out var text) || string.IsNullOrWhiteSpace(text))
            return null;
        return Whitespace().Replace(Placeholder().Replace(text.Replace("\\n", " ", StringComparison.Ordinal), "X"), " ").Trim();
    }
}
