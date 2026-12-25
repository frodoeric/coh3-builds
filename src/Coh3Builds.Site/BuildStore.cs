using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Coh3Builds.Site;

public enum ChangeResult { Done, NotFound, Forbidden }

public enum LikeResult { Done, NotFound, TooManyFromNetwork }

/// <summary>Most liked, newest, or most started (<see cref="IBuildStore.Use"/>).</summary>
public enum BuildSort { Top, New, Used }

public enum UseResult { Counted, AlreadyCounted, NotFound }

/// <summary>What one build counted on one UTC day ("2026-12-25"): alarm starts and page views (see Stats.cs).</summary>
public sealed record DailyCount(string Day, string BuildId, int Uses, int Views);

/// <summary>
/// Where the shared builds, likes and accounts live: <see cref="BuildStore"/> (one SQLite file, local) or
/// <see cref="FirestoreBuildStore"/> (Firestore, hosted on Google Cloud Run). Same rules in both.
/// </summary>
public interface IBuildStore
{
    /// <summary>Visible builds; null filters match anything, and a build without a mode or opponent matches every one.</summary>
    IReadOnlyList<Build> List(string? faction, string? battlegroup, string? vsFaction, BuildSort sort = BuildSort.Top, string? mode = null);
    Build? Get(string id);
    LikeResult Like(string id, string visitorId, string network, DateTimeOffset now);
    bool Unlike(string id, string visitorId);
    (bool Liked, int Likes) LikeState(string id, string visitorId);
    /// <param name="network">The publisher's network (<see cref="Networks.Of"/>); only its keyed hash is kept, to count
    /// what one network publishes (<see cref="CountCreated"/>).</param>
    /// <param name="owner">The account publishing it; it alone changes the build then. Without one (tests, builds from
    /// before accounts), the returned edit token does.</param>
    (Build Build, string EditToken) Create(BuildInput input, DateTimeOffset now, string? network = null, BuildOwner? owner = null);
    /// <summary>Builds visitors published (base builds never count): all that exist, those created since
    /// <paramref name="since"/>, and those of them from <paramref name="network"/>. Read by <see cref="CreateGuard"/>.</summary>
    CreatedCounts CountCreated(string network, DateTimeOffset since);
    /// <summary>A build with an owner changes only for that account (<paramref name="accountId"/>); one without, only with its edit token.</summary>
    ChangeResult Update(string id, string? token, BuildInput input, DateTimeOffset now, string? accountId = null);
    ChangeResult Delete(string id, string? token, string? accountId = null);
    /// <summary>Counts that a visitor started the build's alarm: at most once per visitor, build and UTC day. Only a keyed
    /// hash of visitor + build + day is kept (never the visitor id). Returns the build's count after it.</summary>
    (UseResult Result, int Uses) Use(string id, string visitorId, DateTimeOffset now);
    /// <summary>Counts that a visitor opened the build's page, the same way as <see cref="Use"/>: at most once per visitor,
    /// build and UTC day, only a keyed hash kept. Returns the build's view count after it.</summary>
    (UseResult Result, int Views) View(string id, string visitorId, DateTimeOffset now);

