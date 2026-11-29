using Coh3Builds.GameData.BlueprintLookup;

namespace Coh3Builds.GameData.Tests;

public class BuildingsTests
{
    private static UnitCatalog.Candidate Entry(string source, string race, string technical, string name) =>
        new(source, race, null, technical, name, null);

    [Fact]
    public void Buildings_AreTheFactionsConstructAbilitiesAndBunkers_WithoutThePrefix()
    {
        var index = new[]
        {
            Entry("abilities", "american", "auto_build_barracks", "Construct Barracks"),
            Entry("abilities", "american", "auto_build_motor_pool", "Construct Motor Pool"),
            Entry("abilities", "american", "hoff_auto_build_barracks", "Construct Barracks Campaign"), // single player
            Entry("abilities", "german", "autobuild_panzer_armory", "Construct Panzer Kompanie"),       // other faction
            Entry("upgrade", "german", "mg42_bunker_ger", "MG 42 Bunker"),
            Entry("sbps", "german", "mg42_bunker_ger", "MG 42 Bunker"),                                 // the squad, not the order
        };

        Assert.Equal(["Barracks", "Motor Pool"], UnitCatalog.Buildings("Americans", index));
        Assert.Equal(["MG 42 Bunker", "Panzer Kompanie"], UnitCatalog.Buildings("Wehrmacht", index));
    }

    [Fact]
    public void BuildingIcons_AreTheConstructButtons_PreferringTheFactionFolder()
    {
        var index = new UnitCatalog.Candidate[]
        {
            new("abilities", "british_africa", null, "auto_build_barracks_africa_uk", "Construct Section Command Post", "races/british/buildings/barracks_africa_uk"),
            new("abilities", "afrika_korps", null, "autobuild_heavy_weapon_support", "Construct Panzerarmee Kommand", "common/buildings/icons/panzer_armory_ger"),
            new("abilities", "afrika_korps", null, "autobuild_panzer_support", "Construct Panzerarmee Kommand", "races/afrika_corps/buildings/panzer_kompanie_ak"),
            new("abilities", "afrika_korps", null, "autobuild_mechanized_support", "Construct Mechanized Kompanie", null),
        };

        Assert.Equal("races/british/buildings/barracks_africa_uk", UnitCatalog.BuildingIcons("British", index)["Section Command Post"]);
        var dak = UnitCatalog.BuildingIcons("AfrikaKorps", index);
        Assert.Equal("races/afrika_corps/buildings/panzer_kompanie_ak", dak["Panzerarmee Kommand"]);
        Assert.False(dak.ContainsKey("Mechanized Kompanie"));
    }

    [Fact]
    public async Task Index_ReadsTheIconOfAbilitiesAndUpgradesFromTheirUiInfo()
    {
        var path = Path.Combine(Path.GetTempPath(), $"abilities-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """
            { "races": { "british_africa": { "auto_build": { "auto_build_barracks_africa_uk": {
                "pbgid": 1,
                "ability_bag": { "ui_info": { "icon_name": "races/british/buildings/barracks_africa_uk",
                  "screen_name": { "locstring": { "name": "screen_name", "value": "11156544" } } } } } } } } }
            """);
        try
        {
            var index = await BlueprintIndexBuilder.BuildIndexAsync([path]);
            Assert.Equal("races/british/buildings/barracks_africa_uk", index[1].IconName);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
