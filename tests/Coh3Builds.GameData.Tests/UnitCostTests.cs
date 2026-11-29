using System.Text.Json;
using Coh3Builds.GameData.BlueprintLookup;

namespace Coh3Builds.GameData.Tests;

/// <summary>Synthetic coh3-data with the real nesting (loadout, cost_ext, population_ext, spawn_items, cost_to_player).</summary>
public class UnitCostTests
{
    // Invariant: the machine's culture may write 41.667 as "41,667", which is not JSON.
    private static string Entity(string name, double manpower, double fuel, double munition, double seconds, double pop, double pbgid) => FormattableString.Invariant($$"""
        "{{name}}": { "pbgid": {{pbgid}}, "extensions": [
          { "exts": { "template_reference": { "name": "exts", "value": "ebpextensions\\cost_ext" },
            "time_cost": { "cost": { "manpower": {{manpower}}, "fuel": {{fuel}}, "munition": {{munition}}, "popcap": 0 }, "time_seconds": {{seconds}} } } },
          { "exts": { "template_reference": { "name": "exts", "value": "ebpextensions\\population_ext" },
            "personnel_pop": {{pop}}, "vehicle_pop": 0, "medic_pop": 0 } }
        ] }
        """);

    private static string Building(string name, double pbgid, string squad, string adjustment = """{ "manpower": 0 }""") => $$"""
        "{{name}}": { "pbgid": {{pbgid}}, "extensions": [
          { "exts": { "template_reference": { "name": "exts", "value": "ebpextensions\\spawner_ext" },
            "spawn_items": [ { "spawn_item": { "squad": { "instance_reference": "{{squad}}" }, "item_cost_adjustment": {{adjustment}} } } ] } }
        ] }
        """;

    private static string Squad(string name, double pbgid, string loadout, double? ownPop = null)
    {
        var population = ownPop is { } pop
            ? $$"""{ "squadexts": { "template_reference": { "name": "squadexts", "value": "sbpextensions\\squad_population_ext" }, "personnel_pop": {{pop}} } },"""
            : "";
        return $$"""
            "{{name}}": { "pbgid": {{pbgid}}, "extensions": [
              {{population}}
              { "squadexts": { "template_reference": { "name": "squadexts", "value": "sbpextensions\\squad_loadout_ext" }, "unit_list": [ {{loadout}} ] } }
            ] }
            """;
    }

    private static string Unit(double count, string entity) =>
        $$"""{ "loadout_data": { "num": {{count}}, "type": { "instance_reference": "ebps/races/test_race/infantry/{{entity}}" } } }""";

    private static async Task<Dictionary<long, BlueprintIndexEntry>> BuildAsync(string ebps, string sbps, string abilities = "", bool sbpsFirst = false)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"coh3scout-costs-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        var ebpsPath = Path.Combine(folder, "ebps.json");
        var sbpsPath = Path.Combine(folder, "sbps.json");
        var abilitiesPath = Path.Combine(folder, "abilities.json");
        await File.WriteAllTextAsync(ebpsPath, $$"""{ "races": { "test_race": { {{ebps}} } } }""");
        await File.WriteAllTextAsync(sbpsPath, $$"""{ "races": { "test_race": { "infantry": { {{sbps}} } } } }""");
        await File.WriteAllTextAsync(abilitiesPath, $$"""{ "races": { {{abilities}} } }""");

