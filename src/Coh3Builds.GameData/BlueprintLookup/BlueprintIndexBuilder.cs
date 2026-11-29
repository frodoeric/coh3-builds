using System.Text.Json;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>
/// Scans coh3-data files (ebps.json, sbps.json, ...) for blueprint records and indexes
/// them by pbgid. Pure/offline — no network, no project-specific types besides
/// <see cref="BlueprintIndexEntry"/> — see CLAUDE.md "Tabela de blueprint IDs" for why
/// this scan exists and tests/.../Fixtures/CohData for the two real nesting shapes this
/// was validated against (sbps's squad_ui_ext wraps screen_name under race_list[].race_data.info;
/// ebps's ui_ext has screen_name directly). Both are handled by the same generic
/// recursive search, keyed on the "screen_name"/"screen_name_short" property name rather
/// than a fixed path, specifically so both shapes resolve correctly.
/// Two refinements found against real data (defeated 2x2.rec): squads carry several
/// screen_names (squad_reinforce_ext's "Reinforce" comes before squad_ui_ext's real name),
/// so the extension whose template_reference ends in "ui_ext" is searched first; and
/// upgrade.json/abilities.json blueprints have no "extensions" — their name lives under
/// "&lt;x&gt;_bag/ui_info" (upgrade_bag, ability_bag).
/// Squad costs need several files at once (the squad's loadout in sbps, each entity's cost and the
/// buildings' spawners in ebps), so they are filled in after every file has been scanned.
/// </summary>
public static class BlueprintIndexBuilder
{
    public static async Task<Dictionary<long, BlueprintIndexEntry>> BuildIndexAsync(
        IEnumerable<string> jsonFilePaths, CancellationToken cancellationToken = default)
    {
        var index = new Dictionary<long, BlueprintIndexEntry>();
        var costs = new CostInputs();

        foreach (var path in jsonFilePaths)
        {
            await using var stream = File.OpenRead(path);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            ScanBlueprints(document.RootElement, Path.GetFileNameWithoutExtension(path), [], index, costs);
        }

        foreach (var (pbgid, squad) in costs.Squads)
            index[pbgid] = index[pbgid] with { Cost = costs.SquadCost(squad) };

        return index;
    }

    // path = the object keys from the file root down to this element ("races", "afrika_korps", "infantry", "panzergrenadier_ak").
    private static void ScanBlueprints(JsonElement element, string source, List<string> path, Dictionary<long, BlueprintIndexEntry> sink, CostInputs costs)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return;

