namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>
/// Resolves a replay's pbgid values to human-readable unit/building names for a given
/// game patch. Backed by cohstats/coh3-data (MIT) — see CLAUDE.md "Tabela de blueprint IDs"
/// for the source files and per-patch update process.
/// </summary>
public interface IBlueprintNameResolver
{
    Task<BlueprintLookupResult> ResolveAsync(string gamePatch, long pbgid, CancellationToken cancellationToken = default);
}

/// <param name="Name">
/// Localized display name from locstring.json when available; falls back to the
/// blueprint's own technical name from ebps.json/sbps.json (e.g. "polish_cavalry_uk")
/// when no locstring entry exists for this pbgid/patch. Null only if the pbgid isn't
/// found in any scanned coh3-data file at all.
/// </param>
/// <param name="IsExactPatchMatch">
/// MVP always resolves against the latest available coh3-data tag, so this is always
/// false for now — see CLAUDE.md "Tabela de blueprint IDs" / "Fase futura".
/// </param>
/// <param name="CallsInUnit">
/// True when the blueprint is an ability/upgrade that puts a unit on the field (it costs
/// population), e.g. a battlegroup call-in. Such uses count as production alongside BuildSquad.
/// </param>
public sealed record BlueprintLookupResult(
    long Pbgid,
    string? Name,
    string ResolvedFromPatchTag,
    bool IsExactPatchMatch,
    bool CallsInUnit = false);
