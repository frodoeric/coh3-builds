using Coh3Builds.GameData.BlueprintLookup;
using Coh3Builds.GameData.Preprocessing;
using Coh3Builds.GameData.Replay;

namespace Coh3Builds.GameData.Tests;

public class ReplayBuildOrderTests
{
    [Fact]
    public void CancelProduction_PointsAtTheNthItemEverQueuedAtThatBuilding()
    {
        static ReplayCommand Queue(string kind, uint tick, long source) => new(kind, tick, 0, 1, source, null);
        static ReplayCommand Cancel(uint tick, long source, uint queueIndex) => new("CancelProduction", tick, 0, null, source, null, queueIndex);
        var commands = new List<ReplayCommand>
        {
            Queue("BuildSquad", 10, 7),          // 0: item 1 at building 7
            Queue("BuildSquad", 20, 9),          // 1: item 1 at building 9
            Queue("BuildGlobalUpgrade", 30, 7),  // 2: item 2 at building 7 (upgrades count too)
            Queue("BuildSquad", 40, 7),          // 3: item 3 at building 7
            Cancel(45, 7, 3),                    // the latest one
            Queue("BuildSquad", 50, 7),          // 5: item 4
            Queue("BuildSquad", 51, 7),          // 6: item 5
            Cancel(55, 7, 4),                    // the one before the latest
            Cancel(60, 9, 5),                    // past what building 9 queued: ignored
        };

        Assert.Equal([3, 5], ReplayBuildOrder.CancelledQueueItems(commands).Order());
    }

    [Fact]
    public void TheConverter_ReadsQueueIndex()
    {
        var command = System.Text.Json.JsonSerializer.Deserialize<ReplayCommand>(
            """{"CancelProduction":{"tick":100,"index":4,"source_identifier":47654,"queue_index":1}}""")!;

        Assert.Equal(("CancelProduction", 47654L, 1u), (command.Kind, command.SourceIdentifier!.Value, command.QueueIndex!.Value));
    }

    [Fact]
    public void ACancelledAndReplacedBuildingOrder_IsDropped_ButASecondBuildingStays()
    {
        static BuildOrderStep Order(double t, string name) => new(t, "UseAbility", name, 1);
        var steps = new List<BuildOrderStep>
        {
            Order(10, "Construct Section Command Post"),   // cancelled at 26, placed again at 30
            new(20, "BuildSquad", "Royal Engineer Section", 2, true),
            Order(30, "Construct Section Command Post"),
            Order(200, "Construct Field Infirmary"),
            Order(400, "Construct Field Infirmary"),       // a second one, much later: no cancel between
        };

        var kept = ReplayBuildOrder.DropCancelledConstructions(steps, [26]);

        Assert.Equal([20.0, 30, 200, 400], kept.Select(s => s.ApproxTickSeconds));
        Assert.Same(steps, ReplayBuildOrder.DropCancelledConstructions(steps, [])); // nothing cancelled
    }

    private sealed class FakeBlueprintNameResolver(Dictionary<long, string> names, HashSet<long>? callIns = null) : IBlueprintNameResolver
    {
        public Task<BlueprintLookupResult> ResolveAsync(string gamePatch, long pbgid, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BlueprintLookupResult(
                pbgid, names.GetValueOrDefault(pbgid), "v0.0.0-test", IsExactPatchMatch: false,
                CallsInUnit: callIns?.Contains(pbgid) == true));
    }

    private static ReplayPlayer Player(string name, string team, IReadOnlyList<ReplayCommand> commands, bool human = true) =>
        new(name, human, "Americans", team, 1, 1, null, 1, 1, Messages: [], Commands: commands);

    private static ReplayData MakeReplay(int lengthTicks, IReadOnlyList<ReplayCommand> commands, params ReplayPlayer[] others) =>
        new(
            BuildNumber: 1,
            Timestamp: "01/01/2026 00:00",
            GameType: "Automatch",
            MatchHistoryId: 1,
            ModUuid: "mod",
            Map: new ReplayMap("data:scenarios\\x\\test_map_2p\\test_map_2p", "$1", "$2"),
            LengthTicks: lengthTicks,
            Players: [Player("TestPlayer", "First", commands), .. others]);

    private static async Task<IReadOnlyList<BuildOrderStep>> BuildOrderOf(ReplayData replay, IBlueprintNameResolver resolver) =>
        (await ReplayBuildOrder.ReadAsync(replay, resolver)).Players[0].BuildOrder;

    [Fact]
    public async Task ResolvesBuildOrderNames_WithFallback_WhenResolverReturnsNull()
    {
        var replay = MakeReplay(800,
        [
            new ReplayCommand("BuildSquad", 8, 0, 1001, 500, null),
            new ReplayCommand("BuildSquad", 16, 1, 9999, 500, null),
        ]);

        var buildOrder = await BuildOrderOf(replay, new FakeBlueprintNameResolver(new Dictionary<long, string> { [1001] = "Rifleman Squad" }));

        Assert.Equal("Rifleman Squad", buildOrder[0].UnitOrBuildingName);
        Assert.Equal("pbgid:9999", buildOrder[1].UnitOrBuildingName);
    }

