using System.Text.Json.Nodes;
using Coh3Builds.GameData.BlueprintLookup;

namespace Coh3Builds.GameData.Tests;

public class BattlegroupCatalogTests
{
    private static string Present(string id, bool present = true) => $$"""
        { "required": { "template_reference": { "value": "requirements\\required_player_upgrade" }, "is_present": "{{(present ? "True" : "False")}}",
          "reason": "usage", "upgrade_name": { "instance_reference": "upgrade/afrika_korps/battlegroups/navy/{{id}}" } } }
        """;

    private static string Unlock(string id, int cost, params string[] requirements) => $$"""
        "{{id}}": { "pbgid": 1.0, "upgrade_bag": {
          "ui_position": { "ui_position_row": 1.0 },
          "ui_info": { "screen_name": { "locstring": { "value": "{{id}}" } }, "help_text": { "locstring": { "value": "help" } } },
          "requirements": [
            { "required": { "template_reference": { "value": "requirements\\required_player_resources" }, "resource": { "command": {{cost}}.0 } } },
            {{string.Join(",", requirements)}}
          ] } }
        """;

    private const string AnyOfSailors = """
        { "required": { "template_reference": { "value": "requirements\\required_any_in_list" }, "requirements": [ { "requirement": {
          "template_reference": { "value": "requirements\\required_player_upgrade" }, "is_present": "True",
          "upgrade_name": { "instance_reference": "upgrade/afrika_korps/battlegroups/navy/sailors" } } } ] } }
        """;

    // Shaped like the Kriegsmarine tree: a free squad, then two exclusive choices that need it.
    private static string Upgrades => $$"""
        { "afrika_korps": { "battlegroups": {
          "navy": {
            "navy_ak": { "pbgid": 1.0, "upgrade_bag": { "ui_position": { "ui_position_row": -1.0 },
              "ui_info": { "screen_name": { "locstring": { "value": "root" } } },
              "requirements": [ { "required": { "template_reference": { "value": "requirements\\required_is_equipped_army_techtree_unlock" } } } ] } },
            {{Unlock("sailors", 0, Present("navy_ak"), Present("bombs", false))}},
            {{Unlock("flares", 1, Present("navy_ak"), Present("bombs", false), Present("flares", false), AnyOfSailors)}},
            {{Unlock("bombs", 3, Present("navy_ak"), Present("sailors"), Present("flares", false), Present("bombs", false))}},
            "buffs": { "sailor_buff": { "pbgid": 2.0, "upgrade_bag": { "requirements": [] } } }
          } } } }
        """;

    private static readonly Dictionary<string, string> Locstrings = new()
    {
        ["root"] = "Navy Battlegroup", ["sailors"] = "Sailor Squad", ["flares"] = "Flares", ["bombs"] = "Bombs",
        ["help"] = "Fires %1% shells.\\nVery loud.",
    };

    private const string Abilities = """
        { "races": { "afrika_korps": { "battlegroups": { "navy": { "call_sailors": { "pbgid": 3.0 }, "fire_flares": { "pbgid": 4.0 } } } } } }
        """;

    private const string Squads = """
        { "races": { "afrika_korps": { "vehicles": {
          "gunboat_ak": { "pbgid": 5.0, "extensions": [ { "requirements": [ { "required": {
            "template_reference": { "value": "requirements\\required_player_upgrade" }, "is_present": "True", "reason": "usage_and_display",
            "upgrade_name": { "instance_reference": "upgrade/afrika_korps/battlegroups/navy/bombs" } } } ] } ] },
          "truck_ak": { "pbgid": 6.0, "extensions": [ { "modifier": { "required": {
            "template_reference": { "value": "requirements\\required_player_upgrade" }, "is_present": "True", "reason": "usage",
            "upgrade_name": { "instance_reference": "upgrade/afrika_korps/battlegroups/navy/sailors" } } } } ] }
        } } } }
        """;

    private static Battlegroup Navy() => BattlegroupCatalog.Read(
            JsonNode.Parse(Upgrades)!, JsonNode.Parse(Abilities)!, JsonNode.Parse(Squads)!, "AfrikaKorps", Locstrings,
            ability => ability == "call_sailors" ? "Sailor Squad" : null,
            squad => squad == "gunboat_ak" ? "Gunboat" : squad == "truck_ak" ? "Truck" : null)
        .Single();

    [Theory]
    [InlineData("""{ "races": { "afrika_korps": { "navy": { "pbgid": 1.0 } } } }""", true)]
    [InlineData("""{ "races": { "afrika_korps": { "kriegsmarine": { "pbgid": 1.0 } } } }""", false)] // a tree players cannot pick
    [InlineData(null, true)]                                                                        // no battlegroup.json: all stay
    public void Read_MarksWhatPlayersCanPick_FromBattlegroupJson(string? multiplayer, bool pickable)
    {
        var navy = BattlegroupCatalog.Read(
                JsonNode.Parse(Upgrades)!, JsonNode.Parse(Abilities)!, JsonNode.Parse(Squads)!, "AfrikaKorps", Locstrings,
                _ => null, _ => null, multiplayer: multiplayer is null ? null : JsonNode.Parse(multiplayer))
            .Single();

        Assert.Equal(pickable, navy.InMultiplayer);
    }

