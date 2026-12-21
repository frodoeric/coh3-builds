using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;

namespace Coh3Builds.Site;

/// <summary>
/// A player's account on the site: a login (username + password) and the CoH3 identity they show (nickname, and the
/// Relic profile id coh3stats uses, e.g. https://coh3stats.com/players/1373102/frodoeric). The nickname and profile id
/// are what the player says: nothing checks they own that CoH3 account. The email (lowercase, one account per email) is
/// private: only the owner sees it; it confirms the account and recovers the password. Accounts made before emails have none.
/// </summary>
public sealed record Account(string Id, string Username, string Nickname, long? ProfileId, DateTimeOffset CreatedAt,
    string? Email = null, bool EmailVerified = false)
{
    public string? Coh3StatsUrl => ProfileId is { } id ? $"https://coh3stats.com/players/{id}/{Uri.EscapeDataString(Nickname)}" : null;
}

/// <summary>An account's public names: the username (login, profile link) and the CoH3 nickname shown on its builds.</summary>
public sealed record AccountName(string Username, string Nickname);

/// <summary>A one-time link's record (<see cref="AccountTokens"/>): whose, what for, what it is tied to (a confirmation:
/// the hash of the email it was sent to) and until when it works.</summary>
public sealed record AccountToken(string AccountId, string Kind, string? Subject, DateTimeOffset ExpiresAt);

/// <summary>What <see cref="IBuildStore.SetEmail"/> did.</summary>
public enum EmailChange { Changed, Unchanged, Taken }

/// <summary>Who published a build (kept on the build, so a list needs no extra reads).</summary>
public sealed record BuildOwner(string Id, string Username);

public sealed record RegisterInput(string? Username, string? Password, string? Nickname, long? ProfileId, string? Email = null);
public sealed record LoginInput(string? Username, string? Password);
public sealed record ProfileInput(string? Nickname, long? ProfileId);
public sealed record PasswordInput(string? Current, string? New);
public sealed record ClaimItem(string? Id, string? Token);
public sealed record ClaimInput(IReadOnlyList<ClaimItem>? Builds);
public sealed record EmailInput(string? Email, string? Password);
public sealed record TokenInput(string? Token);
public sealed record ResetInput(string? Token, string? Password);

public static partial class AccountValidator
{
    public const int MinPassword = 8;
    public const int MaxPassword = 128;
    public const int MaxNickname = 32;
    public const long MaxProfileId = 99_999_999_999;
    public const int MaxEmail = 254;

    // Letters, digits and _ . - (it is part of a link and a database key); starts with a letter or digit.
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{2,23}$")]
    private static partial Regex UsernamePattern();

    public static bool ValidUsername(string? username) => username is not null && UsernamePattern().IsMatch(username);

    // A sane check, not RFC 5322: ASCII local part without spaces, quotes or slashes (the email is also a Firestore document
    // id), and a domain of dot-separated labels with a top-level part. Applied after trimming and lowercasing.
    [GeneratedRegex(@"^[a-z0-9.!#$%&'*+=?^_`{|}~-]{1,64}@[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$")]
    private static partial Regex EmailPattern();

    /// <summary>The email as kept (trimmed, lowercase), or null when it is not a sane address of at most <see cref="MaxEmail"/> characters.</summary>
    public static string? NormalizeEmail(string? email)
    {
        var clean = (email ?? "").Trim().ToLowerInvariant();
        return clean.Length <= MaxEmail && !clean.StartsWith('.') && !clean.Contains("..") && !clean.Contains(".@") && EmailPattern().IsMatch(clean)
            ? clean
            : null;
    }

    public static List<string> CheckEmail(string? email, out string? clean)
    {
        clean = NormalizeEmail(email);
        return clean is null ? ["Enter a valid email address."] : [];
    }

    public static List<string> CheckRegistration(RegisterInput input, out string nickname) => CheckRegistration(input, out nickname, out _);

    public static List<string> CheckRegistration(RegisterInput input, out string nickname, out string? email)
    {
        var errors = new List<string>();
        if (!ValidUsername(input.Username))
            errors.Add("The username must have 3 to 24 letters, digits, _ . or -, starting with a letter or digit.");
        errors.AddRange(CheckEmail(input.Email, out email));
        errors.AddRange(CheckPassword(input.Password, input.Username));
        errors.AddRange(CheckProfile(input.Nickname, input.ProfileId, out nickname));
        return errors;
    }

    public static List<string> CheckPassword(string? password, string? username)
    {
        var errors = new List<string>();
        if (password is null || password.Length < MinPassword || password.Length > MaxPassword)
            errors.Add($"The password must have {MinPassword} to {MaxPassword} characters.");
        else if (string.Equals(password, username, StringComparison.OrdinalIgnoreCase))
            errors.Add("The password cannot be the username.");
        return errors;
    }

    /// <summary>The CoH3 nickname (trimmed, no control characters) and the optional Relic profile id.</summary>
    public static List<string> CheckProfile(string? nickname, long? profileId, out string clean)
    {
        var errors = new List<string>();
        clean = new string((nickname ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length is < 1 or > MaxNickname)
            errors.Add($"The CoH3 nickname must have 1 to {MaxNickname} characters.");
        if (profileId is { } id && (id < 1 || id > MaxProfileId))
            errors.Add("The profile id is the number in your coh3stats.com link (coh3stats.com/players/<id>/<name>).");
        return errors;
    }
}

/// <summary>Passwords are kept only as ASP.NET Core Identity hashes (PBKDF2 with HMAC-SHA512, salted, 100,000 rounds).</summary>
public static class Passwords
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly object User = new();
    // Checked when the username does not exist, so a wrong username takes as long as a wrong password.
    private static readonly string Dummy = Hasher.HashPassword(User, "not a real password");

    public static string Hash(string password) => Hasher.HashPassword(User, password);

    public static bool Verify(string? hash, string password) =>
        Hasher.VerifyHashedPassword(User, hash ?? Dummy, password) != PasswordVerificationResult.Failed && hash is not null;
}

/// <summary>
/// The login cookie: a random token (only its SHA-256 is stored, with the account and an expiry). HttpOnly, so page
/// scripts never see it; SameSite=Lax, so other sites cannot send it with a POST; the JSON-only API adds a CORS
/// preflight that no other origin passes.
/// </summary>
public static class Sessions
{
    public const string Cookie = "coh3_session";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    public static void Start(HttpContext context, IBuildStore store, string accountId, DateTimeOffset now)
    {
        var token = StoreKeys.NewToken();
        store.CreateSession(StoreKeys.Hash(token), accountId, now + Lifetime);
        context.Response.Cookies.Append(Cookie, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = now + Lifetime,
            IsEssential = true,
        });
    }

    public static void End(HttpContext context, IBuildStore store)
    {
        if (context.Request.Cookies.TryGetValue(Cookie, out var token) && !string.IsNullOrEmpty(token))
            store.DeleteSession(StoreKeys.Hash(token));
        context.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/", Secure = context.Request.IsHttps, SameSite = SameSiteMode.Lax });
    }

    /// <summary>The logged-in account of this request, or null (read once per request).</summary>
    public static Account? Current(HttpContext context, IBuildStore store, DateTimeOffset now)
    {
        if (context.Items.TryGetValue(nameof(Sessions), out var cached))
            return cached as Account;
        Account? account = null;
        if (context.Request.Cookies.TryGetValue(Cookie, out var token) && token is { Length: > 20 and < 100 }
            && store.SessionAccount(StoreKeys.Hash(token), now) is { } accountId)
            account = store.GetAccount(accountId);
        context.Items[nameof(Sessions)] = account;
        return account;
    }
}
