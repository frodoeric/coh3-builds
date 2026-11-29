using System.Net.Http.Json;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>Resolves which cohstats/coh3-data git tag to use.</summary>
public interface ICohDataTagResolver
{
    Task<string> GetLatestTagAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// MVP policy: always the latest tag — see CLAUDE.md "Tabela de blueprint IDs", simplified
/// decision (no exact-patch resolution by date/build number in this phase).
/// Queries the GitHub tags API and picks the highest (patchVersion, revision) by the
/// repo's "v&lt;patch&gt;-&lt;revision&gt;" tag naming convention.
/// </summary>
public sealed class GitHubCohDataTagResolver : ICohDataTagResolver
{
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _cachedTag;

    public GitHubCohDataTagResolver(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>
    /// Memoized for the lifetime of this instance — GitHub's anonymous API allows only
    /// 60 req/hour per IP, and a resolver is called once per pbgid (dozens per match),
    /// so callers MUST reuse one GitHubCohDataTagResolver instance across a whole run
    /// rather than constructing a new one per lookup.
    /// </summary>
    public async Task<string> GetLatestTagAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedTag is not null)
            return _cachedTag;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_cachedTag is not null)
                return _cachedTag;

            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/cohstats/coh3-data/tags?per_page=100");
            request.Headers.UserAgent.ParseAdd("coh3-builds");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var tags = await response.Content.ReadFromJsonAsync<List<GitHubTag>>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("GitHub tags API returned no content for cohstats/coh3-data.");

            var best = tags
                .Select(t => (t.Name, Parsed: TryParseTag(t.Name)))
                .Where(t => t.Parsed is not null)
                .OrderByDescending(t => t.Parsed!.Value)
                .FirstOrDefault();

            if (best.Name is null)
                throw new InvalidOperationException("Could not find any tag matching 'v<patch>-<revision>' in cohstats/coh3-data.");

            _cachedTag = best.Name;
            return _cachedTag;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static (Version Patch, int Revision)? TryParseTag(string tagName)
    {
        if (!tagName.StartsWith('v'))
            return null;

        var withoutV = tagName[1..];
        var dashIndex = withoutV.LastIndexOf('-');
        if (dashIndex < 0)
            return null;

        var patchPart = withoutV[..dashIndex];
        var revisionPart = withoutV[(dashIndex + 1)..];

        if (!Version.TryParse(patchPart, out var patch) || !int.TryParse(revisionPart, out var revision))
            return null;

        return (patch, revision);
    }

    private sealed record GitHubTag(string Name);
}
