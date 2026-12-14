using Coh3Builds.GameData.BlueprintLookup;
using Coh3Builds.GameData.GameAssets;

namespace Coh3Builds.Site;

/// <summary>A unit the editor offers. <paramref name="Icon"/> is null when portraits are off or the game is not installed.</summary>
public sealed record CatalogUnit(
    string Name, string Category, int Manpower, int Fuel, int Munitions, int Pop, double? BuildSeconds,
    IReadOnlyList<string> Upgrades, string? Icon);

public sealed record CatalogUpgrade(string Name, int Manpower, int Fuel, int Munitions, double ResearchSeconds);

/// <param name="Units">Names of the units this battlegroup's players can field (the faction's, minus what only another battlegroup gives).</param>
public sealed record CatalogBattlegroup(string Id, string Name, IReadOnlyList<string> Units);

/// <param name="Icons">Portrait URL of each building, global upgrade and squad upgrade, by name (empty when portraits are off).</param>
public sealed record FactionCatalog(
    string Faction, IReadOnlyList<CatalogUnit> Units, IReadOnlyList<string> Buildings,
    IReadOnlyList<CatalogUpgrade> Upgrades, IReadOnlyList<CatalogBattlegroup> Battlegroups,
    IReadOnlyDictionary<string, string>? Icons = null);

public sealed record SiteCatalogData(bool Portraits, IReadOnlyList<FactionCatalog> Factions,
    IReadOnlyDictionary<string, string[]> Signals);

