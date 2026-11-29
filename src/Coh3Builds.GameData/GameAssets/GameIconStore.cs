namespace Coh3Builds.GameData.GameAssets;

/// <summary>
/// Unit icons taken from the player's own CoH3 install (anvil/archives/UI.sga), never
/// downloaded: an sbps "icon_name" such as "races/german/infantry/pioneer_ger" is the file
/// "ui/icons/&lt;icon_name&gt;.rrtex" in UI.sga. Decoded once to PNG and cached under
/// %LOCALAPPDATA%\coh3-scout\icons — game art stays on this machine and out of the repo.
/// The archive is opened lazily (only on a cache miss) and read-only.
/// </summary>
public sealed class GameIconStore : IDisposable
{
    private readonly string? _uiArchivePath;
    private readonly string _cacheDirectory;
    private SgaArchive? _archive;
    private bool _archiveFailed;

    /// <param name="gameInstallDirectory">The CoH3 folder (the one with anvil/); null when the game was not found.</param>
    public GameIconStore(string? gameInstallDirectory, string cacheDirectory)
    {
        var archive = gameInstallDirectory is null ? null : Path.Combine(gameInstallDirectory, "anvil", "archives", "UI.sga");
        _uiArchivePath = archive is not null && File.Exists(archive) ? archive : null;
        _cacheDirectory = cacheDirectory;
    }

    public bool HasGame => _uiArchivePath is not null;

    /// <summary>The icon as PNG bytes, or null when it cannot be found or decoded (the report then shows a badge).</summary>
    public byte[]? GetPng(string iconName)
    {
        if (string.IsNullOrWhiteSpace(iconName) || iconName.Contains(".."))
            return null;
        var relative = iconName.Replace('\\', '/').Trim('/');
        var cachePath = Path.Combine(_cacheDirectory, relative.Replace('/', Path.DirectorySeparatorChar) + ".png");
        if (File.Exists(cachePath))
            return File.ReadAllBytes(cachePath);

        var archive = OpenArchive();
        var rrtex = archive?.Read($"ui/icons/{relative}.rrtex");
        if (rrtex is null)
            return null;
        try
        {
            var image = RrtexDecoder.Decode(rrtex);
            var png = PngWriter.Encode(image.Width, image.Height, image.Rgba);
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            File.WriteAllBytes(cachePath, png);
            return png;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            Console.Error.WriteLine($"  [WARNING] could not decode the icon '{relative}': {ex.Message}");
            return null;
        }
    }

    /// <summary>A data: URI for inline use in the HTML report (self-contained, prints to PDF).</summary>
    public string? GetDataUri(string iconName) =>
        GetPng(iconName) is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : null;

    private SgaArchive? OpenArchive()
    {
        if (_archive is not null || _archiveFailed || _uiArchivePath is null)
            return _archive;
        try
        {
            _archive = new SgaArchive(_uiArchivePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
        {
            _archiveFailed = true;
            Console.Error.WriteLine($"  [WARNING] could not read the game's UI archive '{_uiArchivePath}': {ex.Message}");
        }
        return _archive;
    }

    public void Dispose() => _archive?.Dispose();
}
