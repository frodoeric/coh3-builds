using Coh3Builds.GameData.BlueprintLookup;

namespace Coh3Builds.GameData.Tests;

public class CohDataBlueprintNameResolverTests
{
    private sealed class FailingTagResolver : ICohDataTagResolver
    {
        public Task<string> GetLatestTagAsync(CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("simulated GitHub outage/rate limit");
    }

    [Fact]
    public async Task ResolveAsync_FallsBackToMostRecentlyCachedTag_WhenGitHubIsUnreachable()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "coh3-builds-test-" + Guid.NewGuid());
        Directory.CreateDirectory(cacheDir);
        try
        {
            File.WriteAllText(
                Path.Combine(cacheDir, "pbgid-map-v6-v1.0.0-1.json"),
                """{"1001": {"TechnicalName": "polish_cavalry_uk", "DisplayName": "Polish Cavalry"}}""");

            var resolver = new CohDataBlueprintNameResolver(
                new FailingTagResolver(), new CohDataFileCache(new HttpClient(), cacheDir), cacheDir);

            var result = await resolver.ResolveAsync("50313", 1001);

            Assert.Equal("Polish Cavalry", result.Name);
            Assert.Equal("v1.0.0-1", result.ResolvedFromPatchTag);
            Assert.False(result.IsExactPatchMatch);
        }
        finally
        {
            Directory.Delete(cacheDir, recursive: true);
        }
    }

    [Fact]
    public async Task ResolveAsync_Throws_WhenGitHubIsUnreachable_AndNoCacheExists()
    {
        var emptyCacheDir = Path.Combine(Path.GetTempPath(), "coh3-builds-test-" + Guid.NewGuid());
        var resolver = new CohDataBlueprintNameResolver(
            new FailingTagResolver(), new CohDataFileCache(new HttpClient(), emptyCacheDir), emptyCacheDir);

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveAsync("50313", 1001));
    }
}