/// <summary>
/// What the build editor may use, per faction, read once from coh3-data (MIT) through the
/// blueprint resolver. Portraits are game art (Relic/SEGA): locally read from the game installed on
/// this machine when <c>Site:LocalGameIcons</c> is on; on the hosted site, PNGs exported at publish
/// time into the image (never stored in the repo or the database). See CLAUDE.md "Build site".
/// </summary>
public sealed class SiteCatalog(IConfiguration configuration, ILogger<SiteCatalog> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http = new() { DefaultRequestHeaders = { { "User-Agent", "coh3-builds" } } };
    private SiteCatalogData? _data;
    private GameIconStore? _icons;
    private HashSet<string> _iconNames = new(StringComparer.Ordinal);
    // pbgid → name, to read uploaded replays: coh3-data locally, the exported pbgids.json on the hosted site.
    private IBlueprintNameResolver? _resolver;

    /// <summary>The file the hosted site reads pbgid names from: <c>Site:BlueprintMapFile</c>, else pbgids.json next to the catalog file.</summary>
    public const string NameMapFile = "pbgids.json";

    /// <summary>Names for a replay's pbgids, or null when this host has none (hosted without pbgids.json).</summary>
    public async Task<IBlueprintNameResolver?> GetResolverAsync(CancellationToken cancellationToken)
    {
        await GetAsync(cancellationToken);
        return _resolver;
    }

    public async Task<SiteCatalogData?> GetAsync(CancellationToken cancellationToken)
    {
        if (_data is not null)
            return _data;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return _data ??= await LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Could not load the unit catalog ({Error}).", ex.GetType().Name);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The PNG of a portrait the catalog lists; null for anything else (no arbitrary reads from UI.sga).</summary>
    public byte[]? Portrait(string iconName) =>
        _icons is { HasGame: true } && _iconNames.Contains(iconName) ? _icons.GetPng(iconName) : null;

    /// <summary>Same shape as <c>GET /api/catalog</c>: web casing, nulls left out.</summary>
    public static readonly System.Text.Json.JsonSerializerOptions FileJson = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Writes the catalog to a file the hosted site loads instead of coh3-data (<c>Site:CatalogFile</c>):
    /// ~120 KB instead of a ~230 MB download and ~700 MB of memory at every start. With
    /// <paramref name="portraitsFolder"/>, also writes each portrait as a PNG there (read from the game
    /// installed on this machine; file name = hash of the icon name) and points the catalog to
    /// <c>/portraits/&lt;file&gt;</c>, so the hosted site shows them without the game. The user decided
    /// (29/11/2026) to publish the portraits before asking Relic; see CLAUDE.md "Retratos".
    /// </summary>
    public static async Task ExportAsync(string path, string? portraitsFolder, ILogger logger, CancellationToken cancellationToken)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Site:LocalGameIcons"] = portraitsFolder is null ? "false" : "true" })
            .Build();
        using var loggers = LoggerFactory.Create(_ => { });
        using var catalog = new SiteCatalog(configuration, loggers.CreateLogger<SiteCatalog>());
        var data = await catalog.LoadAsync(cancellationToken);
        if (portraitsFolder is not null)
        {
            if (!data.Portraits)
                throw new InvalidOperationException("Portraits were asked for, but the game is not installed on this machine (Game:InstallPath or Steam).");
            Directory.CreateDirectory(portraitsFolder);
            var urls = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var iconName in catalog._iconNames)
            {
                if (catalog._icons!.GetPng(iconName) is not { } png)
                    continue;
                var file = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(iconName)))[..16].ToLowerInvariant() + ".png";
                await File.WriteAllBytesAsync(Path.Combine(portraitsFolder, file), png, cancellationToken);
                urls[IconUrl(iconName)] = "/portraits/" + file;
            }
            // A portrait the game could not give stays out (the page draws the badge), never a broken image.
            string? Map(string? url) => url is not null && urls.TryGetValue(url, out var local) ? local : null;
            data = data with
            {
                Factions = data.Factions.Select(f => f with
                {
                    Units = f.Units.Select(u => u with { Icon = Map(u.Icon) }).ToList(),
                    Icons = (f.Icons ?? new Dictionary<string, string>())
                        .Where(kv => Map(kv.Value) is not null)
                        .ToDictionary(kv => kv.Key, kv => Map(kv.Value)!, StringComparer.Ordinal),
                }).ToList(),
            };
            logger.LogInformation("Portraits written to {Folder} ({Count} files).", portraitsFolder, urls.Count);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(data, FileJson), cancellationToken);
        logger.LogInformation("Catalog written to {Path} ({Factions} factions).", path, data.Factions.Count);
        // The pbgid names, so the hosted site can read uploaded replays without coh3-data (~2 MB).
        if (catalog._resolver is CohDataBlueprintNameResolver resolver)
        {
            var names = await resolver.ExportNamesAsync(cancellationToken);
            var namesPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, NameMapFile);
            await File.WriteAllTextAsync(namesPath, names.ToJson(), cancellationToken);
            logger.LogInformation("Blueprint names written to {Path} ({Count} pbgids).", namesPath, names.Entries.Count);
        }
    }

    private async Task<SiteCatalogData> LoadAsync(CancellationToken cancellationToken)
    {
        if (configuration["Site:CatalogFile"] is { Length: > 0 } file)
        {
            // The hosted site: a catalog exported at publish time, never coh3-data or the game.
            var fromFile = System.Text.Json.JsonSerializer.Deserialize<SiteCatalogData>(await File.ReadAllTextAsync(file, cancellationToken), FileJson)
                ?? throw new InvalidDataException("The catalog file is empty.");
            // Portraits, when exported with it, are static files under wwwroot/portraits: nothing read from the game here.
            logger.LogInformation("Unit catalog loaded from {File}; portraits {Portraits}.", Path.GetFileName(file), fromFile.Portraits ? "on" : "off");
            var namesFile = configuration["Site:BlueprintMapFile"] is { Length: > 0 } configured
                ? configured
                : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, NameMapFile);
            if (File.Exists(namesFile))
                _resolver = MapBlueprintNameResolver.Load(namesFile);
            else
                logger.LogWarning("No {File}: replay import is off.", NameMapFile);
            return fromFile;
        }

        var cacheRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "coh3-scout");
        var resolver = new CohDataBlueprintNameResolver(
            new GitHubCohDataTagResolver(_http), new CohDataFileCache(_http, Path.Combine(cacheRoot, "coh3-data")), Path.Combine(cacheRoot, "blueprint-cache"));
        _resolver = resolver;

        var portraits = configuration.GetValue("Site:LocalGameIcons", false);
        if (portraits)
        {
            _icons = new GameIconStore(GameInstallLocator.Find(), Path.Combine(cacheRoot, "icons"));
            portraits = _icons.HasGame;
        }

        var factions = new List<FactionCatalog>();
        var iconNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var faction in UnitCatalog.PlayableFactions)
        {
            var squads = await resolver.ListSquadsAsync(faction, cancellationToken);
            var battlegroups = await resolver.ListBattlegroupsAsync(faction, cancellationToken);
            var buildings = await resolver.ListBuildingsAsync(faction, cancellationToken);
            var upgrades = await resolver.ListUpgradesAsync(faction, cancellationToken);

            // Buildings and upgrades by name: the icon of the button the player clicks in game.
            var icons = new Dictionary<string, string>(StringComparer.Ordinal);
            if (portraits)
            {
                void Add(string name, string? iconName)
                {
                    if (iconName is null || icons.ContainsKey(name))
                        return;
                    icons[name] = IconUrl(iconName);
                    iconNames.Add(iconName);
                }
                var buildingIcons = await resolver.ListBuildingIconsAsync(faction, cancellationToken);
                foreach (var building in buildings)
                    Add(building, buildingIcons.GetValueOrDefault(building));
                foreach (var upgrade in upgrades.Concat(squads.SelectMany(s => s.Upgrades ?? [])))
                    Add(upgrade.Name, upgrade.IconName);
            }

            var units = squads.Select(s =>
            {
                if (portraits)
                    iconNames.Add(s.IconName);
                return ToUnit(s, portraits);
            }).OrderBy(u => u.Name, StringComparer.Ordinal).ToList();
            factions.Add(new FactionCatalog(
                faction,
                units,
                buildings.Order(StringComparer.Ordinal).ToList(),
                upgrades
                    .Select(u => new CatalogUpgrade(u.Name, u.Manpower, u.Fuel, u.Munitions, u.ResearchSeconds))
                    .OrderBy(u => u.Name, StringComparer.Ordinal).ToList(),
                // Only what players can pick; the unreleased trees still count for what is nobody's unit.
                battlegroups.Where(b => b.InMultiplayer)
                    .Select(b => new CatalogBattlegroup(b.Id, b.Name, BattlegroupCatalog.UnitsWith(squads, b, battlegroups).Select(u => u.Name).ToList()))
                    .OrderBy(b => b.Name, StringComparer.Ordinal).ToList(),
                icons));
        }

        _iconNames = iconNames;
        var signals = Coh3Builds.GameData.Builds.BuildChoices.Signals.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.English, kv.Value.Portuguese });
        logger.LogInformation("Unit catalog loaded from coh3-data; portraits {Portraits}.", portraits ? "on" : "off");
        return new SiteCatalogData(portraits, factions, signals);
    }

    private static CatalogUnit ToUnit(UnitCatalogEntry squad, bool portraits) => new(
        squad.Name,
        squad.Category,
        squad.Cost?.Manpower ?? 0,
        squad.Cost?.Fuel ?? 0,
        squad.Cost?.Munitions ?? 0,
        squad.Cost?.Pop ?? 0,
        squad.Cost?.BuildSeconds,
        (squad.Upgrades ?? []).Select(u => u.Name).Distinct(StringComparer.Ordinal).ToList(),
        portraits ? IconUrl(squad.IconName) : null);

    private static string IconUrl(string iconName) => "/icons?name=" + Uri.EscapeDataString(iconName);

    public void Dispose()
    {
        _icons?.Dispose();
        _gate.Dispose();
        _http.Dispose();
    }
}
