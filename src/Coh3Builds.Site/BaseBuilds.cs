using System.Text.Json.Nodes;

namespace Coh3Builds.Site;

/// <summary>
/// Turns the hand-written builds in alarm-builds/*.json (the same files the local alarm plays:
/// <c>{title, myFaction, mode?, patch?, source?, map?, battlegroup?, vsFaction?, notes?, steps:[{at:"m:ss", unitName, unitNamePt?, quantity, kind, squad, options}],
/// loop?: {from:"m:ss", every:"m:ss"}}</c>)
/// into base builds of the site.
/// </summary>
public static class BaseBuilds
{
    public static BuildInput Read(JsonNode file)
    {
        var steps = (file["steps"] as JsonArray ?? []).OfType<JsonObject>().Select(step => new BuildStep(
            ParseClock((string?)step["at"]) ?? 0,
            Kind(step),
            (string?)step["unitName"] ?? "",
            (int?)step["quantity"] ?? 1,
            (string?)step["squad"],
            step["options"] is JsonArray options
                ? options.OfType<JsonObject>().Select(o => new BuildOption(
                    (string?)o["if"] ?? "otherwise", (string?)o["vsFaction"], Kind(o), (string?)o["unitName"] ?? "",
                    (int?)o["quantity"] ?? 1, (string?)o["squad"], (string?)o["unitNamePt"], (bool?)o["default"] ?? false)).ToList()
                : null,
            (string?)step["unitNamePt"])).ToList();
        return new BuildInput(
            (string?)file["title"] ?? "Untitled",
            "community",
            (string?)file["myFaction"] ?? "",
            (string?)file["battlegroup"],
            (string?)file["vsFaction"],
            (string?)file["notes"],
            steps,
            file["loop"] is JsonObject loop
                ? new BuildLoop(ParseClock((string?)loop["from"]) ?? -1, ParseClock((string?)loop["every"]) ?? 0)
                : null,
            (string?)file["mode"],
            (string?)file["patch"],
            (string?)file["source"],
            (string?)file["map"]);
    }

    /// <summary>Loads every base build that passes the same checks as a visitor's; the others are logged and skipped.</summary>
    public static void Seed(string folder, IBuildStore store, SiteCatalogData? catalog, ILogger logger, DateTimeOffset now)
    {
        if (!Directory.Exists(folder))
        {
            logger.LogWarning("Base builds folder not found: {Folder}", folder);
            return;
        }
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            var key = Path.GetFileNameWithoutExtension(path);
            try
            {
                var (errors, clean) = BuildValidator.Validate(Read(JsonNode.Parse(File.ReadAllText(path))!), catalog);
                if (errors.Count > 0)
                {
                    logger.LogWarning("Base build {Key} skipped: {Errors}", key, string.Join(" ", errors));
                    continue;
                }
                store.UpsertBase(key, clean, now);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
            {
                logger.LogWarning("Base build {Key} could not be read ({Error}).", key, ex.GetType().Name);
            }
        }
    }

    private static string Kind(JsonObject step) => (string?)step["kind"] switch
    {
        "building" => "building",
        "upgrade" => "upgrade",
        "choice" => "choice",
        "note" => "note",
        _ => "unit",
    };

    internal static int? ParseClock(string? text)
    {
        var parts = (text ?? "").Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var minutes) && int.TryParse(parts[1], out var seconds)
            ? minutes * 60 + seconds
            : null;
    }
}
