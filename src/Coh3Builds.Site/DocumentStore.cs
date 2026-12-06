using System.Text.RegularExpressions;
using Google.Cloud.Firestore;
using Microsoft.Data.Sqlite;

namespace Coh3Builds.Site;

/// <summary>A small JSON document of an optional module (<see cref="ISiteExtension"/>), with the accounts that may list it.</summary>
public sealed record StoredDocument(string Id, string Json, IReadOnlyList<string> Members, long Version, DateTimeOffset UpdatedAt);

/// <summary>
/// Small JSON documents for the optional modules the site loads from <c>Private/extensions</c> (<see cref="SiteExtensions"/>):
/// kept by collection and id, each with a version (so two requests at once cannot both write over the same version) and the
/// account ids that see it in <see cref="ListFor"/>. What a document means is up to the module; the site never reads it.
/// SQLite locally (<see cref="SqliteDocumentStore"/>), Firestore hosted (<see cref="FirestoreDocumentStore"/>).
/// </summary>
public interface IDocumentStore
{
    StoredDocument? Get(string collection, string id);
    /// <summary>The documents of a collection that list <paramref name="accountId"/> as a member, most recently changed first.</summary>
    IReadOnlyList<StoredDocument> ListFor(string collection, string accountId);
    /// <summary>Every document of a collection, most recently changed first, at most <paramref name="limit"/> (an overview for
    /// a module's admin page; the module decides who may see it).</summary>
    IReadOnlyList<StoredDocument> ListAll(string collection, int limit = DocumentRules.MaxListAll);
    /// <summary>
    /// Writes a document only if it still is at <paramref name="expectedVersion"/> (0 = it must not exist yet); returns the
    /// new version, or null when someone else changed it first (read it again and retry) or the input is not valid.
    /// </summary>
    long? Save(string collection, string id, string json, IReadOnlyList<string> members, long expectedVersion, DateTimeOffset now);
    bool Delete(string collection, string id);
}

/// <summary>What both stores accept: names that are safe as a Firestore path segment, and a size cap.</summary>
public static partial class DocumentRules
{
    public const int MaxJsonLength = 200_000;
    public const int MaxMembers = 16;
    public const int MaxListAll = 500;

    [GeneratedRegex("^[a-z0-9_-]{1,40}$")]
    private static partial Regex CollectionPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex IdPattern();

    public static bool ValidCollection(string collection) => CollectionPattern().IsMatch(collection);
    public static bool ValidId(string id) => IdPattern().IsMatch(id);

    public static bool ValidSave(string collection, string id, string json, IReadOnlyList<string> members, long expectedVersion) =>
        ValidCollection(collection) && ValidId(id) && json.Length <= MaxJsonLength && expectedVersion >= 0
        && members.Count <= MaxMembers && members.All(ValidId);
}

public sealed class SqliteDocumentStore : IDocumentStore
{
    private readonly string _connectionString;

    public SqliteDocumentStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS documents (
                collection TEXT NOT NULL,
                id TEXT NOT NULL,
                json TEXT NOT NULL,
                version INTEGER NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (collection, id));
            CREATE TABLE IF NOT EXISTS document_members (
                collection TEXT NOT NULL,
                id TEXT NOT NULL,
                account_id TEXT NOT NULL,
                PRIMARY KEY (collection, id, account_id));
            CREATE INDEX IF NOT EXISTS document_members_account ON document_members (account_id, collection);
            """;
        command.ExecuteNonQuery();
    }

    public StoredDocument? Get(string collection, string id)
    {
        if (!DocumentRules.ValidCollection(collection) || !DocumentRules.ValidId(id))
            return null;
        using var connection = Open();
        return Read(connection, collection, id);
    }

    public IReadOnlyList<StoredDocument> ListFor(string collection, string accountId)
    {
        if (!DocumentRules.ValidCollection(collection) || !DocumentRules.ValidId(accountId))
            return [];
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id FROM documents d JOIN document_members m ON m.collection = d.collection AND m.id = d.id
            WHERE d.collection = $collection AND m.account_id = $account ORDER BY d.updated_at DESC
            """;
        command.Parameters.AddWithValue("$collection", collection);
        command.Parameters.AddWithValue("$account", accountId);
        var ids = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                ids.Add(reader.GetString(0));
        return ids.Select(id => Read(connection, collection, id)).OfType<StoredDocument>().ToList();
    }

    public IReadOnlyList<StoredDocument> ListAll(string collection, int limit = DocumentRules.MaxListAll)
    {
        if (!DocumentRules.ValidCollection(collection) || limit <= 0)
            return [];
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM documents WHERE collection = $collection ORDER BY updated_at DESC LIMIT $limit";
        command.Parameters.AddWithValue("$collection", collection);
        command.Parameters.AddWithValue("$limit", Math.Min(limit, DocumentRules.MaxListAll));
        var ids = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                ids.Add(reader.GetString(0));
        return ids.Select(id => Read(connection, collection, id)).OfType<StoredDocument>().ToList();
    }

    public long? Save(string collection, string id, string json, IReadOnlyList<string> members, long expectedVersion, DateTimeOffset now)
    {
        if (!DocumentRules.ValidSave(collection, id, json, members, expectedVersion))
            return null;
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$collection", collection);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$json", json);
        command.Parameters.AddWithValue("$expected", expectedVersion);
        command.Parameters.AddWithValue("$updated", now.ToString("O"));
        command.CommandText = expectedVersion == 0
            ? "INSERT OR IGNORE INTO documents VALUES ($collection, $id, $json, 1, $updated)"
            : "UPDATE documents SET json = $json, version = version + 1, updated_at = $updated WHERE collection = $collection AND id = $id AND version = $expected";
        if (command.ExecuteNonQuery() != 1)
            return null;
        command.CommandText = "DELETE FROM document_members WHERE collection = $collection AND id = $id";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT OR IGNORE INTO document_members VALUES ($collection, $id, $account)";
        var account = command.Parameters.Add("$account", SqliteType.Text);
        foreach (var member in members)
        {
            account.Value = member;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return expectedVersion + 1;
    }

    public bool Delete(string collection, string id)
    {
        if (!DocumentRules.ValidCollection(collection) || !DocumentRules.ValidId(id))
            return false;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM document_members WHERE collection = $collection AND id = $id;
            DELETE FROM documents WHERE collection = $collection AND id = $id;
            """;
        command.Parameters.AddWithValue("$collection", collection);
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    private static StoredDocument? Read(SqliteConnection connection, string collection, string id)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT json, version, updated_at,
                (SELECT group_concat(account_id, ' ') FROM document_members m WHERE m.collection = d.collection AND m.id = d.id)
            FROM documents d WHERE collection = $collection AND id = $id
            """;
        command.Parameters.AddWithValue("$collection", collection);
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        var members = reader.IsDBNull(3) ? [] : reader.GetString(3).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new StoredDocument(id, reader.GetString(0), members, reader.GetInt64(1), DateTimeOffset.Parse(reader.GetString(2),
            System.Globalization.CultureInfo.InvariantCulture));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}

