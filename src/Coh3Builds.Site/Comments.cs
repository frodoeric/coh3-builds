using System.Text;
using System.Text.RegularExpressions;

namespace Coh3Builds.Site;

/// <summary>
/// A comment under a build (pedido do usuário, 23/12/2026: "nas builds, em baixo consegue deixar uma caixa de comentario").
/// Only accounts write them; the text is plain (the page puts it in with textContent). <paramref name="Author"/> is the
/// account's nickname, renamed with it. Reports count once per account; at <see cref="CommentRules.HideAtReports"/>
/// reports not yet seen by a moderator (<paramref name="Cleared"/> = the reports a moderator already looked at) the comment
/// is hidden from everyone but the moderators.
/// </summary>
/// <param name="AccountId">Only the server compares it; it never goes to the page.</param>
public sealed record BuildComment(string Id, string BuildId, string AccountId, string Username, string Author, string Text,
    DateTimeOffset CreatedAt, DateTimeOffset? EditedAt = null, int Reports = 0, int Cleared = 0)
{
    public bool Hidden => CommentRules.IsHidden(Reports, Cleared);
}

public sealed record CommentInput(string? Text);

public enum CommentReport { Counted, AlreadyReported, Own, NotFound }

public static partial class CommentRules
{
    public const int MaxLength = 1000;
    public const int MaxLines = 30;
    public const int HideAtReports = 3;
    /// <summary>The most comments one build holds, hidden ones included (a new one is refused after that), so reading them
    /// has a ceiling; the page shows them 50 at a time.</summary>
    public const int MaxPerBuild = 500;

    public static bool IsHidden(int reports, int cleared) => reports - cleared >= HideAtReports;

    /// <summary>The text as it is kept: line breaks as \n, tabs as spaces, no other control characters and none that change
    /// the text direction, at most one blank line in a row, trimmed. Null with the reason when it is empty (or shows
    /// nothing), too long or has too many lines.</summary>
    public static string? Check(string? text, out string clean)
    {
        var builder = new StringBuilder();
        foreach (var c in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n'))
        {
            if (c == '\n')
                builder.Append('\n');
            else if (c == '\t')
                builder.Append(' ');
            else if (!Dropped(c))
                builder.Append(c);
        }
        clean = BlankLines().Replace(TrailingSpaces().Replace(builder.ToString(), "\n"), "\n\n").Trim();
        if (clean.All(Invisible))
            return "Write something first.";
        if (clean.Length > MaxLength)
            return "A comment can have at most 1000 characters.";
        if (clean.Count(c => c == '\n') >= MaxLines)
            return "A comment can have at most 30 lines.";
        return null;
    }

    // Never kept: control characters, line and paragraph separators, the zero-width space, the byte order mark, and the
    // characters that override or isolate the text direction (U+202A-U+202E, U+2066-U+2069), which can make a comment read
    // backwards or disguise what follows.
    private static bool Dropped(char c) => char.IsControl(c)
        || c is '\u2028' or '\u2029' or '\u200B' or '\uFEFF' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    // Shows nothing by itself: a comment made only of these is empty (joiners and direction marks are kept inside real text).
    private static bool Invisible(char c) => char.IsWhiteSpace(c)
        || c is '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\u2060' or '\u115F' or '\u1160' or '\u3164' or '\uFFA0';

    [GeneratedRegex(@"[ \u00A0]+\n")]
    private static partial Regex TrailingSpaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}

/// <summary>
/// Who may remove any comment and see (and restore) the hidden ones, and nothing else on the site: Site:CommentModerators,
/// or, when that is not set, Site:TournamentUsers (the Pick and Ban admins; pedido do usuário, 23/12/2026: os mesmos).
/// Usernames, any case, like the login. Empty = nobody.
/// </summary>
public sealed class CommentModerators
{
    private readonly HashSet<string> _users;

    public CommentModerators(IEnumerable<string>? users) =>
        _users = new HashSet<string>((users ?? []).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()),
            StringComparer.OrdinalIgnoreCase);

    public static CommentModerators FromConfig(IConfiguration configuration) =>
        new(configuration.GetSection("Site:CommentModerators").Get<string[]>() is { Length: > 0 } listed
            ? listed
            : configuration.GetSection("Site:TournamentUsers").Get<string[]>());

    public bool Allows(Account? account) => account is not null && _users.Contains(account.Username);
}
