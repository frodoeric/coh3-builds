using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Coh3Builds.Site;

/// <summary>
/// Finds the local Company of Heroes 3 install (the folder with anvil/archives/UI.sga), used
/// only to read unit portraits: Game:InstallPath in appsettings.json wins; otherwise every
/// Steam library listed in steamapps/libraryfolders.vdf is checked. Null when not found —
/// the report then shows lettered badges instead of portraits.
/// </summary>
internal static partial class GameInstallLocator
{
    private const string GameFolder = "Company of Heroes 3";

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex LibraryPath();

    public static string? Find()
    {
        var configured = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .Build()["Game:InstallPath"];
        if (!string.IsNullOrWhiteSpace(configured))
            return HasUiArchive(configured) ? configured : null;

        var steamRoots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"),
        };
        var libraries = new List<string>(steamRoots);
        foreach (var root in steamRoots)
        {
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                libraries.AddRange(LibraryPath().Matches(File.ReadAllText(vdf)).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        }

        return libraries
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(library => Path.Combine(library, "steamapps", "common", GameFolder))
            .FirstOrDefault(HasUiArchive);
    }

    private static bool HasUiArchive(string installDirectory) =>
        File.Exists(Path.Combine(installDirectory, "anvil", "archives", "UI.sga"));
}
