using System.Text.Json;
using System.Text.Json.Nodes;

namespace Coh3Builds.GameData.BlueprintLookup;

/// <summary>
/// IBlueprintNameResolver backed by cohstats/coh3-data (MIT). See CLAUDE.md "Tabela de
/// blueprint IDs": MVP always resolves against the latest available tag
/// (IsExactPatchMatch is always false for now). Scans ebps.json + sbps.json (units/
/// buildings) and upgrade.json + abilities.json (BuildGlobalUpgrade, SelectBattlegroup(Ability)
/// — battlegroup picks are upgrades — UseAbility, UseBattlegroupAbility). Display names come
/// from locales/en-locstring.json (~4x larger than the root locstring.json, which misses most
/// battlegroup strings), with the root locstring.json as fallback.
/// </summary>
public sealed class CohDataBlueprintNameResolver : IBlueprintNameResolver, IUnitCatalog
{
    private static readonly string[] DefaultDataFiles = ["ebps.json", "sbps.json", "upgrade.json", "abilities.json"];
    private static readonly string[] LocstringFiles = ["locales/en-locstring.json", "locstring.json"];

    // Bump whenever the scan/merge rules change, so stale flattened maps from older
    // builds of this code are never reused (v1 picked squad_reinforce_ext's "Reinforce";
    // v2 had no CallsInUnit; v3 had no source/race/category/icon for the unit catalog; v4 had no unit costs;
    // v5 had no icons for abilities/upgrades, so buildings had none).
    private const string FlattenedCachePrefix = "pbgid-map-v6-";

    private readonly ICohDataTagResolver _tagResolver;
    private readonly CohDataFileCache _fileCache;
    private readonly string _flattenedCacheDirectory;
    private readonly IReadOnlyList<string> _dataFiles;

    private Dictionary<long, FlattenedEntry>? _loadedIndex;
    private string? _loadedTag;
    private (JsonNode Upgrades, JsonNode Abilities, JsonNode Squads, Dictionary<string, string> Locstrings)? _battlegroupData;

    public CohDataBlueprintNameResolver(
        ICohDataTagResolver tagResolver,
        CohDataFileCache fileCache,
        string flattenedCacheDirectory,
        IReadOnlyList<string>? dataFiles = null)
    {
        _tagResolver = tagResolver;
        _fileCache = fileCache;
        _flattenedCacheDirectory = flattenedCacheDirectory;
        _dataFiles = dataFiles ?? DefaultDataFiles;
    }

    public async Task<BlueprintLookupResult> ResolveAsync(string gamePatch, long pbgid, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);
        var found = _loadedIndex!.TryGetValue(pbgid, out var entry);
        var name = found ? entry!.DisplayName ?? entry.TechnicalName : null;

