using System.Text.Json;
using Coh3Builds.GameData.Replay;

namespace Coh3Builds.GameData.Tests;

public class ReplayDataJsonTests
{
    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthetic-replay.json");

    [Fact]
    public void Deserializes_TopLevelFields_And_Map()
    {
        var json = File.ReadAllText(FixturePath);
        var replay = JsonSerializer.Deserialize<ReplayData>(json)!;

        Assert.Equal(99999, replay.BuildNumber);
        Assert.Equal("01/02/2026 10:00", replay.Timestamp);
        Assert.Equal("Automatch", replay.GameType);
        Assert.Equal(2, replay.Players.Count);
        Assert.Equal("synthetic_map_2p", replay.Map.Slug);
    }

    [Fact]
    public void Deserializes_PlayerFields_IncludingStringTeam()
    {
        var json = File.ReadAllText(FixturePath);
        var replay = JsonSerializer.Deserialize<ReplayData>(json)!;

        var p1 = replay.Players[0];
        Assert.Equal("SyntheticPlayerOne", p1.Name);
        Assert.Equal("First", p1.Team);
        Assert.Single(p1.Messages);
        Assert.Equal("hi", p1.Messages[0].Message);
    }

    [Theory]
    [InlineData(0, "Unknown", 1001L, null, "DCMD_CameraTrack")]
    [InlineData(1, "BuildSquad", 1001L, 500L, null)]
    [InlineData(2, "UseAbility", 1002L, 501L, null)]
    [InlineData(3, "BuildGlobalUpgrade", 1003L, 502L, null)]
    [InlineData(4, "SelectBattlegroup", 111L, null, null)]
    [InlineData(5, "SelectBattlegroupAbility", 112L, null, null)]
    [InlineData(6, "UseBattlegroupAbility", 113L, null, null)]
    public void Deserializes_EachCommandVariant(int index, string expectedKind, long? _, long? expectedSource, string? expectedActionType)
    {
        var json = File.ReadAllText(FixturePath);
        var replay = JsonSerializer.Deserialize<ReplayData>(json)!;

        var command = replay.Players[0].Commands[index];

        Assert.Equal(expectedKind, command.Kind);
        Assert.Equal(expectedSource, command.SourceIdentifier);
        Assert.Equal(expectedActionType, command.ActionType);
    }

    [Fact]
    public void BuildSquad_CarriesExpectedPbgid()
    {
        var json = File.ReadAllText(FixturePath);
        var replay = JsonSerializer.Deserialize<ReplayData>(json)!;

        var buildSquad = replay.Players[0].Commands[1];
        Assert.Equal("BuildSquad", buildSquad.Kind);
        Assert.Equal(1001L, buildSquad.Pbgid);
    }

    [Fact]
    public void Unknown_HasNoPbgid()
    {
        var json = File.ReadAllText(FixturePath);
        var replay = JsonSerializer.Deserialize<ReplayData>(json)!;

        var unknown = replay.Players[0].Commands[0];
        Assert.Equal("Unknown", unknown.Kind);
        Assert.Null(unknown.Pbgid);
        Assert.Equal("DCMD_CameraTrack", unknown.ActionType);
    }

    [Fact]
    public void Deserializes_ShapesSeenInRealReplays_NullsAndTickOnlyCommand()
    {
        // From the game's playback folder: a skirmish (no matchhistory_id) with an AI player
        // (no steam/profile id), a player who never picked a battlegroup, and an AITakeover
        // command that carries only a tick.
        const string json = """
            {
              "version": 48837, "timestamp": "06/08/2026 17:38", "game_type": "Skirmish", "matchhistory_id": null,
              "mod_uuid": "00000000-0000-0000-0000-000000000000",
              "map": { "filename": "data:scenarios\\x\\m", "localized_name_id": "$1", "localized_description_id": "$2" },
              "length": 6721,
              "players": [{
                "name": "CPU", "human": false, "faction": "Wehrmacht", "team": "Second",
                "battlegroup": null, "battlegroup_selected_at": null, "ai_takeover_at": 2,
                "steam_id": null, "profile_id": null, "messages": [],
                "commands": [{ "AITakeover": { "tick": 2 } }]
              }]
            }
            """;

        var replay = JsonSerializer.Deserialize<ReplayData>(json)!;

        Assert.Null(replay.MatchHistoryId);
        Assert.Null(replay.Players[0].SteamId);
        Assert.Null(replay.Players[0].Battlegroup);
        var takeover = Assert.Single(replay.Players[0].Commands);
        Assert.Equal("AITakeover", takeover.Kind);
        Assert.Equal(2u, takeover.Tick);
    }
}
