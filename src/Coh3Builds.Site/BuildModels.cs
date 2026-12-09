using System.Text.Json.Serialization;
using Coh3Builds.GameData.BlueprintLookup;

namespace Coh3Builds.Site;

/// <summary>
/// One step of a build. <paramref name="At"/> is when to order the first unit, in seconds from the
/// start of the match (the alarm calls each next one of the same step a build time later).
/// </summary>
/// <param name="Kind">"unit", "building", "upgrade", "choice" or "note" (free text the alarm reads aloud, in <paramref name="Name"/>).</param>
/// <param name="Squad">For a squad upgrade (Boys, Bren...): the squad it goes on. Null for a global upgrade.</param>
/// <param name="Options">Only for "choice": what to do depending on what the opponent shows.</param>
/// <param name="NamePt">Only for "note": the same text in Portuguese, said by the Portuguese voice (optional).</param>
public sealed record BuildStep(int At, string Kind, string Name, int Quantity = 1, string? Squad = null, IReadOnlyList<BuildOption>? Options = null,
    string? NamePt = null);

/// <param name="If">One of the fixed signals (Coh3Builds.GameData.Builds.BuildChoices.Signals): "lightVehicles", "otherwise"...</param>
/// <param name="Kind">"unit", "building", "upgrade" or "note" (free text).</param>
/// <param name="NamePt">Only for "note": the same text in Portuguese (optional).</param>
/// <param name="Default">The option the build page takes when the player does not pick one in time (at most one per choice;
/// without it: the "otherwise" option, else the first). Left out of the JSON when false, so older builds keep their steps.</param>
public sealed record BuildOption(string If, string? VsFaction, string Kind, string Name, int Quantity = 1, string? Squad = null,
    string? NamePt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Default = false);

/// <summary>
/// The late-game loop: the steps from <paramref name="From"/> on (seconds) are played once, then again every
/// <paramref name="Every"/> seconds until 60:00 or Stop ("from 20:00, every 3:00: a tank, spend munitions, check CP").
/// </summary>
public sealed record BuildLoop(int From, int Every);

/// <summary>What a client sends to create or change a build.</summary>
/// <param name="Loop">Optional: repeat the last steps (<see cref="BuildLoop"/>).</param>
/// <param name="Mode">"1v1", "2v2", "3v3" or "4v4" (<see cref="BuildValidator.Modes"/>); null = any mode.</param>
/// <param name="Patch">The game patch it was made for ("3.0.4"); null = not said.</param>
/// <param name="Source">Where the build comes from ("Imported from a replay", "Top 1v1 replays (1800+)"...); null = the
/// author's own build, shown as "by &lt;nickname&gt;".</param>
/// <param name="Map">The map it is made for, as the game names its scenario ("ancona_railyard_2p"); null = any map.</param>
public sealed record BuildInput(
    string Title, string Author, string Faction, string? Battlegroup, string? VsFaction, string? Notes, IReadOnlyList<BuildStep> Steps,
    BuildLoop? Loop = null, string? Mode = null, string? Patch = null, string? Source = null, string? Map = null);

/// <summary>A saved build. <paramref name="IsBase"/>: shipped with the site (alarm-builds/), not written by a visitor.</summary>
/// <param name="OwnerUsername">The account that published it (its profile is #/u/&lt;username&gt;); null for base builds and
/// for builds published before accounts existed, which only their edit token changes.</param>
/// <param name="OwnerId">That account's id: only the server compares it, it never goes to the page.</param>
public sealed record Build(
    string Id, string Title, string Author, string Faction, string? Battlegroup, string? VsFaction, string? Notes,
    IReadOnlyList<BuildStep> Steps, bool IsBase, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Likes = 0, BuildLoop? Loop = null,
    string? OwnerUsername = null, [property: System.Text.Json.Serialization.JsonIgnore] string? OwnerId = null,
    string? Mode = null, string? Patch = null, string? Source = null, int Uses = 0, string? Map = null, int Views = 0);

/// <summary>
/// Checks a build before it is saved: sizes, factions, and that every unit, building and upgrade
/// exists for that faction (and battlegroup) in the catalog, so the shared list only holds builds
/// the game allows. Text is trimmed and stripped of control characters; the page always renders it
/// as text, never as HTML.
/// </summary>
public static partial class BuildValidator
{
    public const int MaxSteps = 60;
    public const int MaxSeconds = 60 * 60;
    public const int MaxQuantity = 10;
    public const int MaxNoteLength = 140;
    public const int MinLoopSeconds = 30;
    public const int MaxLoopSeconds = 15 * 60;
    private static readonly string[] StepKinds = ["unit", "building", "upgrade", "choice", "note"];
    /// <summary>The game modes a build can be made for; a build without one is for any mode.</summary>
    public static readonly IReadOnlyList<string> Modes = ["1v1", "2v2", "3v3", "4v4"];
    public const int MaxPatchLength = 12;
    public const int MaxSourceLength = 80;
    public const int MaxMapLength = 60;