        return new BlueprintLookupResult(pbgid, name, _loadedTag, IsExactPatchMatch: false, CallsInUnit: found && entry!.CallsInUnit);
    }

    /// <summary>
    /// Every pbgid with what <see cref="ResolveAsync"/> gives for it (name, call-in), and the coh3-data tag: what a host
    /// without coh3-data needs to read replays (<see cref="MapBlueprintNameResolver"/>).
    /// </summary>
    public async Task<BlueprintNameMap> ExportNamesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);
        return new BlueprintNameMap(_loadedTag!, _loadedIndex!.ToDictionary(
            kv => kv.Key,
            kv => new BlueprintNameMap.Entry(kv.Value.DisplayName ?? kv.Value.TechnicalName, kv.Value.CallsInUnit)));
    }

    public async Task<IReadOnlyList<UnitCatalogEntry>> ListSquadsAsync(string faction, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);
        var squads = UnitCatalog.Squads(faction, _loadedIndex!.Values.Select(e =>
            new UnitCatalog.Candidate(e.Source, e.Race, e.Category, e.TechnicalName, e.DisplayName, e.IconName, e.Cost, e.RootRace)));
        // What each squad can be equipped with (Boys, Thompsons...), so a build can say when.
        _battlegroupData ??= await LoadBattlegroupDataAsync(cancellationToken);
        var (upgrades, _, sbps, locstrings) = _battlegroupData.Value;
        return squads.Select(s => s.Blueprint is { } blueprint && UpgradeCatalog.ForSquad(sbps, upgrades, locstrings, blueprint) is { Count: > 0 } list
            ? s with { Upgrades = list }
            : s).ToList();
    }

    /// <summary>The faction's base buildings and bunkers (<see cref="UnitCatalog.Buildings"/>).</summary>
    public async Task<IReadOnlyList<string>> ListBuildingsAsync(string faction, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);
        return UnitCatalog.Buildings(faction, _loadedIndex!.Values.Select(e =>
            new UnitCatalog.Candidate(e.Source, e.Race, e.Category, e.TechnicalName, e.DisplayName, e.IconName, e.Cost, e.RootRace)));
    }

    /// <summary>Each base building's icon in the game's UI.sga, by the name <see cref="ListBuildingsAsync"/> gives it.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ListBuildingIconsAsync(string faction, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);
        return UnitCatalog.BuildingIcons(faction, _loadedIndex!.Values.Select(e =>
            new UnitCatalog.Candidate(e.Source, e.Race, e.Category, e.TechnicalName, e.DisplayName, e.IconName, e.Cost, e.RootRace)));
    }

    /// <summary>The faction's global upgrades researched at buildings (<see cref="UpgradeCatalog"/>), with cost and time.</summary>
    public async Task<IReadOnlyList<UpgradeCatalogEntry>> ListUpgradesAsync(string faction, CancellationToken cancellationToken = default)
    {
        var buildings = await ListBuildingsAsync(faction, cancellationToken);
        _battlegroupData ??= await LoadBattlegroupDataAsync(cancellationToken);
        var (upgrades, _, _, locstrings) = _battlegroupData.Value;
        return UpgradeCatalog.Read(upgrades, faction, locstrings, buildings);
    }

    /// <summary>The faction's battlegroups with their trees, read from the raw coh3-data files.</summary>
    public async Task<IReadOnlyList<Battlegroup>> ListBattlegroupsAsync(string faction, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);
        _battlegroupData ??= await LoadBattlegroupDataAsync(cancellationToken);
        var callIns = _loadedIndex!.Values
            .Where(e => e.Source == "abilities" && e.CallsInUnit && e.DisplayName is not null)
            .GroupBy(e => e.TechnicalName)
            .ToDictionary(g => g.Key, g => g.First().DisplayName!);
        var squadNames = _loadedIndex.Values
            .Where(e => e.Source == "sbps" && e.DisplayName is not null)
            .GroupBy(e => e.TechnicalName)
            .ToDictionary(g => g.Key, g => g.First().DisplayName!);
        var callInCosts = _loadedIndex.Values
            .Where(e => e.Source == "abilities" && e.CallsInUnit && e.Cost is not null)
            .GroupBy(e => e.TechnicalName)
            .ToDictionary(g => g.Key, g => g.First().Cost);
        var (upgrades, abilities, squads, locstrings) = _battlegroupData.Value;
        return BattlegroupCatalog.Read(upgrades, abilities, squads, faction, locstrings, callIns.GetValueOrDefault, squadNames.GetValueOrDefault,
            callInCosts.GetValueOrDefault, await MultiplayerBattlegroupsAsync(cancellationToken));
    }

    private bool _multiplayerLoaded;
    private JsonNode? _multiplayer;

    // battlegroup.json lists the battlegroups players can pick; upgrade.json also has unreleased trees. Without it
    // (download failed), every tree stays pickable, as before.
    private async Task<JsonNode?> MultiplayerBattlegroupsAsync(CancellationToken cancellationToken)
    {
        if (_multiplayerLoaded)
            return _multiplayer;
        try
        {
            await using var stream = File.OpenRead(await _fileCache.EnsureFileAsync(_loadedTag!, "battlegroup.json", cancellationToken));
            _multiplayer = await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine($"battlegroup.json unavailable ({e.GetType().Name}): every battlegroup tree is listed.");
        }
        _multiplayerLoaded = true;
        return _multiplayer;
    }

    private async Task<(JsonNode Upgrades, JsonNode Abilities, JsonNode Squads, Dictionary<string, string> Locstrings)> LoadBattlegroupDataAsync(CancellationToken cancellationToken)
    {
        async Task<JsonNode> Load(string file)
        {
            await using var stream = File.OpenRead(await _fileCache.EnsureFileAsync(_loadedTag!, file, cancellationToken));
            return await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken)
                ?? throw new InvalidDataException($"{file} is empty.");
        }

        var locstrings = new Dictionary<string, string>();
        foreach (var fileName in LocstringFiles)
        {
            var catalog = await LocstringCatalog.LoadAsync(await _fileCache.EnsureFileAsync(_loadedTag!, fileName, cancellationToken), cancellationToken);
            foreach (var (id, text) in catalog)
                locstrings.TryAdd(id, text);
        }
        return (await Load("upgrade.json"), await Load("abilities.json"), await Load("sbps.json"), locstrings);
    }

    // Tag resolution (network or fallback) happens at most once per resolver instance —
    // callers must reuse one instance across a whole run; otherwise a GitHub outage/rate-limit
    // would be hit, and the fallback warning logged, once per pbgid instead of once per run.
    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loadedTag is not null)
            return;
        var tag = await ResolveTagAsync(cancellationToken);
        _loadedIndex = await LoadOrBuildFlattenedIndexAsync(tag, cancellationToken);
        _loadedTag = tag;
    }

    private async Task<string> ResolveTagAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _tagResolver.GetLatestTagAsync(cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            var fallbackTag = TryFindMostRecentlyCachedTag();
            if (fallbackTag is null)
            {
                throw new InvalidOperationException(
                    "Could not resolve the latest coh3-data tag (GitHub unavailable/rate-limited) " +
                    "and there is no local cache from a previous run to fall back to.", ex);
            }

            Console.Error.WriteLine(
                $"[WARNING] GitHub unavailable while resolving the latest coh3-data tag ({ex.Message}); " +
                $"using the most recent locally cached tag: {fallbackTag}. Names may be outdated.");
            return fallbackTag;
        }
    }

    private async Task<Dictionary<long, FlattenedEntry>> LoadOrBuildFlattenedIndexAsync(string tag, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_flattenedCacheDirectory);
        var flattenedPath = Path.Combine(_flattenedCacheDirectory, $"{FlattenedCachePrefix}{tag}.json");

        if (File.Exists(flattenedPath))
        {
            await using var cacheStream = File.OpenRead(flattenedPath);
            var cached = await JsonSerializer.DeserializeAsync<Dictionary<long, FlattenedEntry>>(cacheStream, cancellationToken: cancellationToken);
            if (cached is not null)
                return cached;
        }

        var localFilePaths = new List<string>();
        foreach (var fileName in _dataFiles)
            localFilePaths.Add(await _fileCache.EnsureFileAsync(tag, fileName, cancellationToken));

        var rawIndex = await BlueprintIndexBuilder.BuildIndexAsync(localFilePaths, cancellationToken);

        var locstrings = new Dictionary<string, string>();
        foreach (var fileName in LocstringFiles)
        {
            var catalog = await LocstringCatalog.LoadAsync(await _fileCache.EnsureFileAsync(tag, fileName, cancellationToken), cancellationToken);
            foreach (var (id, text) in catalog)
                locstrings.TryAdd(id, text);
        }

        var flattened = rawIndex.ToDictionary(
            kvp => kvp.Key,
            kvp => new FlattenedEntry(
                kvp.Value.TechnicalName,
                kvp.Value.ScreenNameLocstringId is { } id && locstrings.TryGetValue(id, out var text) ? text : null,
                kvp.Value.CallsInUnit,
                kvp.Value.Source,
                kvp.Value.Race,
                kvp.Value.Category,
                kvp.Value.IconName,
                kvp.Value.Cost,
                kvp.Value.RootRace));

        await using var writeStream = File.Create(flattenedPath);
        await JsonSerializer.SerializeAsync(writeStream, flattened, cancellationToken: cancellationToken);

        return flattened;
    }

    private string? TryFindMostRecentlyCachedTag()
    {
        if (!Directory.Exists(_flattenedCacheDirectory))
            return null;

        var mostRecentFile = Directory.GetFiles(_flattenedCacheDirectory, $"{FlattenedCachePrefix}*.json")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        if (mostRecentFile is null)
            return null;

        var fileName = Path.GetFileNameWithoutExtension(mostRecentFile);
        return fileName.StartsWith(FlattenedCachePrefix, StringComparison.Ordinal) ? fileName[FlattenedCachePrefix.Length..] : null;
    }

    private sealed record FlattenedEntry(
        string TechnicalName, string? DisplayName, bool CallsInUnit = false,
        string? Source = null, string? Race = null, string? Category = null, string? IconName = null,
        UnitCost? Cost = null, string? RootRace = null);
}
