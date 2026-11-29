using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coh3Builds.GameData.Replay;

/// <summary>
/// Reads vault's externally-tagged Command enum: a JSON object with exactly one
/// property, whose name is the variant ("BuildSquad", "Unknown", ...) and whose value
/// holds that variant's fields. Writing back out is not needed by this project.
/// </summary>
public sealed class ReplayCommandJsonConverter : JsonConverter<ReplayCommand>
{
    public override ReplayCommand Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;

        var variant = root.EnumerateObject().Single();
        var kind = variant.Name;
        var body = variant.Value;

        var tick = body.GetProperty("tick").GetUInt32();
        // AITakeover carries only a tick (seen in real replays) — index is optional.
        var index = body.TryGetProperty("index", out var indexProp) ? indexProp.GetUInt32() : 0u;
        long? pbgid = body.TryGetProperty("pbgid", out var pbgidProp) ? pbgidProp.GetInt64() : null;
        long? sourceIdentifier = body.TryGetProperty("source_identifier", out var sourceProp) ? sourceProp.GetInt64() : null;
        string? actionType = body.TryGetProperty("action_type", out var actionTypeProp) ? actionTypeProp.GetString() : null;
        // CancelProduction: which item of that building's queue (see ReplayBuildOrder.CancelledQueueItems).
        uint? queueIndex = body.TryGetProperty("queue_index", out var queueProp) ? queueProp.GetUInt32() : null;

        return new ReplayCommand(kind, tick, index, pbgid, sourceIdentifier, actionType, queueIndex);
    }

    public override void Write(Utf8JsonWriter writer, ReplayCommand value, JsonSerializerOptions options)
        => throw new NotSupportedException($"{nameof(ReplayCommand)} serialization is not needed by coh3-builds.");
}