    [Fact]
    public void Read_TakesCostsPrerequisitesAndExclusions_FromTheTree()
    {
        var navy = Navy();

        Assert.Equal("Navy Battlegroup", navy.Name);
        Assert.Equal(["Sailor Squad", "Flares", "Bombs"], navy.Unlocks.Select(u => u.Name)); // no root, no buffs

        var sailors = navy.Unlocks[0];
        Assert.Equal(0, sailors.CommandPoints);
        Assert.Empty(sailors.Excludes);                       // blocked by Bombs only because Bombs needs it
        Assert.Equal("Fires X shells. Very loud.", sailors.Effect);

        var flares = navy.Unlocks[1];
        Assert.Equal(1, flares.CommandPoints);
        Assert.Equal(["Sailor Squad"], flares.RequiresAnyOf);
        Assert.Equal(["Bombs"], flares.Excludes);

        var bombs = navy.Unlocks[2];
        Assert.Equal(["Sailor Squad"], bombs.Requires);
        Assert.Equal(["Flares"], bombs.Excludes);
    }

    [Fact]
    public void Read_GatedUnits_AreCallInsAndProductionUnlocks_NotModifiers()
    {
        Assert.Equal(["Sailor Squad", "Gunboat"], Navy().GatedUnits);
    }

    [Theory]
    [InlineData("navy")]
    [InlineData("Navy")]
    [InlineData("navy battlegroup")]
    public void Find_MatchesTheFolderOrTheName(string name) =>
        Assert.Equal("navy", BattlegroupCatalog.Find([Navy()], name)?.Id);

    [Fact]
    public void Find_UnknownName_IsNull() => Assert.Null(BattlegroupCatalog.Find([Navy()], "air force"));

    [Fact]
    public void UnitsWith_DropsOnlyWhatOtherBattlegroupsGive()
    {
        UnitCatalogEntry U(string name) => new(name, "infantry", "i");
        var other = new Battlegroup("italian", "Italian", "AfrikaKorps", [], ["Bersaglieri Squad", "Semovente"]);

        var units = BattlegroupCatalog.UnitsWith([U("Sailor Squad"), U("Bersaglieri Squad"), U("Semovente"), U("MG34 Team")], Navy(), [Navy(), other]);

        Assert.Equal(["Sailor Squad", "MG34 Team"], units.Select(u => u.Name));
    }

    [Fact]
    public void UnitsWith_KeepsABuildingProducedSquad_ThatAnotherBattlegroupAlsoCallsIn()
    {
        // The Canadian Shock calls in Royal Engineers, which the Section Command Post produces for everyone;
        // the Semovente is produced by a building only with the Italian battlegroup's upgrade.
        var produced = new UnitCost(210, 0, 0, 4, 20, "production");
        UnitCatalogEntry U(string name) => new(name, "infantry", "i", produced);
        var canadian = new Battlegroup("canadian", "Canadian", "British", [], ["Royal Engineer Section"],
            [new BattlegroupCallIn("Engineer Call-in", "Royal Engineer Section", null, null)]);
        var italian = new Battlegroup("italian", "Italian", "AfrikaKorps", [], ["Semovente"], ProductionGated: ["Semovente"]);

        var units = BattlegroupCatalog.UnitsWith([U("Royal Engineer Section"), U("Semovente"), U("Sailor Squad")], Navy(), [Navy(), canadian, italian]);

        Assert.Equal(["Royal Engineer Section", "Sailor Squad"], units.Select(u => u.Name));
    }

    [Fact]
    public void CallIns_AreMatchedToTheSquadTheyBring_AndGiveItTheirCost()
    {
        // Like the Towed ML 4.2-inch Heavy Mortar: the ability brings the gun and the truck that tows it.
        const string abilities = """
            { "races": { "afrika_korps": { "battlegroups": { "navy": {
              "bombs": { "pbgid": 7.0, "spawn": [
                { "squad": { "instance_reference": "sbps/races/afrika_corps/vehicles/truck_ak" } },
                { "squad": { "instance_reference": "sbps/races/afrika_corps/team_weapons/heavy_gun_ak" } } ] } } } } } }
            """;
        var callInCost = new UnitCost(400, 20, 0, 13, null, "callIn");
        var navy = BattlegroupCatalog.Read(
                JsonNode.Parse(Upgrades)!, JsonNode.Parse(abilities)!, JsonNode.Parse(Squads)!, "AfrikaKorps", Locstrings,
                ability => ability == "bombs" ? "Towed Heavy Gun" : null,
                squad => squad switch { "heavy_gun_ak" => "Heavy Gun Team", "truck_ak" => "Truck", _ => null },
                ability => ability == "bombs" ? callInCost : null)
            .Single();

        var callIn = Assert.Single(navy.CallIns);
        Assert.Equal(new BattlegroupCallIn("Towed Heavy Gun", "Heavy Gun Team", callInCost, "Bombs"), callIn);
        Assert.Contains("Heavy Gun Team", navy.GatedUnits);
        Assert.Equal("Heavy Gun Team", BattlegroupForPrompt.From(navy).Unlocks.Single(u => u.Name == "Bombs").CallsIn);
        Assert.Null(BattlegroupForPrompt.From(navy).Unlocks.Single(u => u.Name == "Flares").CallsIn);

        // The catalog only had an estimate (no building produces it); the call-in's cost replaces it.
        var estimate = new UnitCost(270, 0, 0, 8, null, "loadout");
        var units = BattlegroupCatalog.UnitsWith([new UnitCatalogEntry("Heavy Gun Team", "team_weapons", "i", estimate)], navy, [navy]);
        Assert.Equal(callInCost, units.Single().Cost);
    }

    [Fact]
    public void Legal_KeepsOnlyWhatTheGameAllows_InOrder()
    {
        // Bombs before its prerequisite is dropped; Flares comes after the second Bombs, which excludes it.
        var names = new[] { "Bombs", "Sailor Squad", "Imaginary", "Bombs", "Flares" };

        Assert.Equal(["Sailor Squad", "Bombs"], BattlegroupCatalog.Legal(names, Navy()).Select(u => u.Name));
    }
}