        if (path.Count > 0 && element.TryGetProperty("pbgid", out var pbgidProp))
        {
            var pbgid = (long)pbgidProp.GetDouble();
            var hasExtensions = element.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Array;
            string? locstringId = hasExtensions ? FindScreenNameInExtensions(extensions) : FindScreenNameInBag(element);

            if (hasExtensions)
                costs.Collect(source, path, pbgid, extensions);

            var callInCost = source == "abilities" ? CallInCost(element) : null;

            // Later entries win on pbgid collisions across files; in practice pbgids are
            // globally unique per blueprint, so this should rarely matter in order.
            sink[pbgid] = new BlueprintIndexEntry(
                pbgid, path[^1], locstringId, CallsInUnit(element), source,
                Race: path.Count >= 3 ? path[^3] : null,
                Category: path.Count >= 2 ? path[^2] : null,
                IconName: hasExtensions ? FindUiIconName(extensions) : FindIconInBag(element),
                Cost: callInCost,
                RootRace: callInCost is not null ? PlayableRootRace(path) : null);
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            path.Add(property.Name);
            ScanBlueprints(property.Value, source, path, sink, costs);
            path.RemoveAt(path.Count - 1);
        }
    }

    // The portrait: icon_name inside the ui extension (squad_reinforce_ext has one too, "common/orders/reinforce").
    private static string? FindUiIconName(JsonElement extensionsArray)
    {
        foreach (var extension in extensionsArray.EnumerateArray().Where(IsUiExtension))
        {
            if (FindFirstString(extension, "icon_name") is { } icon)
                return icon;
        }
        return null;
    }

    private static string? FindFirstString(JsonElement element, string propertyName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name == propertyName && property.Value.ValueKind == JsonValueKind.String &&
                        property.Value.GetString() is { Length: > 0 } value)
                        return value;
                    if (FindFirstString(property.Value, propertyName) is { } nested)
                        return nested;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (FindFirstString(item, propertyName) is { } nested)
                        return nested;
                }
                break;
        }
        return null;
    }

    private static string? FindScreenNameInExtensions(JsonElement extensionsArray)
    {
        foreach (var extension in extensionsArray.EnumerateArray())
        {
            if (IsUiExtension(extension) && FindScreenNameLocstringId(extension) is { } uiName)
                return uiName;
        }

        return FindScreenNameLocstringId(extensionsArray);
    }

    // {"squadexts": {"template_reference": {"value": "sbpextensions\squad_ui_ext"}, ...}}
    private static bool IsUiExtension(JsonElement extension) => ExtensionBody(extension, "ui_ext") is not null;

    private static JsonElement? ExtensionBody(JsonElement extension, string templateSuffix)
    {
        if (extension.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var wrapper in extension.EnumerateObject())
        {
            if (wrapper.Value.ValueKind == JsonValueKind.Object &&
                wrapper.Value.TryGetProperty("template_reference", out var reference) &&
                reference.ValueKind == JsonValueKind.Object &&
                reference.TryGetProperty("value", out var value) &&
                value.ValueKind == JsonValueKind.String &&
                value.GetString()!.EndsWith(templateSuffix, StringComparison.Ordinal))
            {
                return wrapper.Value;
            }
        }
        return null;
    }

    private static JsonElement? FindExtension(JsonElement extensionsArray, string templateSuffix)
    {
        foreach (var extension in extensionsArray.EnumerateArray())
        {
            if (ExtensionBody(extension, templateSuffix) is { } body)
                return body;
        }
        return null;
    }

    private static double Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : 0;

    private static string? InstanceReference(JsonElement holder, string name) =>
        holder.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty("instance_reference", out var reference) && reference.ValueKind == JsonValueKind.String &&
        reference.GetString() is { Length: > 0 } text
            ? text
            : null;

    private static UnitCost? CallInCost(JsonElement blueprint)
    {
        foreach (var property in blueprint.EnumerateObject())
        {
            if (property.Name.EndsWith("_bag", StringComparison.Ordinal) &&
                property.Value.ValueKind == JsonValueKind.Object &&
                property.Value.TryGetProperty("cost_to_player", out var cost) &&
                Number(cost, "popcap") > 0)
            {
                return new UnitCost(
                    Whole(Number(cost, "manpower")), Whole(Number(cost, "fuel")), Whole(Number(cost, "munition")),
                    Whole(Number(cost, "popcap")), BuildSeconds: null, UnitCostSource.CallIn);
            }
        }
        return null;
    }

    // races/<race>/... — but archetypes are templates and "cut" holds abilities removed from the game.
    private static string? PlayableRootRace(List<string> path) =>
        path.Count >= 3 && path[0] == "races" && !path.Contains("archetypes") && !path.Contains("cut") ? path[1] : null;

    // Some values are stored per model and do not add back up exactly (Pioneer Squad: 125.001).
    private static int Whole(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    private readonly record struct Resources(double Manpower, double Fuel, double Munitions, double Pop, double Seconds);

    private sealed record SquadInputs(string Reference, List<(string Entity, double Count)> Loadout, double OwnPop);

    /// <summary>What each file contributes to a squad's cost, gathered during the scan.</summary>
    private sealed class CostInputs
    {
        private readonly Dictionary<string, Resources> _entities = [];
        private readonly Dictionary<string, Resources> _spawnAdjustments = [];

        public Dictionary<long, SquadInputs> Squads { get; } = [];

        public void Collect(string source, List<string> path, long pbgid, JsonElement extensions)
        {
            if (source == "ebps")
                CollectEntity(path, extensions);
            else if (source == "sbps")
                CollectSquad(path, pbgid, extensions);
        }

        private void CollectEntity(List<string> path, JsonElement extensions)
        {
            var seconds = 0.0;
            var cost = default(JsonElement);
            if (FindExtension(extensions, "\\cost_ext") is { } costExt && costExt.TryGetProperty("time_cost", out var timeCost))
            {
                seconds = Number(timeCost, "time_seconds");
                timeCost.TryGetProperty("cost", out cost);
            }

            var pop = 0.0;
            if (FindExtension(extensions, "\\population_ext") is { } popExt)
                pop = Number(popExt, "personnel_pop") + Number(popExt, "vehicle_pop") + Number(popExt, "medic_pop");

            _entities["ebps/" + string.Join('/', path)] =
                new Resources(Number(cost, "manpower"), Number(cost, "fuel"), Number(cost, "munition"), pop, seconds);

            // hoff/ is the single-player mode: its buildings do not make a squad buildable in multiplayer.
            if (path[0] == "races")
                CollectSpawner(extensions);
        }

        private void CollectSpawner(JsonElement extensions)
        {
            foreach (var extension in extensions.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
            {
                foreach (var wrapper in extension.EnumerateObject())
                {
                    if (wrapper.Value.ValueKind != JsonValueKind.Object ||
                        !wrapper.Value.TryGetProperty("spawn_items", out var items) || items.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var item in items.EnumerateArray())
                    {
                        var spawn = item.TryGetProperty("spawn_item", out var inner) ? inner : item;
                        if (InstanceReference(spawn, "squad") is not { } squad)
                            continue;

                        spawn.TryGetProperty("item_cost_adjustment", out var change);
                        var adjustment = new Resources(Number(change, "manpower"), Number(change, "fuel"), Number(change, "munition"), Number(change, "popcap"), 0);

                        // Built in more than one place: an adjustment says what the squad really
                        // brings. The towed Flak 36 is listed bare too, which would price only its
                        // truck. Between two adjustments, the cheaper is what a player would pay.
                        if (!_spawnAdjustments.TryGetValue(squad, out var known) ||
                            (adjustment != default && (known == default ||
                                adjustment.Manpower + adjustment.Fuel < known.Manpower + known.Fuel)))
                        {
                            _spawnAdjustments[squad] = adjustment;
                        }
                    }
                }
            }
        }

        private void CollectSquad(List<string> path, long pbgid, JsonElement extensions)
        {
            if (FindExtension(extensions, "\\squad_loadout_ext") is not { } loadout ||
                !loadout.TryGetProperty("unit_list", out var units) || units.ValueKind != JsonValueKind.Array)
                return;

            var entries = new List<(string, double)>();
            foreach (var unit in units.EnumerateArray())
            {
                var data = unit.TryGetProperty("loadout_data", out var inner) ? inner : unit;
                if (InstanceReference(data, "type") is { } entity)
                    entries.Add((entity, Number(data, "num")));
            }

            var ownPop = FindExtension(extensions, "\\squad_population_ext") is { } pop ? Number(pop, "personnel_pop") : 0;
            Squads[pbgid] = new SquadInputs("sbps/" + string.Join('/', path), entries, ownPop);
        }

        /// <summary>Null when part of the loadout is missing, or when nothing is paid (units that only appear for free, like medics).</summary>
        public UnitCost? SquadCost(SquadInputs squad)
        {
            double manpower = 0, fuel = 0, munitions = 0, pop = squad.OwnPop, seconds = 0;
            foreach (var (entity, count) in squad.Loadout)
            {
                if (!_entities.TryGetValue(entity, out var each))
                    return null;

                manpower += count * each.Manpower;
                fuel += count * each.Fuel;
                munitions += count * each.Munitions;
                pop += count * each.Pop;
                seconds += count * each.Seconds;
            }

            var produced = _spawnAdjustments.TryGetValue(squad.Reference, out var change);
            if (produced)
            {
                manpower += change.Manpower;
                fuel += change.Fuel;
                munitions += change.Munitions;
                pop += change.Pop;
            }

            if (Whole(manpower) + Whole(fuel) + Whole(munitions) <= 0)
                return null;

            return new UnitCost(
                Whole(manpower), Whole(fuel), Whole(munitions), Whole(pop),
                produced ? Math.Round(seconds, 1) : null,
                produced ? UnitCostSource.Production : UnitCostSource.Loadout);
        }
    }

    // Population is only paid for units on the field, so a popcap cost on an ability/upgrade
    // bag means it calls a unit in. Deliberately misses popcap-0 call-ins (2.5t truck,
    // Goliath, partisan saboteurs) rather than also flagging conversions (Rifleman → Ranger),
    // which carry a SQUAD_PBG custom property but no popcap.
    private static bool CallsInUnit(JsonElement blueprint) =>
        blueprint.EnumerateObject().Any(property =>
            property.Name.EndsWith("_bag", StringComparison.Ordinal) &&
            property.Value.ValueKind == JsonValueKind.Object &&
            property.Value.TryGetProperty("cost_to_player", out var cost) &&
            cost.ValueKind == JsonValueKind.Object &&
            cost.TryGetProperty("popcap", out var popcap) &&
            popcap.ValueKind == JsonValueKind.Number &&
            popcap.GetDouble() > 0);

    // Abilities and upgrades: "<x>_bag/ui_info/icon_name" ("races/british/buildings/barracks_africa_uk"
    // on Construct Section Command Post), the button the player clicks.
    private static string? FindIconInBag(JsonElement blueprint)
    {
        foreach (var property in blueprint.EnumerateObject())
        {
            if (property.Name.EndsWith("_bag", StringComparison.Ordinal) &&
                property.Value.ValueKind == JsonValueKind.Object &&
                property.Value.TryGetProperty("ui_info", out var uiInfo) &&
                uiInfo.ValueKind == JsonValueKind.Object &&
                uiInfo.TryGetProperty("icon_name", out var icon) &&
                icon.ValueKind == JsonValueKind.String &&
                icon.GetString() is { Length: > 0 } name)
            {
                return name;
            }
        }
        return null;
    }

    private static string? FindScreenNameInBag(JsonElement blueprint)
    {
        foreach (var property in blueprint.EnumerateObject())
        {
            if (property.Name.EndsWith("_bag", StringComparison.Ordinal) &&
                property.Value.ValueKind == JsonValueKind.Object &&
                property.Value.TryGetProperty("ui_info", out var uiInfo))
            {
                return FindScreenNameLocstringId(uiInfo);
            }
        }

        return null;
    }

    private static string? FindScreenNameLocstringId(JsonElement root)
    {
        string? primary = null;
        string? secondary = null;

        void Walk(JsonElement el)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in el.EnumerateObject())
                    {
                        if ((property.Name == "screen_name" || property.Name == "screen_name_short") &&
                            TryGetLocstringValue(property.Value, out var value))
                        {
                            if (property.Name == "screen_name")
                                primary ??= value;
                            else
                                secondary ??= value;
                            continue;
                        }

                        Walk(property.Value);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in el.EnumerateArray())
                        Walk(item);
                    break;
            }
        }

        Walk(root);
        return primary ?? secondary;
    }

    private static bool TryGetLocstringValue(JsonElement screenNameProperty, out string value)
    {
        value = string.Empty;
        if (screenNameProperty.ValueKind != JsonValueKind.Object)
            return false;
        if (!screenNameProperty.TryGetProperty("locstring", out var locstring) || locstring.ValueKind != JsonValueKind.Object)
            return false;
        if (!locstring.TryGetProperty("value", out var valueProp) || valueProp.ValueKind != JsonValueKind.String)
            return false;

        var raw = valueProp.GetString();
        if (string.IsNullOrEmpty(raw) || raw == "0")
            return false;

        value = raw;
        return true;
    }
}
