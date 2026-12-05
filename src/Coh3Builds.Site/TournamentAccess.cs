namespace Coh3Builds.Site;

/// <summary>
/// Who sees the tournament draft (#/tournament): the usernames in Site:TournamentUsers (any case, like the login). Everyone
/// else gets no menu link and a 404 for its script, which lives outside wwwroot (Private/tournament.js). Empty or missing
/// list = nobody.
/// </summary>
public sealed class TournamentAccess
{
    private readonly HashSet<string> _users;
    private readonly string? _scriptPath;

    public TournamentAccess(IEnumerable<string>? users, string? scriptPath = null)
    {
        _users = new HashSet<string>((users ?? []).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()),
            StringComparer.OrdinalIgnoreCase);
        _scriptPath = scriptPath;
    }

    public static TournamentAccess FromConfig(IConfiguration configuration, string contentRoot) =>
        new(configuration.GetSection("Site:TournamentUsers").Get<string[]>(), Path.Combine(contentRoot, "Private", "tournament.js"));

    public bool Allows(Account? account) => account is not null && _users.Contains(account.Username);

    /// <summary>The draft's script for an allowed account; null (→ 404) for anyone else or when the file is missing.</summary>
    public string? Script(Account? account) =>
        Allows(account) && _scriptPath is not null && File.Exists(_scriptPath) ? File.ReadAllText(_scriptPath) : null;
}
