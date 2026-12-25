using Microsoft.Data.Sqlite;

namespace Coh3Builds.Site;

// Comments under builds (Comments.cs), in the same SQLite file. The count a build shows is worked out when it is read
// (LikesColumn); reports are one row per comment and account, the account only as a keyed hash.
public sealed partial class BuildStore
{
    private static void CreateCommentTables(SqliteConnection connection) => Execute(connection, """
        CREATE TABLE IF NOT EXISTS comments (
            id TEXT PRIMARY KEY,
            build_id TEXT NOT NULL,
            account_id TEXT NOT NULL,
            username TEXT NOT NULL,
            author TEXT NOT NULL,
            text TEXT NOT NULL,
            created_at TEXT NOT NULL,
            edited_at TEXT NULL,
            reports INTEGER NOT NULL DEFAULT 0,
            cleared INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS comments_build ON comments (build_id, created_at);
        CREATE INDEX IF NOT EXISTS comments_account ON comments (account_id);
        CREATE TABLE IF NOT EXISTS comment_reports (
            comment_id TEXT NOT NULL,
            reporter TEXT NOT NULL,
            PRIMARY KEY (comment_id, reporter));
        """);

    private const string CommentColumns = "id, build_id, account_id, username, author, text, created_at, edited_at, reports, cleared";

    public BuildComment? AddComment(string buildId, Account author, string text, DateTimeOffset now)
    {
        var comment = new BuildComment(StoreKeys.NewId(), buildId, author.Id, author.Username, author.Nickname, text, now.ToUniversalTime());
        using var connection = Open();
        using var command = connection.CreateCommand();
        // Only under a build that exists: one statement, so a build deleted meanwhile gets no comment.
        command.CommandText = $"""
            INSERT INTO comments ({CommentColumns})
            SELECT $id, $build, $account, $username, $author, $text, $created, NULL, 0, 0 WHERE EXISTS (SELECT 1 FROM builds WHERE id = $build)
            """;
        command.Parameters.AddWithValue("$id", comment.Id);
        command.Parameters.AddWithValue("$build", buildId);
        command.Parameters.AddWithValue("$account", author.Id);
        command.Parameters.AddWithValue("$username", author.Username);
        command.Parameters.AddWithValue("$author", author.Nickname);
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$created", comment.CreatedAt.ToString("O"));
        return command.ExecuteNonQuery() == 1 ? comment : null;
    }

    public BuildComment? GetComment(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {CommentColumns} FROM comments WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return ReadComments(command).FirstOrDefault();
    }

    public IReadOnlyList<BuildComment> Comments(string buildId, bool includeHidden)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {CommentColumns} FROM comments
            WHERE build_id = $build AND ($all = 1 OR reports - cleared < {CommentRules.HideAtReports})
            ORDER BY created_at DESC, id DESC
            LIMIT {CommentRules.MaxPerBuild}
            """;
        command.Parameters.AddWithValue("$build", buildId);
        command.Parameters.AddWithValue("$all", includeHidden ? 1 : 0);
        return ReadComments(command);
    }

    public bool EditComment(string id, string accountId, string text, DateTimeOffset now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE comments SET text = $text, edited_at = $now WHERE id = $id AND account_id = $account";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        return command.ExecuteNonQuery() == 1;
    }

    public bool DeleteComment(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM comment_reports WHERE comment_id = $id; DELETE FROM comments WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0; // reports exist only for a comment that does
    }

    public CommentReport ReportComment(string id, string reporterAccountId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT account_id FROM comments WHERE id = $id";
        read.Parameters.AddWithValue("$id", id);
        if (read.ExecuteScalar() is not string author)
            return CommentReport.NotFound;
        if (author == reporterAccountId)
            return CommentReport.Own;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO comment_reports (comment_id, reporter) VALUES ($id, $reporter);
            UPDATE comments SET reports = reports + 1 WHERE id = $id AND changes() = 1;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$reporter", Keyed("comment-reporter:" + reporterAccountId));
        var counted = command.ExecuteNonQuery() == 2; // the new report and the count
        transaction.Commit();
        return counted ? CommentReport.Counted : CommentReport.AlreadyReported;
    }

    public bool RestoreComment(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE comments SET cleared = reports WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() == 1;
    }

    private static List<BuildComment> ReadComments(SqliteCommand command)
    {
        var comments = new List<BuildComment>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            comments.Add(new BuildComment(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetString(5), DateTimeOffset.Parse(reader.GetString(6), System.Globalization.CultureInfo.InvariantCulture),
                reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7), System.Globalization.CultureInfo.InvariantCulture),
                (int)reader.GetInt64(8), (int)reader.GetInt64(9)));
        return comments;
    }
}