    // ---- accounts (see Accounts.cs) ----
    /// <summary>A new account; null when the username or the email is taken (case does not matter for either). The email
    /// starts unconfirmed.</summary>
    Account? CreateAccount(string username, string passwordHash, string nickname, long? profileId, DateTimeOffset now, string? email = null);
    /// <summary>The account with this username (any case) and its password hash.</summary>
    (Account Account, string PasswordHash)? FindAccount(string username);
    Account? GetAccount(string id);
    /// <summary>Every account's username and nickname (both public), ordered by username without case, at most
    /// <paramref name="limit"/>: for a module that lets a player pick another (never the email).</summary>
    IReadOnlyList<AccountName> ListAccountNames(int limit);
    /// <summary>The account with this email (any case), or null.</summary>
    Account? FindAccountByEmail(string email);
    /// <summary>Gives the account a new email, unconfirmed, and frees the old one; <see cref="EmailChange.Taken"/> when another
    /// account has it, <see cref="EmailChange.Unchanged"/> (still confirmed, if it was) when it is the same.</summary>
    EmailChange SetEmail(string accountId, string email);
    /// <summary>Marks the account's email confirmed, only if it still is <paramref name="email"/>.</summary>
    bool MarkEmailVerified(string accountId, string email);
    /// <summary>Keeps a one-time link (only the token's hash); expired tokens of the account are dropped on the way.</summary>
    void CreateToken(string tokenHash, AccountToken token, DateTimeOffset now);
    /// <summary>Uses a one-time link, atomically: when it exists, is of <paramref name="kind"/> and has not expired, it is
    /// deleted with every other token of that kind for the account, and returned. An expired one is deleted; one of another
    /// kind is left alone. Null in every case but the first.</summary>
    AccountToken? ConsumeToken(string tokenHash, string kind, DateTimeOffset now);
    /// <summary>A live token of <paramref name="kind"/>, read without using it (to check a form before the link is spent).</summary>
    AccountToken? FindToken(string tokenHash, string kind, DateTimeOffset now);
    /// <summary>Ends every session of the account (after a password reset): it is logged out everywhere.</summary>
    void DeleteSessions(string accountId);
    /// <summary>Changes the nickname and profile id; the account's builds show the new nickname.</summary>
    void UpdateProfile(string accountId, string nickname, long? profileId);
    void SetPassword(string accountId, string passwordHash);
    void CreateSession(string tokenHash, string accountId, DateTimeOffset expiresAt);
    /// <summary>The account of a live session; an expired one is removed.</summary>
    string? SessionAccount(string tokenHash, DateTimeOffset now);
    void DeleteSession(string tokenHash);
    /// <summary>The builds an account published, newest first (hidden ones too: they are its own).</summary>
    IReadOnlyList<Build> BuildsBy(string accountId);
    /// <summary>Gives a build published before accounts to the account holding its edit token; false when it is not that
    /// build's token or the build already has an owner.</summary>
    bool Claim(string buildId, string token, BuildOwner owner, string author);
    /// <summary>Saves (or un-saves) a build in an account's profile; false when the build does not exist.</summary>
    bool SetSaved(string accountId, string buildId, bool saved, DateTimeOffset now);
    bool IsSaved(string accountId, string buildId);
    /// <summary>The builds an account saved, most recently saved first (deleted builds drop out).</summary>
    IReadOnlyList<Build> SavedBuilds(string accountId);
    bool Report(string id);
    void UpsertBase(string seedKey, BuildInput input, DateTimeOffset now);
    /// <summary>Keeps a message from the contact form (see <see cref="ContactValidator"/>).</summary>
    void SaveContact(ContactMessage message);
    /// <summary>The contact messages, newest first, for the site owner.</summary>
    IReadOnlyList<ContactMessage> ListContacts();
    /// <summary>What <see cref="Use"/> and <see cref="View"/> counted on each UTC day from <paramref name="fromDay"/> to
    /// <paramref name="toDay"/> ("yyyy-MM-dd", both included), per build; a deleted build keeps its days.</summary>
    IReadOnlyList<DailyCount> DailyCounts(string fromDay, string toDay);

    // ---- comments (see Comments.cs; who may do what is checked by the caller) ----
    /// <summary>A new comment under the build, by the account (its nickname as the author); null when the build does not exist.</summary>
    BuildComment? AddComment(string buildId, Account author, string text, DateTimeOffset now);
    BuildComment? GetComment(string id);
    /// <summary>The build's comments, newest first, at most <see cref="CommentRules.MaxPerBuild"/>; the hidden ones only
    /// with <paramref name="includeHidden"/> (for a moderator).</summary>
    IReadOnlyList<BuildComment> Comments(string buildId, bool includeHidden);
    /// <summary>Changes the text; false when the comment does not exist or is not the account's.</summary>
    bool EditComment(string id, string accountId, string text, DateTimeOffset now);
    /// <summary>Deletes the comment for good (its reports with it); false when it does not exist.</summary>
    bool DeleteComment(string id);
    /// <summary>Counts a report, once per account (only a keyed hash of it is kept); an author cannot report their own.</summary>
    CommentReport ReportComment(string id, string reporterAccountId);
    /// <summary>A moderator looked at the reports: they no longer hide it (new reports from others still can).</summary>
    bool RestoreComment(string id);
}

/// <summary>Pieces both stores share: ids, edit tokens and the keyed hashes behind likes.</summary>
internal static class StoreKeys
{
    // 12 characters from an unambiguous alphabet: short enough for a link, too many to guess.
    public static string NewId() => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 12);

    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static string Keyed(byte[] key, string value) => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)));

    public static bool TokenMatches(string? storedHash, string? token) =>
        storedHash is not null && !string.IsNullOrEmpty(token) &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(storedHash), Encoding.ASCII.GetBytes(Hash(token)));

    /// <summary>A like key given in configuration (base64, at least 32 bytes), or null.</summary>
    public static byte[]? ParseLikeKey(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;
        // A BOM or line break around it (as a secret written from PowerShell can have) is not part of the key.
        var key = Convert.FromBase64String(base64.Trim().Trim('\uFEFF').Trim());
        return key.Length >= 32 ? key : throw new InvalidOperationException("Site:LikeKey must be at least 32 bytes (base64).");
    }
}

/// <summary>
/// The shared builds, in one SQLite file. No accounts: whoever publishes a build gets an edit token
/// once (only its SHA-256 is stored) and needs it to change or delete it. Visitors can report a
/// build; at <see cref="HideAtReports"/> reports it leaves the list (base builds never do).
/// Base builds come from alarm-builds/ and are keyed by file name, so editing the file updates them.
/// Likes: one per visitor (a random id the browser keeps), stored only as a keyed hash; one network
/// (hashed address) counts at most <see cref="MaxLikesPerNetwork"/> per build, so clearing the browser
/// does not buy more likes. The key comes from <c>Site:LikeKey</c> when set, else it is made once per database.
/// </summary>
public sealed partial class BuildStore : IBuildStore
{
    public const int HideAtReports = 3;
    public const int MaxLikesPerNetwork = 3;
    // The likes and the comments everyone sees (see CommentRules.IsHidden), counted with each build read.
    private const string LikesColumn = "(SELECT COUNT(*) FROM likes WHERE likes.build_id = builds.id) AS likes, " +
        "(SELECT COUNT(*) FROM comments WHERE comments.build_id = builds.id AND comments.reports - comments.cleared < 3) AS comment_count";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;
    private readonly byte[] _likeKey;