    /// <summary>A map as the game names its scenario: lowercase letters, digits and underscores ("ancona_railyard_2p").</summary>
    public static bool ValidMap(string? map) => map is { Length: > 0 and <= MaxMapLength } && MapPattern().IsMatch(map);

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9_]+$")]
    private static partial System.Text.RegularExpressions.Regex MapPattern();

    /// <summary>A game patch as the site writes it: "3.0" or "3.0.4".</summary>
    public static bool ValidPatch(string? patch) => patch is { Length: <= MaxPatchLength } && PatchPattern().IsMatch(patch);

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d+\.\d+(\.\d+)?$")]
    private static partial System.Text.RegularExpressions.Regex PatchPattern();

    /// <summary>Errors in English (empty when valid) and the cleaned input to save.</summary>
    public static (IReadOnlyList<string> Errors, BuildInput Clean) Validate(BuildInput input, SiteCatalogData? catalog)
    {
        var errors = new List<string>();
        var clean = input with
        {
            Title = Text(input.Title),
            Author = Text(input.Author),
            Battlegroup = Optional(input.Battlegroup),
            VsFaction = Optional(input.VsFaction),
            Mode = Optional(input.Mode)?.ToLowerInvariant(),
            Patch = Optional(input.Patch),
            Source = Optional(input.Source),
            Map = Optional(input.Map)?.ToLowerInvariant(),
            Notes = Optional(input.Notes, keepNewLines: true),
            // Free text is said aloud and shown as text: control characters out, spaces trimmed.
            Steps = (input.Steps ?? []).OrderBy(s => s.At).Select(s => s with
            {
                Name = s.Kind == "note" ? Text(s.Name) : s.Name,
                NamePt = s.Kind == "note" ? Optional(s.NamePt) : null,
                Options = s.Options?.Select(o => o.Kind == "note" ? o with { Name = Text(o.Name), NamePt = Optional(o.NamePt) } : o with { NamePt = null }).ToList(),
            }).ToList(),
        };

        if (clean.Title.Length is < 3 or > 80)
            errors.Add("The title must have 3 to 80 characters.");
        if (clean.Author.Length is < 1 or > 32)
            errors.Add("The author name must have 1 to 32 characters.");
        if (clean.Notes is { Length: > 1000 })
            errors.Add("Notes can have at most 1000 characters.");
        if (!UnitCatalog.PlayableFactions.Contains(clean.Faction))
            errors.Add("Unknown faction.");
        if (clean.VsFaction is not null && !UnitCatalog.PlayableFactions.Contains(clean.VsFaction))
            errors.Add("Unknown opponent faction.");
        if (clean.Mode is not null && !Modes.Contains(clean.Mode))
            errors.Add("The mode is 1v1, 2v2, 3v3 or 4v4 (or empty for any).");
        if (clean.Patch is not null && !ValidPatch(clean.Patch))
            errors.Add("The patch is written like 3.0.4 (or left empty).");
        if (clean.Source is { Length: > MaxSourceLength })
            errors.Add($"The source can have at most {MaxSourceLength} characters.");
        if (clean.Map is not null && !ValidMap(clean.Map))
            errors.Add($"The map is the game's scenario name, like ancona_railyard_2p (letters, digits and _, at most {MaxMapLength}).");
        if (clean.Steps.Count is < 1 or > MaxSteps)
            errors.Add($"A build has 1 to {MaxSteps} steps.");
        if (errors.Count > 0)
            return (errors, clean);

        var faction = catalog?.Factions.FirstOrDefault(f => f.Faction == clean.Faction);
        CatalogBattlegroup? battlegroup = null;
        if (clean.Battlegroup is not null && faction is not null)
        {
            battlegroup = faction.Battlegroups.FirstOrDefault(b => string.Equals(b.Name, clean.Battlegroup, StringComparison.OrdinalIgnoreCase));
            if (battlegroup is null)
                errors.Add($"'{clean.Battlegroup}' is not a {clean.Faction} battlegroup.");
            else
                clean = clean with { Battlegroup = battlegroup.Name };
        }

        foreach (var step in clean.Steps)
        {
            var at = Clock(step.At);
            if (step.At is < 0 or > MaxSeconds)
                errors.Add($"Step at {at}: times go from 0:00 to 60:00.");
            if (!StepKinds.Contains(step.Kind))
            {
                errors.Add($"Step at {at}: unknown kind '{step.Kind}'.");
                continue;
            }
            if (step.Kind == "choice")
            {
                if (step.Options is not { Count: >= 1 and <= 6 })
                    errors.Add($"Step at {at}: a choice has 1 to 6 options.");
                if (step.Options?.Count(o => o.Default) > 1)
                    errors.Add($"Step at {at}: a choice has at most one default option.");
                foreach (var option in step.Options ?? [])
                {
                    if (option.If is null || (catalog is not null && !catalog.Signals.ContainsKey(option.If)))
                        errors.Add($"Step at {at}: unknown condition '{option.If}'.");
                    if (option.VsFaction is not null && !UnitCatalog.PlayableFactions.Contains(option.VsFaction))
                        errors.Add($"Step at {at}: unknown faction '{option.VsFaction}'.");
                    if (option.Kind == "choice")
                        errors.Add($"Step at {at}: a choice cannot hold another choice.");
                    else
                        CheckThing(option.Kind, option.Name, option.Quantity, option.Squad, at, faction, battlegroup, errors, option.NamePt);
                }
                continue;
            }
            CheckThing(step.Kind, step.Name, step.Quantity, step.Squad, at, faction, battlegroup, errors, step.NamePt);
        }
        CheckLoop(clean, errors);
        return (errors, clean);
    }

    // The repeated steps must fit in one round, or the rounds would overlap.
    private static void CheckLoop(BuildInput build, List<string> errors)
    {
        if (build.Loop is not { } loop)
            return;
        if (loop.Every is < MinLoopSeconds or > MaxLoopSeconds)
        {
            errors.Add($"The loop repeats every {Clock(MinLoopSeconds)} to {Clock(MaxLoopSeconds)}.");
            return;
        }
        if (loop.From is < 0 or > MaxSeconds)
        {
            errors.Add("The loop starts between 0:00 and 60:00.");
            return;
        }
        var repeated = build.Steps.Where(s => s.At >= loop.From).ToList();
        if (repeated.Count == 0)
            errors.Add($"The loop has no step at or after {Clock(loop.From)} to repeat.");
        else if (repeated[^1].At - loop.From >= loop.Every)
            errors.Add($"The repeated steps ({Clock(loop.From)} to {Clock(repeated[^1].At)}) must fit in one round of {Clock(loop.Every)}.");
    }

    private static void CheckThing(string kind, string name, int quantity, string? squad, string at,
        FactionCatalog? faction, CatalogBattlegroup? battlegroup, List<string> errors, string? namePt = null)
    {
        if (kind == "note")
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNoteLength)
                errors.Add($"Step at {at}: a text step has 1 to {MaxNoteLength} characters.");
            if (namePt is { Length: > MaxNoteLength })
                errors.Add($"Step at {at}: the Portuguese text has at most {MaxNoteLength} characters.");
            return;
        }
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
        {
            errors.Add($"Step at {at}: missing name.");
            return;
        }
        if (kind == "unit" && quantity is < 1 or > MaxQuantity)
            errors.Add($"Step at {at}: quantity goes from 1 to {MaxQuantity}.");
        if (faction is null)
            return; // Catalog not loaded: only the shape is checked.

        var units = battlegroup?.Units.ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? faction.Units.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        switch (kind)
        {
            case "unit" when !units.Contains(name):
                errors.Add($"Step at {at}: '{name}' is not a {faction.Faction} unit{(battlegroup is null ? "" : " with " + battlegroup.Name)}.");
                break;
            case "building" when !faction.Buildings.Contains(name, StringComparer.OrdinalIgnoreCase):
                errors.Add($"Step at {at}: '{name}' is not a {faction.Faction} building.");
                break;
            case "upgrade" when squad is null && !faction.Upgrades.Any(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)):
                errors.Add($"Step at {at}: '{name}' is not a {faction.Faction} upgrade.");
                break;
            case "upgrade" when squad is not null:
                var unit = faction.Units.FirstOrDefault(u => string.Equals(u.Name, squad, StringComparison.OrdinalIgnoreCase));
                if (unit is null || !unit.Upgrades.Contains(name, StringComparer.OrdinalIgnoreCase))
                    errors.Add($"Step at {at}: '{squad}' cannot take '{name}'.");
                break;
        }
    }

    public static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

    private static string Text(string? value) =>
        new string((value ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();

    private static string? Optional(string? value, bool keepNewLines = false)
    {
        var text = new string((value ?? "").Where(c => !char.IsControl(c) || (keepNewLines && c == '\n')).ToArray()).Trim();
        return text.Length == 0 ? null : text;
    }
}
