namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>
/// Ensures a cohstats/coh3-data file for a given tag is present on disk, downloading it
/// from raw.githubusercontent.com on first use. Not covered by the "no scraping"
/// guardrail in CLAUDE.md — downloading coh3-data is expected/automated; that guardrail
/// is about cohdb.com/coh3stats.com only.
/// </summary>
public sealed class CohDataFileCache
{
    private readonly HttpClient _httpClient;
    private readonly string _cacheRootDirectory;

    public CohDataFileCache(HttpClient httpClient, string cacheRootDirectory)
    {
        _httpClient = httpClient;
        _cacheRootDirectory = cacheRootDirectory;
    }

    public async Task<string> EnsureFileAsync(string tag, string fileName, CancellationToken cancellationToken = default)
    {
        var tagDirectory = Path.Combine(_cacheRootDirectory, tag);
        Directory.CreateDirectory(tagDirectory);
        var localPath = Path.Combine(tagDirectory, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(localPath)!); // fileName may be "locales/en-locstring.json"

        if (File.Exists(localPath))
            return localPath;

        var url = $"https://raw.githubusercontent.com/cohstats/coh3-data/{tag}/data/{fileName}";
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var tempPath = localPath + ".download";
        await using (var fileStream = File.Create(tempPath))
        await using (var httpStream = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            await httpStream.CopyToAsync(fileStream, cancellationToken);
        }

        File.Move(tempPath, localPath);
        return localPath;
    }
}
