using System.Text.Json.Serialization;

namespace Coh3Builds.GameData.Replay;

/// <summary>
/// Mirrors the JSON emitted by tools/replay-cli (vault::Replay serialized via serde),
/// validated against a real replay (build 50313) — see CLAUDE.md "Parser de replay".
/// </summary>
public sealed record ReplayData(
    [property: JsonPropertyName("version")] int BuildNumber,
    [property: JsonPropertyName("timestamp")] string Timestamp,
    [property: JsonPropertyName("game_type")] string GameType,
    [property: JsonPropertyName("matchhistory_id")] long? MatchHistoryId,
    [property: JsonPropertyName("mod_uuid")] string ModUuid,
    [property: JsonPropertyName("map")] ReplayMap Map,
    [property: JsonPropertyName("length")] int LengthTicks,
    [property: JsonPropertyName("players")] IReadOnlyList<ReplayPlayer> Players);

public sealed record ReplayMap(
    [property: JsonPropertyName("filename")] string Filename,
    [property: JsonPropertyName("localized_name_id")] string LocalizedNameId,
    [property: JsonPropertyName("localized_description_id")] string LocalizedDescriptionId)
{
    /// <summary>e.g. "data:scenarios\multiplayer\community\wadi_darnah_4p\wadi_darnah_4p" -> "wadi_darnah_4p".</summary>
    public string Slug => Filename.Split('\\', '/').Last();
}

public sealed record ReplayPlayer(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("human")] bool Human,
    [property: JsonPropertyName("faction")] string Faction,
    [property: JsonPropertyName("team")] string Team,
    [property: JsonPropertyName("battlegroup")] long? Battlegroup,
    [property: JsonPropertyName("battlegroup_selected_at")] uint? BattlegroupSelectedAtTick,
    [property: JsonPropertyName("ai_takeover_at")] uint? AiTakeoverAtTick,
    [property: JsonPropertyName("steam_id")] long? SteamId,
    [property: JsonPropertyName("profile_id")] long? ProfileId,
    [property: JsonPropertyName("messages")] IReadOnlyList<ChatMessage> Messages,
    [property: JsonPropertyName("commands")] IReadOnlyList<ReplayCommand> Commands);

public sealed record ChatMessage(
    [property: JsonPropertyName("tick")] uint Tick,
    [property: JsonPropertyName("message")] string Message);

/// <summary>
/// Flattened view of vault's externally-tagged Command enum (JSON shape: a single-key
/// object, e.g. {"BuildSquad": {"tick":186,"index":7,"pbgid":203607,"source_identifier":59153}}).
/// Kind carries the original variant name. Pbgid/SourceIdentifier are null for variants that
/// don't carry them (notably "Unknown", which only has ActionType — see CLAUDE.md).
/// </summary>
[JsonConverter(typeof(ReplayCommandJsonConverter))]
public sealed record ReplayCommand(
    string Kind,
    uint Tick,
    uint Index,
    long? Pbgid,
    long? SourceIdentifier,
    string? ActionType,
    uint? QueueIndex = null);