    [Fact]
    public async Task ComputesApproxSecondsFromTicks_At8TicksPerSecond()
    {
        var replay = MakeReplay(800, [new ReplayCommand("BuildSquad", 40, 0, 1001, 500, null)]);

        var match = await ReplayBuildOrder.ReadAsync(replay, new FakeBlueprintNameResolver([]));

        Assert.Equal(5.0, match.Players[0].BuildOrder[0].ApproxTickSeconds);
        Assert.Equal(100.0, match.DurationSeconds); // 800 ticks / 8 = 100s
    }

    [Fact]
    public async Task CameraAndCountNoise_AndCommandsWithoutPbgid_AreNotInTheBuildOrder()
    {
        var replay = MakeReplay(800,
        [
            new ReplayCommand("Unknown", 1, 0, null, null, "DCMD_CameraTrack"),
            new ReplayCommand("Unknown", 2, 1, null, null, "DCMD_COUNT"),
            new ReplayCommand("Unknown", 3, 2, null, null, "SCMD_Move"),
            new ReplayCommand("BuildSquad", 8, 3, 1001, 500, null),
        ]);

        var buildOrder = await BuildOrderOf(replay, new FakeBlueprintNameResolver([]));

        Assert.Equal("BuildSquad", Assert.Single(buildOrder).Kind);
    }

    [Fact]
    public async Task AUnitCancelledInTheQueue_IsLeftOut()
    {
        var replay = MakeReplay(800,
        [
            new ReplayCommand("BuildSquad", 8, 0, 1001, 500, null),
            new ReplayCommand("BuildSquad", 16, 1, 1002, 500, null),
            new ReplayCommand("CancelProduction", 20, 2, null, 500, null, 2),
        ]);

        var buildOrder = await BuildOrderOf(replay, new FakeBlueprintNameResolver([]));

        Assert.Equal(1001, Assert.Single(buildOrder).Pbgid);
    }

    [Fact]
    public async Task BattlegroupCallIn_CountsAsUnitProduction()
    {
        const long kriegsmarinerCallIn = 2166818;
        var replay = MakeReplay(800,
        [
            new ReplayCommand("BuildSquad", 8, 0, 1001, 500, null),
            new ReplayCommand("UseBattlegroupAbility", 120, 1, kriegsmarinerCallIn, null, null),
        ]);

        var buildOrder = await BuildOrderOf(replay, new FakeBlueprintNameResolver([], [kriegsmarinerCallIn]));

        Assert.True(buildOrder[1].IsUnitProduction);
    }

    [Fact]
    public async Task NonCallInAbility_IsNotUnitProduction()
    {
        const long flares = 2166788;
        var replay = MakeReplay(800, [new ReplayCommand("UseBattlegroupAbility", 200, 1, flares, null, null)]);

        var buildOrder = await BuildOrderOf(replay, new FakeBlueprintNameResolver([]));

        Assert.False(Assert.Single(buildOrder).IsUnitProduction);
    }

    [Fact]
    public async Task BattlegroupUnlock_IsNamedApart_FromTheCallIn()
    {
        const long unlock = 2166440, callIn = 2166818;
        var replay = MakeReplay(800,
        [
            new ReplayCommand("SelectBattlegroupAbility", 368, 0, unlock, null, null),
            new ReplayCommand("UseBattlegroupAbility", 388, 1, callIn, null, null),
        ]);
        var names = new Dictionary<long, string> { [unlock] = "Kriegsmariner Squad", [callIn] = "Kriegsmariner Squad" };

        var steps = await BuildOrderOf(replay, new FakeBlueprintNameResolver(names, [callIn]));

        Assert.Equal("Battlegroup unlock: Kriegsmariner Squad", steps[0].UnitOrBuildingName);
        Assert.False(steps[0].IsUnitProduction);
        Assert.Equal("Kriegsmariner Squad", steps[1].UnitOrBuildingName);
        Assert.True(steps[1].IsUnitProduction);
    }

    [Fact]
    public async Task ReadAsync_KeepsEveryPlayerInOrder_WithMapAndMode()
    {
        var replay = MakeReplay(800, [],
            Player("Ally", "First", []), Player("Cpu", "Second", [], human: false), Player("Other", "Second", []), Player("Third", "Second", []));

        var match = await ReplayBuildOrder.ReadAsync(replay, new FakeBlueprintNameResolver([]));

        Assert.Equal(["TestPlayer", "Ally", "Cpu", "Other", "Third"], match.Players.Select(p => p.Name));
        Assert.False(match.Players[2].Human);
        Assert.Equal(("test_map_2p", "3v2"), (match.MapSlug, match.Mode));
    }
}