    public BuildStore(string databasePath, byte[]? likeKey = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        using var connection = Open();
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS builds (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                author TEXT NOT NULL,
                faction TEXT NOT NULL,
                battlegroup TEXT NULL,
                vs_faction TEXT NULL,
                notes TEXT NULL,
                steps TEXT NOT NULL,
                loop TEXT NULL,
                is_base INTEGER NOT NULL DEFAULT 0,
                seed_key TEXT NULL UNIQUE,
                edit_token_hash TEXT NULL,
                reports INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS builds_faction ON builds (faction, battlegroup);
            CREATE TABLE IF NOT EXISTS likes (
                build_id TEXT NOT NULL,
                voter TEXT NOT NULL,
                network TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (build_id, voter));
            CREATE INDEX IF NOT EXISTS likes_network ON likes (build_id, network);
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS contact (
                id TEXT PRIMARY KEY,
                kind TEXT NOT NULL,
                message TEXT NOT NULL,
                contact TEXT NULL,
                created_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS accounts (
                id TEXT PRIMARY KEY,
                username TEXT NOT NULL UNIQUE COLLATE NOCASE,
                password_hash TEXT NOT NULL,
                nickname TEXT NOT NULL,
                profile_id INTEGER NULL,
                created_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sessions (
                token_hash TEXT PRIMARY KEY,
                account_id TEXT NOT NULL,
                expires_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS saved (
                account_id TEXT NOT NULL,
                build_id TEXT NOT NULL,
                saved_at TEXT NOT NULL,
                PRIMARY KEY (account_id, build_id));
            -- Who already counted today, for starts ("use:...") and page views ("view:..."): keyed hashes only.
            CREATE TABLE IF NOT EXISTS uses_seen (
                key TEXT PRIMARY KEY,
                build_id TEXT NOT NULL,
                day TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS uses_seen_day ON uses_seen (day);
            -- Starts and page views per UTC day and build, for the admins' statistics page: counts only, nobody's id.
            CREATE TABLE IF NOT EXISTS daily_counts (
                day TEXT NOT NULL,
                build_id TEXT NOT NULL,
                uses INTEGER NOT NULL DEFAULT 0,
                views INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (day, build_id));
            """);
        AddColumn(connection, "loop");
        AddColumn(connection, "creator_network");
        AddColumn(connection, "owner_id");
        AddColumn(connection, "owner_username");
        AddColumn(connection, "mode");
        AddColumn(connection, "patch");
        AddColumn(connection, "source");
        AddColumn(connection, "uses", "INTEGER NOT NULL DEFAULT 0");
        AddColumn(connection, "map");
        AddColumn(connection, "views", "INTEGER NOT NULL DEFAULT 0");
        // Emails came after accounts: older databases get the columns (SQLite cannot add a UNIQUE column, hence the index).
        AddColumn(connection, "email", table: "accounts");
        AddColumn(connection, "email_verified", "INTEGER NOT NULL DEFAULT 0", "accounts");
        Execute(connection, """
            CREATE UNIQUE INDEX IF NOT EXISTS accounts_email ON accounts (email COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS tokens (
                token_hash TEXT PRIMARY KEY,
                account_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                subject TEXT NULL,
                expires_at TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS tokens_account ON tokens (account_id, kind);
            """);
        Execute(connection, """
            CREATE INDEX IF NOT EXISTS builds_created ON builds (created_at, creator_network);
            CREATE INDEX IF NOT EXISTS builds_owner ON builds (owner_id);
            """);
        CreateCommentTables(connection);
        _likeKey = likeKey ?? LikeKey(connection);
    }

    // ---------- accounts ----------

    public Account? CreateAccount(string username, string passwordHash, string nickname, long? profileId, DateTimeOffset now, string? email = null)
    {
        email = email?.ToLowerInvariant();
        var account = new Account(StoreKeys.NewId(), username, nickname, profileId, now, email);
        using var connection = Open();
        using var command = connection.CreateCommand();
        // OR IGNORE: a taken username or email (both unique) leaves the table as it was.
        command.CommandText = """
            INSERT OR IGNORE INTO accounts (id, username, password_hash, nickname, profile_id, created_at, email, email_verified)
            VALUES ($id, $username, $hash, $nickname, $profile, $now, $email, 0)
            """;
        command.Parameters.AddWithValue("$email", (object?)email ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", account.Id);
        command.Parameters.AddWithValue("$username", username);
        command.Parameters.AddWithValue("$hash", passwordHash);
        command.Parameters.AddWithValue("$nickname", nickname);
        command.Parameters.AddWithValue("$profile", (object?)profileId ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        return command.ExecuteNonQuery() == 1 ? account : null;
    }

    public (Account Account, string PasswordHash)? FindAccount(string username)
    {
        var found = ReadAccount("username = $value", username);
        return found is { } f ? (f.Account, f.Hash) : null;
    }

    public Account? GetAccount(string id) => ReadAccount("id = $value", id)?.Account;

    private (Account Account, string Hash)? ReadAccount(string where, string value)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, username, password_hash, nickname, profile_id, created_at, email, email_verified FROM accounts WHERE {where}";
        command.Parameters.AddWithValue("$value", value);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return (new Account(reader.GetString(0), reader.GetString(1), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetInt64(4),
            DateTimeOffset.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt64(7) == 1), reader.GetString(2));
    }

    public IReadOnlyList<AccountName> ListAccountNames(int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT username, nickname FROM accounts ORDER BY username COLLATE NOCASE LIMIT $limit";
        command.Parameters.AddWithValue("$limit", Math.Max(0, limit));
        using var reader = command.ExecuteReader();
        var names = new List<AccountName>();
        while (reader.Read())
            names.Add(new AccountName(reader.GetString(0), reader.GetString(1)));
        return names;
    }

    public Account? FindAccountByEmail(string email) => ReadAccount("email = $value", email.ToLowerInvariant())?.Account;

    public EmailChange SetEmail(string accountId, string email)
    {
        email = email.ToLowerInvariant();
        using var connection = Open();
        using var command = connection.CreateCommand();
        // The same email changes nothing (and stays confirmed); another one replaces it, unconfirmed, which frees the old.
        command.CommandText = "UPDATE accounts SET email = $email, email_verified = 0 WHERE id = $id AND email IS NOT $email";
        command.Parameters.AddWithValue("$id", accountId);
        command.Parameters.AddWithValue("$email", email);
        try
        {
            return command.ExecuteNonQuery() == 1 ? EmailChange.Changed : EmailChange.Unchanged;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) // SQLITE_CONSTRAINT: another account has it
        {
            return EmailChange.Taken;
        }
    }

    public bool MarkEmailVerified(string accountId, string email)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE accounts SET email_verified = 1 WHERE id = $id AND email = $email";
        command.Parameters.AddWithValue("$id", accountId);
        command.Parameters.AddWithValue("$email", email.ToLowerInvariant());
        return command.ExecuteNonQuery() == 1;
    }

    public void CreateToken(string tokenHash, AccountToken token, DateTimeOffset now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM tokens WHERE account_id = $account AND expires_at <= $now;
            INSERT INTO tokens (token_hash, account_id, kind, subject, expires_at) VALUES ($hash, $account, $kind, $subject, $expires);
            """;
        command.Parameters.AddWithValue("$hash", tokenHash);
        command.Parameters.AddWithValue("$account", token.AccountId);
        command.Parameters.AddWithValue("$kind", token.Kind);
        command.Parameters.AddWithValue("$subject", (object?)token.Subject ?? DBNull.Value);
        command.Parameters.AddWithValue("$expires", token.ExpiresAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        command.ExecuteNonQuery();
    }

    public AccountToken? ConsumeToken(string tokenHash, string kind, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var token = ReadToken(connection, transaction, tokenHash);
        if (token is null || token.Kind != kind)
            return null;
        var live = token.ExpiresAt > now;
        using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        // Used: it and its siblings go (a link works once, and using it voids the others); expired: only it.
        delete.CommandText = live
            ? "DELETE FROM tokens WHERE token_hash = $hash OR (account_id = $account AND kind = $kind)"
            : "DELETE FROM tokens WHERE token_hash = $hash";
        delete.Parameters.AddWithValue("$hash", tokenHash);
        delete.Parameters.AddWithValue("$account", token.AccountId);
        delete.Parameters.AddWithValue("$kind", kind);
        delete.ExecuteNonQuery();
        transaction.Commit();
        return live ? token : null;
    }

    private static AccountToken? ReadToken(SqliteConnection connection, SqliteTransaction? transaction, string tokenHash)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT account_id, kind, subject, expires_at FROM tokens WHERE token_hash = $hash";
        command.Parameters.AddWithValue("$hash", tokenHash);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new AccountToken(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                DateTimeOffset.Parse(reader.GetString(3), System.Globalization.CultureInfo.InvariantCulture))
            : null;
    }

    public void UpdateProfile(string accountId, string nickname, long? profileId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE accounts SET nickname = $nickname, profile_id = $profile WHERE id = $id;
            UPDATE builds SET author = $nickname WHERE owner_id = $id;
            UPDATE comments SET author = $nickname WHERE account_id = $id;
            """;
        command.Parameters.AddWithValue("$id", accountId);
        command.Parameters.AddWithValue("$nickname", nickname);
        command.Parameters.AddWithValue("$profile", (object?)profileId ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void SetPassword(string accountId, string passwordHash)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE accounts SET password_hash = $hash WHERE id = $id";
        command.Parameters.AddWithValue("$id", accountId);
        command.Parameters.AddWithValue("$hash", passwordHash);
        command.ExecuteNonQuery();
    }

    public void CreateSession(string tokenHash, string accountId, DateTimeOffset expiresAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO sessions (token_hash, account_id, expires_at) VALUES ($hash, $account, $expires)";
        command.Parameters.AddWithValue("$hash", tokenHash);
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$expires", expiresAt.ToUniversalTime().ToString("O"));
        command.ExecuteNonQuery();
    }

    public string? SessionAccount(string tokenHash, DateTimeOffset now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT account_id, expires_at FROM sessions WHERE token_hash = $hash";
        command.Parameters.AddWithValue("$hash", tokenHash);
        string? account = null;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
                return null;
            if (DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture) > now)
                account = reader.GetString(0);
        }
        if (account is null)
            DeleteSession(tokenHash);
        return account;
    }

    public void DeleteSession(string tokenHash)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM sessions WHERE token_hash = $hash";
        command.Parameters.AddWithValue("$hash", tokenHash);
        command.ExecuteNonQuery();
    }

    public void DeleteSessions(string accountId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM sessions WHERE account_id = $account";
        command.Parameters.AddWithValue("$account", accountId);
        command.ExecuteNonQuery();
    }

    public AccountToken? FindToken(string tokenHash, string kind, DateTimeOffset now)
    {
        using var connection = Open();
        return ReadToken(connection, null, tokenHash) is { } token && token.Kind == kind && token.ExpiresAt > now ? token : null;
    }

    public IReadOnlyList<Build> BuildsBy(string accountId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT *, {LikesColumn} FROM builds WHERE owner_id = $id ORDER BY updated_at DESC";
        command.Parameters.AddWithValue("$id", accountId);
        return ReadAll(command);
    }

    public bool Claim(string buildId, string token, BuildOwner owner, string author)
    {
        using var connection = Open();
        if (CheckAccess(connection, buildId, token, null) != ChangeResult.Done)
            return false;
        using var command = connection.CreateCommand();
        // The token stops working: from now on the account changes the build.
        command.CommandText = """
            UPDATE builds SET owner_id = $owner, owner_username = $username, author = $author, edit_token_hash = NULL
            WHERE id = $id AND owner_id IS NULL AND is_base = 0
            """;
        command.Parameters.AddWithValue("$id", buildId);
        command.Parameters.AddWithValue("$owner", owner.Id);
        command.Parameters.AddWithValue("$username", owner.Username);
        command.Parameters.AddWithValue("$author", author);
        return command.ExecuteNonQuery() == 1;
    }

    public bool SetSaved(string accountId, string buildId, bool saved, DateTimeOffset now)
    {
        using var connection = Open();
        if (!Exists(connection, buildId))
            return false;
        using var command = connection.CreateCommand();
        command.CommandText = saved
            ? "INSERT OR IGNORE INTO saved (account_id, build_id, saved_at) VALUES ($account, $build, $now)"
            : "DELETE FROM saved WHERE account_id = $account AND build_id = $build";
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$build", buildId);
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        command.ExecuteNonQuery();
        return true;
    }

    public bool IsSaved(string accountId, string buildId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM saved WHERE account_id = $account AND build_id = $build)";
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$build", buildId);
        return (long)command.ExecuteScalar()! == 1;
    }

    public IReadOnlyList<Build> SavedBuilds(string accountId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT builds.*, {LikesColumn} FROM saved JOIN builds ON builds.id = saved.build_id
            WHERE saved.account_id = $account ORDER BY saved.saved_at DESC
            """;
        command.Parameters.AddWithValue("$account", accountId);
        return ReadAll(command);
    }

    public void SaveContact(ContactMessage message)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO contact (id, kind, message, contact, created_at) VALUES ($id, $kind, $message, $contact, $created)";
        command.Parameters.AddWithValue("$id", message.Id);
        command.Parameters.AddWithValue("$kind", message.Kind);
        command.Parameters.AddWithValue("$message", message.Message);
        command.Parameters.AddWithValue("$contact", (object?)message.Contact ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", message.CreatedAt.ToString("O"));
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<ContactMessage> ListContacts()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, kind, message, contact, created_at FROM contact ORDER BY created_at DESC";
        using var reader = command.ExecuteReader();
        var messages = new List<ContactMessage>();
        while (reader.Read())
            messages.Add(new ContactMessage(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture)));
        return messages;
    }

    // Databases made before a column existed (the late-game loop, the publisher's network, emails) get it.
    private static void AddColumn(SqliteConnection connection, string name, string type = "TEXT NULL", string table = "builds")
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $name";
        command.Parameters.AddWithValue("$name", name);
        if ((long)command.ExecuteScalar()! == 0)
            Execute(connection, $"ALTER TABLE {table} ADD COLUMN {name} {type}");
    }

    public (UseResult Result, int Uses) Use(string id, string visitorId, DateTimeOffset now) => CountOnce(id, visitorId, now, "use", "uses");

    public (UseResult Result, int Views) View(string id, string visitorId, DateTimeOffset now) => CountOnce(id, visitorId, now, "view", "views");

    /// <summary>Raises the build's <paramref name="column"/> once per visitor, build and UTC day (<paramref name="kind"/>
    /// keeps starts and views apart in uses_seen).</summary>
    private (UseResult Result, int Count) CountOnce(string id, string visitorId, DateTimeOffset now, string kind, string column)
    {
        var day = UseDay(now);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        // Days already over are of no use: dropped as new ones come in, so the table stays one day big.
        using (var old = connection.CreateCommand())
        {
            old.Transaction = transaction;
            old.CommandText = "DELETE FROM uses_seen WHERE day < $day";
            old.Parameters.AddWithValue("$day", day);
            old.ExecuteNonQuery();
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT OR IGNORE INTO uses_seen (key, build_id, day) SELECT $key, $id, $day WHERE EXISTS (SELECT 1 FROM builds WHERE id = $id);
            UPDATE builds SET {column} = {column} + 1 WHERE id = $id AND changes() = 1;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$day", day);
        command.Parameters.AddWithValue("$key", Keyed(SeenKey(kind, visitorId, id, day)));
        var counted = command.ExecuteNonQuery() == 2; // the new day-entry and the count
        if (counted)
        {
            using var daily = connection.CreateCommand();
            daily.Transaction = transaction;
            daily.CommandText = $"""
                INSERT INTO daily_counts (day, build_id, {column}) VALUES ($day, $id, 1)
                ON CONFLICT (day, build_id) DO UPDATE SET {column} = {column} + 1;
                """;
            daily.Parameters.AddWithValue("$day", day);
            daily.Parameters.AddWithValue("$id", id);
            daily.ExecuteNonQuery();
        }
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = $"SELECT {column} FROM builds WHERE id = $id";
        read.Parameters.AddWithValue("$id", id);
        var count = read.ExecuteScalar();
        transaction.Commit();
        return count is null ? (UseResult.NotFound, 0) : (counted ? UseResult.Counted : UseResult.AlreadyCounted, (int)(long)count);
    }

    public IReadOnlyList<DailyCount> DailyCounts(string fromDay, string toDay)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT day, build_id, uses, views FROM daily_counts WHERE day >= $from AND day <= $to ORDER BY day, build_id";
        command.Parameters.AddWithValue("$from", fromDay);
        command.Parameters.AddWithValue("$to", toDay);
        var counts = new List<DailyCount>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            counts.Add(new DailyCount(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3)));
        return counts;
    }

    /// <summary>The UTC day a use counts in ("2026-11-29").</summary>
    internal static string UseDay(DateTimeOffset now) => now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What is hashed for "this visitor already counted today": kind = "use" (a start) or "view" (a page view).</summary>
    internal static string SeenKey(string kind, string visitorId, string buildId, string day) => $"{kind}:{visitorId}:{buildId}:{day}";

    public CreatedCounts CountCreated(string network, DateTimeOffset since)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*),
                   COALESCE(SUM(created_at >= $since), 0),
                   COALESCE(SUM(created_at >= $since AND creator_network = $network), 0)
            FROM builds WHERE is_base = 0
            """;
        command.Parameters.AddWithValue("$since", since.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$network", Keyed("creator:" + network));
        using var reader = command.ExecuteReader();
        reader.Read();
        return new CreatedCounts((int)reader.GetInt64(0), (int)reader.GetInt64(1), (int)reader.GetInt64(2));
    }

    // The key behind the voter/network hashes, made once and kept with the data.
    private static byte[] LikeKey(SqliteConnection connection)
    {
        using var insert = connection.CreateCommand();
        insert.CommandText = "INSERT OR IGNORE INTO settings (key, value) VALUES ('like_key', $value)";
        insert.Parameters.AddWithValue("$value", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        insert.ExecuteNonQuery();
        using var select = connection.CreateCommand();
        select.CommandText = "SELECT value FROM settings WHERE key = 'like_key'";
        return Convert.FromBase64String((string)select.ExecuteScalar()!);
    }

    /// <summary>
    /// Visible builds; null filters match anything. <see cref="BuildSort.Top"/>: most liked first, base builds
    /// first among equals, then newest. <see cref="BuildSort.New"/>: newest first.
    /// </summary>
    public IReadOnlyList<Build> List(string? faction, string? battlegroup, string? vsFaction, BuildSort sort = BuildSort.Top, string? mode = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var order = sort switch
        {
            BuildSort.New => "updated_at DESC",
            BuildSort.Used => "uses DESC, likes DESC, is_base DESC, updated_at DESC",
            _ => "likes DESC, is_base DESC, updated_at DESC",
        };
        command.CommandText = $"""
            SELECT *, {LikesColumn} FROM builds
            WHERE (is_base = 1 OR reports < {HideAtReports})
              AND ($faction IS NULL OR faction = $faction)
              AND ($battlegroup IS NULL OR battlegroup = $battlegroup)
              AND ($vs IS NULL OR vs_faction IS NULL OR vs_faction = $vs)
              AND ($mode IS NULL OR mode IS NULL OR mode = $mode)
            ORDER BY {order}
            LIMIT 200
            """;
        command.Parameters.AddWithValue("$faction", (object?)faction ?? DBNull.Value);
        command.Parameters.AddWithValue("$battlegroup", (object?)battlegroup ?? DBNull.Value);
        command.Parameters.AddWithValue("$vs", (object?)vsFaction ?? DBNull.Value);
        command.Parameters.AddWithValue("$mode", (object?)mode ?? DBNull.Value);
        return ReadAll(command);
    }

    public Build? Get(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT *, {LikesColumn} FROM builds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return ReadAll(command).FirstOrDefault();
    }

    /// <summary>Likes a build for this visitor; liking twice changes nothing.</summary>
    /// <param name="visitorId">The random id the visitor's browser keeps.</param>
    /// <param name="network">The visitor's address; only its keyed hash is stored.</param>
    public LikeResult Like(string id, string visitorId, string network, DateTimeOffset now)
    {
        using var connection = Open();
        if (!Exists(connection, id))
            return LikeResult.NotFound;
        var voter = Keyed("voter:" + visitorId);
        // One statement, so the per-network cap holds even when two likes arrive together.
        using var insert = connection.CreateCommand();
        insert.CommandText = $"""
            INSERT OR IGNORE INTO likes (build_id, voter, network, created_at)
            SELECT $id, $voter, $network, $now
            WHERE (SELECT COUNT(*) FROM likes WHERE build_id = $id AND network = $network) < {MaxLikesPerNetwork}
            """;
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$voter", voter);
        insert.Parameters.AddWithValue("$network", Keyed("network:" + network));
        insert.Parameters.AddWithValue("$now", now.ToString("O"));
        insert.ExecuteNonQuery();
        return LikeState(id, visitorId).Liked ? LikeResult.Done : LikeResult.TooManyFromNetwork;
    }

    /// <summary>Takes this visitor's like back; false when the build does not exist.</summary>
    public bool Unlike(string id, string visitorId)
    {
        using var connection = Open();
        if (!Exists(connection, id))
            return false;
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM likes WHERE build_id = $id AND voter = $voter";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$voter", Keyed("voter:" + visitorId));
        command.ExecuteNonQuery();
        return true;
    }

    /// <summary>Whether this visitor likes the build, and how many visitors do.</summary>
    public (bool Liked, int Likes) LikeState(string id, string visitorId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS (SELECT 1 FROM likes WHERE build_id = $id AND voter = $voter),
                   (SELECT COUNT(*) FROM likes WHERE build_id = $id)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$voter", Keyed("voter:" + visitorId));
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0) == 1, (int)reader.GetInt64(1));
    }

    private static bool Exists(SqliteConnection connection, string id)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM builds WHERE id = $id)";
        command.Parameters.AddWithValue("$id", id);
        return (long)command.ExecuteScalar()! == 1;
    }

    private string Keyed(string value) => StoreKeys.Keyed(_likeKey, value);

    /// <summary>Saves a visitor's build; the token is returned only here.</summary>
    public (Build Build, string EditToken) Create(BuildInput input, DateTimeOffset now, string? network = null, BuildOwner? owner = null)
    {
        var token = StoreKeys.NewToken();
        var id = StoreKeys.NewId();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO builds (id, title, author, faction, battlegroup, vs_faction, notes, steps, loop, mode, patch, source, map, edit_token_hash, creator_network,
                owner_id, owner_username, created_at, updated_at)
            VALUES ($id, $title, $author, $faction, $battlegroup, $vs, $notes, $steps, $loop, $mode, $patch, $source, $map, $hash, $network, $owner, $username, $now, $now)
            """;
        AddContent(command, input);
        command.Parameters.AddWithValue("$id", id);
        // An owned build changes only for its account, never with a token.
        command.Parameters.AddWithValue("$hash", owner is null ? StoreKeys.Hash(token) : DBNull.Value);
        command.Parameters.AddWithValue("$network", network is null ? DBNull.Value : Keyed("creator:" + network));
        command.Parameters.AddWithValue("$owner", (object?)owner?.Id ?? DBNull.Value);
        command.Parameters.AddWithValue("$username", (object?)owner?.Username ?? DBNull.Value);
        // UTC, so the dates compare as text in CountCreated.
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        command.ExecuteNonQuery();
        return (Get(id)!, token);
    }

    public ChangeResult Update(string id, string? token, BuildInput input, DateTimeOffset now, string? accountId = null)
    {
        using var connection = Open();
        var check = CheckAccess(connection, id, token, accountId);
        if (check != ChangeResult.Done)
            return check;
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE builds SET title = $title, author = $author, faction = $faction, battlegroup = $battlegroup,
                vs_faction = $vs, notes = $notes, steps = $steps, loop = $loop, mode = $mode, patch = $patch, source = $source, map = $map, updated_at = $now
            WHERE id = $id
            """;
        AddContent(command, input);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        command.ExecuteNonQuery();
        return ChangeResult.Done;
    }

    public ChangeResult Delete(string id, string? token, string? accountId = null)
    {
        using var connection = Open();
        var check = CheckAccess(connection, id, token, accountId);
        if (check != ChangeResult.Done)
            return check;
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM likes WHERE build_id = $id; DELETE FROM saved WHERE build_id = $id; DELETE FROM uses_seen WHERE build_id = $id;
            DELETE FROM comment_reports WHERE comment_id IN (SELECT id FROM comments WHERE build_id = $id);
            DELETE FROM comments WHERE build_id = $id;
            DELETE FROM builds WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        return ChangeResult.Done;
    }

    /// <summary>Counts a report; false when the build does not exist.</summary>
    public bool Report(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE builds SET reports = reports + 1 WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Adds or refreshes a base build shipped with the site. It has no edit token: only its file changes it.</summary>
    public void UpsertBase(string seedKey, BuildInput input, DateTimeOffset now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO builds (id, title, author, faction, battlegroup, vs_faction, notes, steps, loop, mode, patch, source, map, is_base, seed_key, created_at, updated_at)
            VALUES ($id, $title, $author, $faction, $battlegroup, $vs, $notes, $steps, $loop, $mode, $patch, $source, $map, 1, $seed, $now, $now)
            ON CONFLICT (seed_key) DO UPDATE SET title = excluded.title, author = excluded.author, faction = excluded.faction,
                battlegroup = excluded.battlegroup, vs_faction = excluded.vs_faction, notes = excluded.notes, steps = excluded.steps,
                loop = excluded.loop, mode = excluded.mode, patch = excluded.patch, source = excluded.source, map = excluded.map,
                updated_at = CASE WHEN builds.steps = excluded.steps AND builds.title = excluded.title AND builds.loop IS excluded.loop
                    THEN builds.updated_at ELSE excluded.updated_at END
            """;
        AddContent(command, input);
        command.Parameters.AddWithValue("$id", StoreKeys.NewId());
        command.Parameters.AddWithValue("$seed", seedKey);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        command.ExecuteNonQuery();
    }

    // An owned build: only its account. One from before accounts: only its edit token. A base build: neither.
    private static ChangeResult CheckAccess(SqliteConnection connection, string id, string? token, string? accountId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT edit_token_hash, owner_id FROM builds WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return ChangeResult.NotFound;
        var owner = reader.IsDBNull(1) ? null : reader.GetString(1);
        var allowed = owner is not null
            ? accountId is not null && owner == accountId
            : StoreKeys.TokenMatches(reader.IsDBNull(0) ? null : reader.GetString(0), token);
        return allowed ? ChangeResult.Done : ChangeResult.Forbidden;
    }

    private static void AddContent(SqliteCommand command, BuildInput input)
    {
        command.Parameters.AddWithValue("$title", input.Title);
        command.Parameters.AddWithValue("$author", input.Author);
        command.Parameters.AddWithValue("$faction", input.Faction);
        command.Parameters.AddWithValue("$battlegroup", (object?)input.Battlegroup ?? DBNull.Value);
        command.Parameters.AddWithValue("$vs", (object?)input.VsFaction ?? DBNull.Value);
        command.Parameters.AddWithValue("$notes", (object?)input.Notes ?? DBNull.Value);
        command.Parameters.AddWithValue("$steps", JsonSerializer.Serialize(input.Steps, Json));
        command.Parameters.AddWithValue("$loop", input.Loop is null ? DBNull.Value : JsonSerializer.Serialize(input.Loop, Json));
        command.Parameters.AddWithValue("$mode", (object?)input.Mode ?? DBNull.Value);
        command.Parameters.AddWithValue("$patch", (object?)input.Patch ?? DBNull.Value);
        command.Parameters.AddWithValue("$source", (object?)input.Source ?? DBNull.Value);
        command.Parameters.AddWithValue("$map", (object?)input.Map ?? DBNull.Value);
    }

    private static List<Build> ReadAll(SqliteCommand command)
    {
        var builds = new List<Build>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            string? Nullable(string column) => reader[column] is string s ? s : null;
            builds.Add(new Build(
                (string)reader["id"], (string)reader["title"], (string)reader["author"], (string)reader["faction"],
                Nullable("battlegroup"), Nullable("vs_faction"), Nullable("notes"),
                JsonSerializer.Deserialize<List<BuildStep>>((string)reader["steps"], Json) ?? [],
                (long)reader["is_base"] == 1,
                DateTimeOffset.Parse((string)reader["created_at"], System.Globalization.CultureInfo.InvariantCulture),
                DateTimeOffset.Parse((string)reader["updated_at"], System.Globalization.CultureInfo.InvariantCulture),
                (int)(long)reader["likes"],
                Nullable("loop") is { } loop ? JsonSerializer.Deserialize<BuildLoop>(loop, Json) : null,
                Nullable("owner_username"),
                Nullable("owner_id"),
                Mode: Nullable("mode"),
                Patch: Nullable("patch"),
                Source: Nullable("source"),
                Map: Nullable("map"),
                Uses: (int)(long)reader["uses"],
                Views: (int)(long)reader["views"],
                Comments: (int)(long)reader["comment_count"]));
        }
        return builds;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