/// <summary>Collection <c>ext_&lt;collection&gt;</c>: document id = id; fields json, members (account ids), version, updatedAt.</summary>
public sealed class FirestoreDocumentStore(FirestoreDb db, string collectionPrefix = "") : IDocumentStore
{
    private CollectionReference Collection(string collection) => db.Collection($"{collectionPrefix}ext_{collection}");

    public StoredDocument? Get(string collection, string id)
    {
        if (!DocumentRules.ValidCollection(collection) || !DocumentRules.ValidId(id))
            return null;
        var snapshot = Collection(collection).Document(id).GetSnapshotAsync().GetAwaiter().GetResult();
        return snapshot.Exists ? From(snapshot) : null;
    }

    public IReadOnlyList<StoredDocument> ListFor(string collection, string accountId)
    {
        if (!DocumentRules.ValidCollection(collection) || !DocumentRules.ValidId(accountId))
            return [];
        // Sorted here, not by the query: array-contains with an order by needs a composite index.
        var query = Collection(collection).WhereArrayContains("members", accountId).GetSnapshotAsync().GetAwaiter().GetResult();
        return query.Documents.Select(From).OrderByDescending(d => d.UpdatedAt).ToList();
    }

    public IReadOnlyList<StoredDocument> ListAll(string collection, int limit = DocumentRules.MaxListAll)
    {
        if (!DocumentRules.ValidCollection(collection) || limit <= 0)
            return [];
        // A single-field order needs no composite index.
        var query = Collection(collection).OrderByDescending("updatedAt").Limit(Math.Min(limit, DocumentRules.MaxListAll))
            .GetSnapshotAsync().GetAwaiter().GetResult();
        return query.Documents.Select(From).ToList();
    }

    public long? Save(string collection, string id, string json, IReadOnlyList<string> members, long expectedVersion, DateTimeOffset now)
    {
        if (!DocumentRules.ValidSave(collection, id, json, members, expectedVersion))
            return null;
        var document = Collection(collection).Document(id);
        return db.RunTransactionAsync(async transaction =>
        {
            var current = await transaction.GetSnapshotAsync(document);
            var version = current.Exists && current.TryGetValue<long>("version", out var v) ? v : 0;
            if (current.Exists != (expectedVersion > 0) || version != expectedVersion)
                return (long?)null;
            transaction.Set(document, new Dictionary<string, object>
            {
                ["json"] = json,
                ["members"] = members.ToArray(),
                ["version"] = expectedVersion + 1,
                ["updatedAt"] = Timestamp.FromDateTimeOffset(now),
            });
            return expectedVersion + 1;
        }).GetAwaiter().GetResult();
    }

    public bool Delete(string collection, string id)
    {
        if (!DocumentRules.ValidCollection(collection) || !DocumentRules.ValidId(id))
            return false;
        var document = Collection(collection).Document(id);
        if (!document.GetSnapshotAsync().GetAwaiter().GetResult().Exists)
            return false;
        document.DeleteAsync().GetAwaiter().GetResult();
        return true;
    }

    private static StoredDocument From(DocumentSnapshot snapshot) => new(
        snapshot.Id,
        snapshot.GetValue<string>("json"),
        snapshot.TryGetValue<string[]>("members", out var members) ? members : [],
        snapshot.GetValue<long>("version"),
        snapshot.GetValue<Timestamp>("updatedAt").ToDateTimeOffset());
}
