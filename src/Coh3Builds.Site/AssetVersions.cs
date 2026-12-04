using System.Security.Cryptography;
using System.Text;

namespace Coh3Builds.Site;

/// <summary>
/// The page's scripts and styles are asked for with the deploy's version in the address (app.js?v=…), so a browser or a
/// proxy that kept an old copy can never mix it with a new page: a new address is never in a cache. Found on 29/11/2026:
/// Cloudflare's Browser Cache TTL (4 h by default) had turned the site's "no-cache" into max-age=14400 for .js/.css, and
/// phones kept running the old app.js under the new index.html. The chain is index.html → theme.js, app.js and styles.css,
/// app.js → alarm.js and i18n.js, alarm.js → ticker.js; the version is a hash of those files and of the translations
/// (i18n/*.json, which i18n.js asks for with its own version), read once at start.
/// </summary>
public sealed class AssetVersions
{
    private static readonly string[] Files = ["index.html", "theme.js", "app.js", "alarm.js", "ticker.js", "styles.css", "i18n.js"];

    // What is replaced in each file: a reference to the next file in the chain.
    private static readonly (string File, string Reference)[] References =
    [
        ("index.html", "src=\"theme.js\""),
        ("index.html", "src=\"app.js\""),
        ("index.html", "href=\"styles.css\""),
        ("app.js", "from './alarm.js'"),
        ("app.js", "from './i18n.js'"),
        ("alarm.js", "new Worker('ticker.js')"),
    ];

    private readonly Dictionary<string, (string Content, string ContentType)> _served = new(StringComparer.Ordinal);

    public string Version { get; }

    /// <summary>References that were not found (a file changed its wording): those files are served unchanged.</summary>
    public IReadOnlyList<string> Missing { get; }

    public AssetVersions(string webRoot)
    {
        var texts = Files.ToDictionary(f => f, f => File.ReadAllText(Path.Combine(webRoot, f)), StringComparer.Ordinal);
        var translationsFolder = Path.Combine(webRoot, "i18n");
        var translations = Directory.Exists(translationsFolder)
            ? Directory.GetFiles(translationsFolder, "*.json").Order(StringComparer.Ordinal).Select(File.ReadAllText)
            : [];
        var hashed = string.Concat(Files.Select(f => texts[f]).Concat(translations));
        Version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashed)))[..12].ToLowerInvariant();
        var missing = new List<string>();
        foreach (var (file, reference) in References)
        {
            if (!texts[file].Contains(reference, StringComparison.Ordinal))
            {
                missing.Add($"{file}: {reference}");
                continue;
            }
            texts[file] = texts[file].Replace(reference, Versioned(reference), StringComparison.Ordinal);
        }
        Missing = missing;
        _served["/"] = _served["/index.html"] = (texts["index.html"], "text/html; charset=utf-8");
        _served["/app.js"] = (texts["app.js"], "text/javascript; charset=utf-8");
        _served["/alarm.js"] = (texts["alarm.js"], "text/javascript; charset=utf-8");
    }

    // "src=\"app.js\"" → "src=\"app.js?v=1a2b…\"": the version goes right before the closing quote.
    private string Versioned(string reference)
    {
        var quote = reference.LastIndexOfAny(['"', '\'']);
        return reference[..quote] + "?v=" + Version + reference[quote..];
    }

    /// <summary>The rewritten page or script for this path, or null to let the static files answer.</summary>
    public (string Content, string ContentType)? For(string path) => _served.TryGetValue(path, out var served) ? served : null;
}
