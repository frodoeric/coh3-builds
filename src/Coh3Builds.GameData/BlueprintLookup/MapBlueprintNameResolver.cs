using System.Text.Json;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>pbgid → (name, calls in a unit), as exported from coh3-data (<see cref="CohDataBlueprintNameResolver.ExportNamesAsync"/>).</summary>
public sealed record BlueprintNameMap(string Tag, IReadOnlyDictionary<long, BlueprintNameMap.Entry> Entries)
{
    /// <param name="CallsInUnit">An ability or upgrade that puts a unit on the field (a battlegroup call-in).</param>
    public sealed record Entry(string Name, bool CallsInUnit);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static BlueprintNameMap FromJson(string json) =>
        JsonSerializer.Deserialize<BlueprintNameMap>(json, Json) ?? throw new InvalidDataException("The blueprint name map is empty.");
}

/// <summary>
/// Resolves pbgids from an exported <see cref="BlueprintNameMap"/> file: same answers as
/// <see cref="CohDataBlueprintNameResolver"/>, without downloading coh3-data (~230 MB) — what the hosted Build site uses
/// to read uploaded replays.
/// </summary>
public sealed class MapBlueprintNameResolver(BlueprintNameMap map) : IBlueprintNameResolver
{
    public static MapBlueprintNameResolver Load(string path) => new(BlueprintNameMap.FromJson(File.ReadAllText(path)));

    public string Tag => map.Tag;

    public Task<BlueprintLookupResult> ResolveAsync(string gamePatch, long pbgid, CancellationToken cancellationToken = default) =>
        Task.FromResult(map.Entries.TryGetValue(pbgid, out var entry)
            ? new BlueprintLookupResult(pbgid, entry.Name, map.Tag, IsExactPatchMatch: false, CallsInUnit: entry.CallsInUnit)
            : new BlueprintLookupResult(pbgid, null, map.Tag, IsExactPatchMatch: false));
}
