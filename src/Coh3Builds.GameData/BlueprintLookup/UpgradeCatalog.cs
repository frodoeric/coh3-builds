using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>A global upgrade a faction researches at a building, with what it costs and how long it takes.</summary>
/// <param name="IconName">The upgrade's button in the game's UI.sga; kept out of the agents' prompts, which only need the name.</param>
public sealed record UpgradeCatalogEntry(string Name, int Manpower, int Fuel, int Munitions, double ResearchSeconds,
    [property: JsonIgnore] string? IconName = null);

/// <summary>
/// A faction's global upgrades: the entries of upgrade.json under its race's "research" folder (for
/// british_africa also british's, where Grenade Package and the vehicle unlocks live), named in the
/// locstrings. In replays they are the BuildGlobalUpgrade steps (Grenade Package, Infantry Training,
/// Unlock Bishop Self-propelled Artillery). Placeholders ("!"), the Afrika Korps armory locks and
/// anything that is a base building (UnitCatalog.Buildings) are left out; one entry per name.
/// </summary>
public static class UpgradeCatalog
{
    private static readonly string[] SkippedPrefixes = ["!", "$", UnitCatalog.ConstructPrefix, "Locked ", "Armory Level"];

    public static IReadOnlyList<UpgradeCatalogEntry> Read(
        JsonNode upgrades, string faction, IReadOnlyDictionary<string, string> locstrings, IEnumerable<string>? buildings = null)
    {
        if (UnitCatalog.RaceOf(faction) is not { } race)
            return [];
        var skip = (buildings ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roots = race == "british_africa" ? new[] { race, "british" } : [race];
        var result = new List<UpgradeCatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            foreach (var bag in Bags(upgrades[root]?["research"]))
            {
                var id = bag["ui_info"]?["screen_name"]?["locstring"]?["value"]?.ToString();
                if (id is null || !locstrings.TryGetValue(id, out var name) || string.IsNullOrWhiteSpace(name))
                    continue;
                name = name.Trim();
                if (SkippedPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) || skip.Contains(name) || !seen.Add(name))
                    continue;
                var cost = bag["time_cost"]?["cost"];
                result.Add(new UpgradeCatalogEntry(name,
                    (int)Math.Round(Number(cost?["manpower"])), (int)Math.Round(Number(cost?["fuel"])),
                    (int)Math.Round(Number(cost?["munition"])), Number(bag["time_cost"]?["time_seconds"]),
                    IconOf(bag)));
            }
        }
        return result;
    }

    /// <summary>
    /// What a squad can be equipped with: the upgrades its squad_upgrade_ext lists in sbps.json (the
    /// Infantry Section's Boys, Bren and Recce), named and priced from upgrade.json. Two upgrades can share a
    /// name on different squads at different prices (Bren: 90 on Tommies, 75 on Gurkhas), so they are per squad.
    /// </summary>
    /// <param name="blueprint">The squad's path under sbps.json "races" (UnitCatalogEntry.Blueprint).</param>
    public static IReadOnlyList<UpgradeCatalogEntry> ForSquad(
        JsonNode squads, JsonNode upgrades, IReadOnlyDictionary<string, string> locstrings, string blueprint)
    {
        JsonNode? squad = squads["races"];
        foreach (var part in blueprint.Split('/'))
            squad = squad?[part];
        if (squad?["extensions"] is not JsonArray extensions)
            return [];
        var result = new List<UpgradeCatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var extension in extensions)
        {
            var ext = extension?["squadexts"] ?? extension;
            if (ext?["template_reference"]?["value"]?.ToString()?.EndsWith("squad_upgrade_ext", StringComparison.Ordinal) != true)
                continue;
            foreach (var reference in References(ext))
            {
                JsonNode? node = upgrades;
                foreach (var part in reference["upgrade/".Length..].Split('/'))
                    node = node?[part];
                if (node?["upgrade_bag"] is not JsonObject bag)
                    continue;
                var id = bag["ui_info"]?["screen_name"]?["locstring"]?["value"]?.ToString();
                if (id is null || !locstrings.TryGetValue(id, out var name) || string.IsNullOrWhiteSpace(name))
                    continue;
                name = name.Trim();
                if (SkippedPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) || !seen.Add(name))
                    continue;
                var cost = bag["time_cost"]?["cost"];
                result.Add(new UpgradeCatalogEntry(name,
                    (int)Math.Round(Number(cost?["manpower"])), (int)Math.Round(Number(cost?["fuel"])),
                    (int)Math.Round(Number(cost?["munition"])), Number(bag["time_cost"]?["time_seconds"]),
                    IconOf(bag)));
            }
        }
        return result;
    }

    private static string? IconOf(JsonNode bag) =>
        bag["ui_info"]?["icon_name"]?.ToString() is { Length: > 0 } icon ? icon : null;

    private static IEnumerable<string> References(JsonNode? node)
    {
        switch (node)
        {
            case JsonValue value when value.TryGetValue<string>(out var text) && text.StartsWith("upgrade/", StringComparison.Ordinal):
                yield return text;
                break;
            case JsonObject obj:
                foreach (var (_, child) in obj)
                    foreach (var found in References(child))
                        yield return found;
                break;
            case JsonArray array:
                foreach (var child in array)
                    foreach (var found in References(child))
                        yield return found;
                break;
        }
    }

    private static IEnumerable<JsonNode> Bags(JsonNode? node)
    {
        if (node is not JsonObject obj)
            yield break;
        if (obj["upgrade_bag"] is JsonObject bag)
        {
            yield return bag;
            yield break;
        }
        foreach (var (_, child) in obj)
            foreach (var found in Bags(child))
                yield return found;
    }

    private static double Number(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
            ? double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture)
        : node is JsonValue s && s.TryGetValue<string>(out var text) && double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed
        : 0;
}
