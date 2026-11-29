using System.Text.Json.Nodes;
using Coh3Builds.GameData.BlueprintLookup;

namespace Coh3Builds.GameData.Tests;

public class UpgradesTests
{
    private static JsonNode Bag(string locId, int manpower, int fuel, double seconds) => JsonNode.Parse($$"""
        { "upgrade_bag": { "ui_info": { "screen_name": { "locstring": { "name": "screen_name", "value": "{{locId}}" } } },
                           "time_cost": { "cost": { "manpower": {{manpower}}, "fuel": {{fuel}}, "munition": 0 }, "time_seconds": {{seconds}} } } }
        """)!;

    [Fact]
    public void Catalog_ReadsTheResearchFolders_BritishAfricaWithBritish_WithoutBuildingsOrPlaceholders()
    {
        var upgrades = new JsonObject
        {
            ["british"] = new JsonObject
            {
                ["research"] = new JsonObject
                {
                    ["barracks"] = new JsonObject { ["grenade_tommy_uk"] = Bag("1", 125, 15, 25), ["rifle_grenade_tommy_uk"] = Bag("1", 100, 15, 25) },
                    ["motor_platoon"] = new JsonObject { ["stuart_squad_unlock_uk"] = Bag("2", 100, 15, 30) },
                },
                ["battlegroups"] = new JsonObject { ["x"] = Bag("9", 0, 0, 0) }, // not research
            },
            ["british_africa"] = new JsonObject
            {
                ["research"] = new JsonObject
                {
                    ["training_center"] = new JsonObject { ["training_center_infantry_uk"] = Bag("3", 125, 30, 25) },
                    ["x"] = new JsonObject { ["placeholder"] = Bag("4", 1, 1, 1), ["base"] = Bag("5", 1, 1, 1), ["no_name"] = Bag("404", 1, 1, 1) },
                },
            },
        };
        var locstrings = new Dictionary<string, string>
        {
            ["1"] = "Grenade Package", ["2"] = "Unlock M3 Stuart Light Tanks", ["3"] = "Infantry Training",
            ["4"] = "!Placeholder", ["5"] = "Field Infirmary", ["9"] = "Battlegroup Thing",
        };

        var catalog = UpgradeCatalog.Read(upgrades, "British", locstrings, ["Field Infirmary"]);

        Assert.Equal(["Infantry Training", "Grenade Package", "Unlock M3 Stuart Light Tanks"], catalog.Select(u => u.Name));
        Assert.Equal(new UpgradeCatalogEntry("Grenade Package", 125, 15, 0, 25), catalog[1]); // the first of two with one name
    }

    [Fact]
    public void ForSquad_ReadsTheSquadsOwnUpgrades_FromItsSquadUpgradeExt()
    {
        var squads = JsonNode.Parse("""
            { "races": { "british_africa": { "infantry": { "tommy_africa_uk": { "extensions": [
                { "squadexts": { "template_reference": { "value": "sbpextensions\\squad_ui_ext" } } },
                { "squadexts": { "template_reference": { "value": "sbpextensions\\squad_upgrade_ext" },
                  "upgrades": [ { "upgrade": { "instance_reference": "upgrade/british_africa/infantry/boys_tommy" } },
                                { "upgrade": { "instance_reference": "upgrade/british_africa/infantry/missing" } } ] } } ] } } } } }
            """)!;
        var upgrades = new JsonObject { ["british_africa"] = new JsonObject { ["infantry"] = new JsonObject { ["boys_tommy"] = Bag("7", 0, 0, 30) } } };
        upgrades["british_africa"]!["infantry"]!["boys_tommy"]!["upgrade_bag"]!["time_cost"]!["cost"]!["munition"] = 50;

        var list = UpgradeCatalog.ForSquad(squads, upgrades, new Dictionary<string, string> { ["7"] = "Boys Anti-tank Rifle Package" },
            "british_africa/infantry/tommy_africa_uk");

        Assert.Equal(new UpgradeCatalogEntry("Boys Anti-tank Rifle Package", 0, 0, 50, 30), Assert.Single(list));
    }
}