        return await BlueprintIndexBuilder.BuildIndexAsync(
            sbpsFirst ? [sbpsPath, ebpsPath, abilitiesPath] : [ebpsPath, sbpsPath, abilitiesPath]);
    }

    private static string Entities(params string[] entities) => $$"""
        "infantry": { {{string.Join(',', entities)}} }
        """;

    private static string Buildings(params string[] buildings) => $$"""
        "buildings": { {{string.Join(',', buildings)}} }
        """;

    private const string TestSquad = "sbps/races/test_race/infantry/";

    [Fact]
    public async Task ProducedSquad_SumsTheLoadoutTimesCount_PlusItsOwnPop()
    {
        var index = await BuildAsync(
            Entities(Entity("rifleman", 40, 0, 0, 4, 1, 1), Entity("officer", 60, 5, 10, 8, 2, 2)) + "," + Buildings(Building("barracks", 3, TestSquad + "squad")),
            Squad("squad", 10, Unit(3, "rifleman") + "," + Unit(1, "officer"), ownPop: 1));

        Assert.Equal(new UnitCost(180, 5, 10, 6, 20, UnitCostSource.Production), index[10].Cost);
    }

    [Fact]
    public async Task ProducedSquad_ValuesStoredPerModelRoundToTheTooltip()
    {
        var index = await BuildAsync(
            Entities(Entity("pioneer", 41.667, 0, 0, 6.66, 1, 1)) + "," + Buildings(Building("hq", 3, TestSquad + "squad")),
            Squad("squad", 10, Unit(3, "pioneer"), ownPop: 1));

        Assert.Equal(new UnitCost(125, 0, 0, 4, 20, UnitCostSource.Production), index[10].Cost);
    }

    [Fact]
    public async Task SpawnerAdjustment_IsPartOfWhatTheBuildingCharges()
    {
        // The real 17-pounder: its truck is 100 MP/10 fuel/4 pop; the building adds the gun.
        var index = await BuildAsync(
            Entities(Entity("truck", 100, 10, 0, 45, 4, 1)) + "," +
            Buildings(Building("platoon", 3, TestSquad + "squad", """{ "manpower": 260, "fuel": 40, "popcap": 12 }""")),
            Squad("squad", 10, Unit(1, "truck")));

        Assert.Equal(new UnitCost(360, 50, 0, 16, 45, UnitCostSource.Production), index[10].Cost);
    }

    [Fact]
    public async Task SquadBuiltInTwoPlaces_AnAdjustmentBeatsABareListing()
    {
        // The real towed Flak 36: 240 MP for the truck alone in one building, plus the gun in the other.
        foreach (var buildings in new[] { ("bare", "adjusted"), ("adjusted", "bare") })
        {
            string Listing(string name, double pbgid) => name == "bare"
                ? Building(name, pbgid, TestSquad + "squad")
                : Building(name, pbgid, TestSquad + "squad", """{ "manpower": 160 }""");

            var index = await BuildAsync(
                Entities(Entity("truck", 240, 0, 0, 45, 4, 1)) + "," + Buildings(Listing(buildings.Item1, 3), Listing(buildings.Item2, 4)),
                Squad("squad", 10, Unit(1, "truck")));

            Assert.Equal(400, index[10].Cost!.Manpower);
        }
    }

    [Fact]
    public async Task SquadBuiltInTwoPlaces_BothAdjusted_TakesTheCheapest()
    {
        var index = await BuildAsync(
            Entities(Entity("man", 100, 0, 0, 10, 2, 1)) + "," + Buildings(
                Building("dear", 3, TestSquad + "squad", """{ "manpower": 20 }"""),
                Building("cheap", 4, TestSquad + "squad", """{ "manpower": -20 }""")),
            Squad("squad", 10, Unit(1, "man")));

        Assert.Equal(80, index[10].Cost!.Manpower);
    }

    [Fact]
    public async Task EntitiesScannedAfterTheSquad_StillCount()
    {
        var index = await BuildAsync(
            Entities(Entity("man", 100, 0, 0, 10, 2, 1)) + "," + Buildings(Building("hq", 3, TestSquad + "squad")),
            Squad("squad", 10, Unit(2, "man")),
            sbpsFirst: true);

        Assert.Equal(200, index[10].Cost!.Manpower);
    }

    [Fact]
    public async Task SquadNoBuildingProduces_IsOnlyAnEstimate_WithNoBuildTime()
    {
        var index = await BuildAsync(Entities(Entity("man", 100, 0, 0, 10, 2, 1)), Squad("squad", 10, Unit(2, "man")));

        Assert.Equal(new UnitCost(200, 0, 0, 4, null, UnitCostSource.Loadout), index[10].Cost);
    }

    [Theory]
    [InlineData("medic", 0)]    // appears for free
    [InlineData("missing", 40)] // loadout points at an entity that is not in the data
    public async Task SquadWithoutARealPrice_HasNoCost(string entity, double manpower)
    {
        var index = await BuildAsync(
            Entities(Entity(entity == "medic" ? "medic" : "other", manpower, 0, 0, 10, 0, 1)),
            Squad("squad", 10, Unit(1, entity)));

        Assert.Null(index[10].Cost);
    }

    [Fact]
    public async Task CallIn_CostsWhatTheAbilityCharges_AndArchetypesAreNotPlayable()
    {
        string Ability(string name, double pbgid) => $$"""
            "{{name}}": { "pbgid": {{pbgid}}, "ability_bag": {
              "cost_to_player": { "manpower": 400, "fuel": 5, "munition": 0, "popcap": 9 },
              "ui_info": { "screen_name": { "locstring": { "value": "1" } } } } }
            """;
        var index = await BuildAsync("", "", $$"""
            "british": {
              "battlegroups": { "polish": { {{Ability("lancer_callin", 20)}} }, "cut": { {{Ability("removed_callin", 21)}} } },
              "archetypes": { {{Ability("template_callin", 22)}} }
            }
            """);

        Assert.Equal(new UnitCost(400, 5, 0, 9, null, UnitCostSource.CallIn), index[20].Cost);
        Assert.Equal("british", index[20].RootRace);
        Assert.Null(index[21].RootRace);
        Assert.Null(index[22].RootRace);
    }

    private static UnitCatalog.Candidate Squad(string tech, string name, UnitCost? cost, string race = "afrika_korps") =>
        new("sbps", race, "infantry", tech, name, "i/x", cost);

    private static UnitCatalog.Candidate CallIn(string tech, string name, int manpower, string root) =>
        new("abilities", null, null, tech, name, null, new UnitCost(manpower, 0, 0, 7, null, UnitCostSource.CallIn), root);

    private static readonly UnitCost Produced = new(300, 0, 0, 7, 25, UnitCostSource.Production);
    private static readonly UnitCost Estimate = new(320, 0, 0, 7, null, UnitCostSource.Loadout);

    [Fact]
    public void Catalog_PrefersTheVariantABuildingProduces_OverAShorterName()
    {
        var squads = UnitCatalog.Squads("AfrikaKorps",
        [
            Squad("gun_free", "Gun Team", new UnitCost(100, 0, 0, 4, null, UnitCostSource.Loadout)),
            Squad("gun_produced_ak", "Gun Team", Produced),
        ]);

        Assert.Equal(Produced, Assert.Single(squads).Cost);
    }

    [Fact]
    public void Catalog_UnitNoBuildingProduces_TakesItsCallInPrice()
    {
        var squads = UnitCatalog.Squads("AfrikaKorps",
        [
            Squad("lancer_ak", "Lancer Section", Estimate),
            CallIn("lancer_callin_ak", "Lancer Section", 400, "afrika_korps"),
        ]);

        Assert.Equal(400, Assert.Single(squads).Cost!.Manpower);
        Assert.Equal(UnitCostSource.CallIn, squads[0].Cost!.Source);
    }

    [Fact]
    public void Catalog_ProducedSquad_KeepsTheBuildingPrice_OverACallIn()
    {
        var squads = UnitCatalog.Squads("AfrikaKorps",
        [
            Squad("grenadier_ak", "Grenadier Squad", Produced),
            CallIn("grenadier_callin_ak", "Grenadier Squad", 999, "afrika_korps"),
        ]);

        Assert.Equal(Produced, Assert.Single(squads).Cost);
    }

    [Fact]
    public void Catalog_IgnoresAnotherFactionsCallIn_WithTheSameName()
    {
        var squads = UnitCatalog.Squads("AfrikaKorps",
        [
            Squad("medical_ak", "Medical Half-track", Estimate),
            CallIn("medical_callin_ger", "Medical Half-track", 260, "german"),
        ]);

        Assert.Equal(Estimate, Assert.Single(squads).Cost);
    }

    [Fact]
    public void Catalog_CallInsThatDisagreeOnThePrice_LeaveTheEstimate()
    {
        var squads = UnitCatalog.Squads("AfrikaKorps",
        [
            Squad("tank_ak", "Tank", Estimate),
            CallIn("tank_a_ak", "Tank", 500, "afrika_korps"),
            CallIn("tank_b_ak", "Tank", 600, "afrika_korps"),
        ]);

        Assert.Equal(Estimate, Assert.Single(squads).Cost);
    }

    [Fact]
    public void Catalog_BritishCallIns_AreFolderedUnderBritish_ButSquadsUnderBritishAfrica()
    {
        var squads = UnitCatalog.Squads("British",
        [
            Squad("lancer_africa_uk", "Lancer Section", Estimate, race: "british_africa"),
            CallIn("lancer_callin_uk", "Lancer Section", 400, "british"),
        ]);

        Assert.Equal(400, Assert.Single(squads).Cost!.Manpower);
    }
}
