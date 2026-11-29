using Coh3Builds.GameData.Parsing;

namespace Coh3Builds.GameData.Tests;

public class SubprocessReplayParserTests
{
    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthetic-replay.json");

    [Fact]
    public async Task ParseAsync_ThrowsFileNotFound_WhenRecFileMissing()
    {
        var parser = new SubprocessReplayParser("cmd.exe");

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => parser.ParseAsync(Path.Combine(AppContext.BaseDirectory, "does-not-exist.rec")));
    }

    [Fact]
    public async Task ParseAsync_Throws_WhenExecutableDoesNotExist()
    {
        var parser = new SubprocessReplayParser(Path.Combine(AppContext.BaseDirectory, "no-such-replay-cli.exe"));

        // Any existing path is fine here: starting the process itself fails first.
        await Assert.ThrowsAnyAsync<Exception>(() => parser.ParseAsync(FixturePath));
    }

    /// <summary>
    /// True end-to-end smoke test against the real compiled binary and a real replay.
    /// Both are developer-local (replays/*.rec is gitignored, replay-cli is built with
    /// "cargo build --release" and not committed), so this test no-ops when either is
    /// missing instead of failing a fresh checkout/CI run.
    /// </summary>
    [Fact]
    public async Task ParseAsync_ParsesRealReplay_WhenLocalToolAndReplayArePresent()
    {
        var repoRoot = FindRepoRoot();
        var replayCliPath = Path.Combine(repoRoot, "tools", "replay-cli", "target", "release", "replay-cli.exe");
        var realReplayPath = Path.Combine(repoRoot, "replays", "defeated.rec");

        if (!File.Exists(replayCliPath) || !File.Exists(realReplayPath))
            return;

        var parser = new SubprocessReplayParser(replayCliPath);
        var replay = await parser.ParseAsync(realReplayPath);

        Assert.Equal(50313, replay.BuildNumber);
        Assert.Equal(4, replay.Players.Count);
        Assert.Equal("wadi_darnah_4p", replay.Map.Slug);
        Assert.Contains(replay.Players, p => p.Commands.Any(c => c.Kind == "BuildSquad"));
    }

    /// <summary>
    /// CLAUDE.md verification item: "a corrupted .rec must not break the pipeline —
    /// it must degrade to partial metadata" (here: a clean, catchable failure for that
    /// one file, not a crash). Uses the real replay-cli.exe; no-ops if it isn't built
    /// locally, same reasoning as the smoke test above.
    /// </summary>
    [Fact]
    public async Task ParseAsync_ThrowsReplayParseException_ForCorruptedReplay_InsteadOfCrashing()
    {
        var repoRoot = FindRepoRoot();
        var replayCliPath = Path.Combine(repoRoot, "tools", "replay-cli", "target", "release", "replay-cli.exe");
        if (!File.Exists(replayCliPath))
            return;

        var corruptedPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "corrupted-replay-fixture.dat");
        var parser = new SubprocessReplayParser(replayCliPath);

        await Assert.ThrowsAsync<ReplayParseException>(() => parser.ParseAsync(corruptedPath));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Coh3Builds.sln")))
            dir = dir.Parent;

        return dir?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate repo root (Coh3Builds.sln) from test output directory.");
    }
}
