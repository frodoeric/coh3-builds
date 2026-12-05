namespace Coh3Builds.Site;

/// <summary>
/// Who sees the tournament draft (#/tournament): the usernames in Site:TournamentUsers (any case, like the login), plus any
/// account a private module allows (<see cref="AlsoAllow"/>, e.g. a player invited to a match). Everyone else gets no menu
/// link and a 404 for its script, which lives outside wwwroot (Private/tournament.js). Empty or missing list = nobody.
/// </summary>
public sealed class TournamentAccess
{
    private readonly HashSet<string> _users;
    private readonly string? _scriptPath;
    private readonly List<Func<Account, bool>> _rules = [];

    public TournamentAccess(IEnumerable<string>? users, string? scriptPath = null)
    {
        _users = new HashSet<string>((users ?? []).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()),
            StringComparer.OrdinalIgnoreCase);
        _scriptPath = scriptPath;
    }

    public static TournamentAccess FromConfig(IConfiguration configuration, string contentRoot) =>
        new(configuration.GetSection("Site:TournamentUsers").Get<string[]>(), Path.Combine(contentRoot, "Private", "tournament.js"));

    /// <summary>Whether the account is in Site:TournamentUsers.</summary>
    public bool IsListed(Account? account) => account is not null && _users.Contains(account.Username);

    /// <summary>Adds a rule that lets more accounts in (called by a module at startup).</summary>
    public void AlsoAllow(Func<Account, bool> rule) => _rules.Add(rule);

    public bool Allows(Account? account) => account is not null && (IsListed(account) || _rules.Any(rule => rule(account)));

    /// <summary>The draft's script for an allowed account; null (→ 404) for anyone else or when the file is missing.</summary>
    public string? Script(Account? account) =>
        Allows(account) && _scriptPath is not null && File.Exists(_scriptPath) ? File.ReadAllText(_scriptPath) : null;
}
