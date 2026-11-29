using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Coh3Builds.GameData.BlueprintLookup;
using Coh3Builds.GameData.GameAssets;

namespace Coh3Builds.GameData.Tests;

public class GameAssetsTests
{
    // A 4x4 BC1 texture laid out like CoH3's UI icons (TMAN v6 + one zlib chunk in TDAT).
    private static byte[] SyntheticRrtex()
    {
        var pixels = new MemoryStream();
        var w = new BinaryWriter(pixels);
        w.Write(0); w.Write(4); w.Write(4); w.Write(8);           // mip header: mip 0, 4x4, 8 bytes
        w.Write((ushort)0xF800); w.Write((ushort)0x0000);         // BC1 block: color0 = pure red (565)
        w.Write(0u);                                               // every pixel uses color0
        var uncompressed = pixels.ToArray();

        var zipped = new MemoryStream();
        using (var z = new ZLibStream(zipped, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(uncompressed);
        var compressed = zipped.ToArray();

        var tman = new MemoryStream();
        var t = new BinaryWriter(tman);
        foreach (var value in new[] { 6, 4, 4, 1, 2, 19, 1 })
            t.Write(value);                                        // version, w, h, depth, ?, BC1, mips
        t.Write((byte)0);
        t.Write(1); t.Write(1);                                    // ?, chunk count
        t.Write(uncompressed.Length); t.Write(compressed.Length);

        var tdat = new MemoryStream();
        var d = new BinaryWriter(tdat);
        d.Write(6);
        d.Write(compressed);

        var file = new MemoryStream();
        var f = new BinaryWriter(file);
        f.Write(Encoding.ASCII.GetBytes("Relic Chunky\r\n\x1a\0"));
        foreach (var (id, payload) in new[] { ("DATATMAN", tman.ToArray()), ("DATATDAT", tdat.ToArray()) })
        {
            f.Write(Encoding.ASCII.GetBytes(id));
            f.Write(1); f.Write(payload.Length); f.Write(0);       // version, size, name length
            f.Write(payload);
        }
        return file.ToArray();
    }

    [Fact]
    public void RrtexDecoder_DecodesTmanChunksAndBlockCompression()
    {
        var image = RrtexDecoder.Decode(SyntheticRrtex());

        Assert.Equal(4, image.Width);
        Assert.Equal(4, image.Height);
        Assert.Equal(4 * 4 * 4, image.Rgba.Length);
        Assert.Equal([255, 0, 0, 255], image.Rgba[..4]);
        Assert.Equal([255, 0, 0, 255], image.Rgba[^4..]);
    }

    [Fact]
    public void PngWriter_WritesAValidRgbaPng()
    {
        var png = PngWriter.Encode(2, 1, [255, 0, 0, 255, 0, 0, 255, 128]);

        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Equal(6, png[25]); // RGBA
        // IEND with its well-known CRC closes the file.
        Assert.Equal([(byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82], png[^8..]);
    }

    [Fact]
    public void GameIconStore_WithoutTheGame_ReturnsNull_AndRejectsPathTricks()
    {
        using var store = new GameIconStore(null, Path.Combine(Path.GetTempPath(), "coh3scout-test-icons-" + Guid.NewGuid()));

        Assert.False(store.HasGame);
        Assert.Null(store.GetPng("races/german/infantry/pioneer_ger"));
        Assert.Null(store.GetDataUri("../../secret"));
    }

    [Fact]
    public async Task IndexBuilder_TakesIconFromTheUiExtension_AndRaceCategoryFromThePath()
    {
        const string sbps = """
            { "races": { "afrika_korps": { "infantry": { "panzergrenadier_ak": {
              "pbgid": 77.0,
              "extensions": [
                { "squadexts": { "template_reference": { "value": "sbpextensions\\squad_reinforce_ext" },
                                 "icon_name": "common/orders/reinforce" } },
                { "squadexts": { "template_reference": { "value": "sbpextensions\\squad_ui_ext" },
                                 "race_list": [ { "race_data": { "info": {
                                   "icon_name": "races/afrika_corps/infantry/panzergrenadier_ak",
                                   "screen_name": { "locstring": { "value": "123" } } } } } ] } }
              ] } } } } }
            """;
        var path = Path.Combine(Path.GetTempPath(), $"sbps-{Guid.NewGuid()}", "sbps.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, sbps);

        var entry = (await BlueprintIndexBuilder.BuildIndexAsync([path]))[77];

        Assert.Equal("sbps", entry.Source);
        Assert.Equal("afrika_korps", entry.Race);
        Assert.Equal("infantry", entry.Category);
        Assert.Equal("races/afrika_corps/infantry/panzergrenadier_ak", entry.IconName);
        Assert.Equal("123", entry.ScreenNameLocstringId);
    }

    [Fact]
    public void UnitCatalog_KeepsFieldableMultiplayerSquadsOfTheFaction()
    {
        UnitCatalog.Candidate C(string tech, string? name, string race = "afrika_korps", string category = "infantry", string source = "sbps", string? icon = "i/x") =>
            new(source, race, category, tech, name, icon);

        var squads = UnitCatalog.Squads("AfrikaKorps",
        [
            C("panzergrenadier_ak", "Panzergrenadier Squad"),
            C("panzergrenadier_ak_sp_campaign", "Panzergrenadier Squad"),   // duplicate name, longer tech name
            C("m13_40_ak_sp_gela", "Gela M13", category: "vehicles"),       // single-player variant
            C("stuka_ju87_dive_bomber_ak", "Stuka", category: "aircraft"), // ability call-in, not production
            C("grenadier_ger", "Grenadier Squad", race: "german"),          // other faction
            C("reinforce_helper_ak", "Reinforce"),                          // helper squad
            C("no_icon_ak", "No Icon", icon: null),
            C("panzergrenadier_ak_entity", "Panzergrenadier", source: "ebps"),
            C("pak_38_ak", "Pak 38 Anti-tank Gun Team", category: "team_weapons"),
        ]);

        Assert.Equal(["Panzergrenadier Squad", "Pak 38 Anti-tank Gun Team"], squads.Select(s => s.Name));
        Assert.Empty(UnitCatalog.Squads("UnknownFaction", [C("x", "X")]));
    }

    [Fact]
    public void UnitCatalog_British_UsesTheMultiplayerFolder_AndSkipsPlaceholdersAndEmplacements()
    {
        UnitCatalog.Candidate C(string tech, string name, string race = "british_africa", string icon = "races/british/vehicles/x") =>
            new("sbps", race, "vehicles", tech, name, icon);

        var squads = UnitCatalog.Squads("British",
        [
            C("sherman_firefly_africa_uk", "Sherman VC Firefly Tank Destroyer"),
            C("sherman_firefly_uk", "M4A4 Sherman Firefly Medium Tank", race: "british"),
            C("churchill_arv_africa_uk", "!Churchill ARV"),
            C("hoff_player_valentine_command_uk", "Valentine II Medium Command Tank"), // other game mode
            C("hmg_nest_africa_uk", "HMG Nest", icon: "races/british/buildings/base_defense_africa_uk"),
        ]);

        Assert.Equal(["Sherman VC Firefly Tank Destroyer"], squads.Select(s => s.Name));
    }
}
