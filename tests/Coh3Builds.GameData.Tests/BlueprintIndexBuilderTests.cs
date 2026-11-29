using Coh3Builds.GameData.BlueprintLookup;

namespace Coh3Builds.GameData.Tests;

public class BlueprintIndexBuilderTests
{
    private static string CohDataFixture(string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "CohData", fileName);

    [Fact]
    public async Task BuildIndex_ResolvesScreenName_FromSbps_NestedUnderRaceList()
    {
        var index = await BlueprintIndexBuilder.BuildIndexAsync([CohDataFixture("sbps-sample.json")]);

        var entry = index[1001];
        Assert.Equal("polish_cavalry_uk", entry.TechnicalName);
        Assert.Equal("500001", entry.ScreenNameLocstringId);
    }

    [Fact]
    public async Task BuildIndex_ResolvesScreenName_FromEbps_FlatUnderUiExt()
    {
        var index = await BlueprintIndexBuilder.BuildIndexAsync([CohDataFixture("ebps-sample.json")]);

        var entry = index[2001];
        Assert.Equal("building_mg34_bunker", entry.TechnicalName);
        Assert.Equal("500002", entry.ScreenNameLocstringId);
    }

    [Fact]
    public async Task BuildIndex_PrefersUiExtScreenName_OverReinforceAndVeterancy()
    {
        // Real sbps squads list squad_reinforce_ext ("Reinforce") before squad_ui_ext.
        var index = await BlueprintIndexBuilder.BuildIndexAsync([CohDataFixture("sbps-reinforce-before-ui-sample.json")]);

        Assert.Equal("600002", index[3001].ScreenNameLocstringId);
    }

    [Fact]
    public async Task BuildIndex_ResolvesScreenName_FromUpgradeBag()
    {
        var index = await BlueprintIndexBuilder.BuildIndexAsync([CohDataFixture("upgrade-sample.json")]);

        var entry = index[4001];
        Assert.Equal("kriegsmarine_ak", entry.TechnicalName);
        Assert.Equal("700001", entry.ScreenNameLocstringId);
        Assert.False(entry.CallsInUnit);
    }

    [Fact]
    public async Task BuildIndex_FlagsCallIn_WhenBagCostsPopulation()
    {
        var index = await BlueprintIndexBuilder.BuildIndexAsync([CohDataFixture("upgrade-sample.json")]);

        Assert.True(index[4002].CallsInUnit);
        Assert.Equal("700002", index[4002].ScreenNameLocstringId);
    }

    [Fact]
    public async Task BuildIndex_LeavesScreenNameNull_WhenLocstringValueIsZero()
    {
        var index = await BlueprintIndexBuilder.BuildIndexAsync([CohDataFixture("sbps-sample.json")]);

        var entry = index[1002];
        Assert.Equal("no_locstring_unit", entry.TechnicalName);
        Assert.Null(entry.ScreenNameLocstringId);
    }

    [Fact]
    public async Task BuildIndex_MergesMultipleFiles()
    {
        var index = await BlueprintIndexBuilder.BuildIndexAsync(
            [CohDataFixture("sbps-sample.json"), CohDataFixture("ebps-sample.json")]);

        Assert.Equal(3, index.Count);
        Assert.True(index.ContainsKey(1001));
        Assert.True(index.ContainsKey(2001));
    }

    [Fact]
    public async Task LocstringCatalog_ResolvesDisplayNames_ForBothShapes()
    {
        var locstrings = await LocstringCatalog.LoadAsync(CohDataFixture("locstring-sample.json"));
        var index = await BlueprintIndexBuilder.BuildIndexAsync(
            [CohDataFixture("sbps-sample.json"), CohDataFixture("ebps-sample.json")]);

        Assert.Equal("Polish Cavalry", locstrings[index[1001].ScreenNameLocstringId!]);
        Assert.Equal("MG34 Bunker", locstrings[index[2001].ScreenNameLocstringId!]);

        // Item 4 fallback rule: no locstring entry -> fall back to the technical name.
        var entryWithoutLocstring = index[1002];
        var resolvedName = entryWithoutLocstring.ScreenNameLocstringId is { } id && locstrings.TryGetValue(id, out var text)
            ? text
            : entryWithoutLocstring.TechnicalName;
        Assert.Equal("no_locstring_unit", resolvedName);
    }
}
