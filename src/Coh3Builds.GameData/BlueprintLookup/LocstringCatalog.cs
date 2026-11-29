using System.Text.Json;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>Flat "id" -> localized text lookup, loaded from coh3-data's locstring.json.</summary>
public static class LocstringCatalog
{
    public static async Task<Dictionary<string, string>> LoadAsync(string locstringJsonPath, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(locstringJsonPath);
        var raw = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(stream, cancellationToken: cancellationToken);
        return raw ?? new Dictionary<string, string>();
    }
}
