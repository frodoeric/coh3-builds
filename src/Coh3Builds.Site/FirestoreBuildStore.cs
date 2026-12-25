using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Cloud.Firestore;
using Grpc.Core;

namespace Coh3Builds.Site;

/// <summary>
/// The shared builds and likes in Firestore (native mode), for the site hosted on Google Cloud Run
/// (no lasting disk for SQLite). Same rules as <see cref="BuildStore"/>:
/// <list type="bullet">
/// <item>Collection <c>builds</c>: document id = build id. Steps are kept as one JSON string (60 steps
/// at most, far under the 1 MiB document limit). The like count is kept on the document for the list.</item>
/// <item>Collection <c>contact</c>: the contact form's messages (read them in the Firestore console).</item>
/// <item>Subcollection <c>builds/{id}/likes</c>: document id = keyed hash of the visitor id, plus the
/// keyed hash of the network. Nothing in the clear.</item>
/// </list>
/// Likes, unlikes and edits run in transactions, so the count and the per-network cap stay exact
/// even with two requests at once. The list is read whole and filtered here: fine for hundreds or a
/// few thousand builds (each listed build is one document read; the free tier gives 50,000 a day).
/// </summary>
public sealed partial class FirestoreBuildStore : IBuildStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly FirestoreDb _db;
    private readonly CollectionReference _builds;
    private readonly CollectionReference _contact;
    private readonly CollectionReference _accounts;
    private readonly CollectionReference _usernames;
    private readonly CollectionReference _sessions;
    private readonly CollectionReference _emails;
    private readonly CollectionReference _tokens;
    private readonly CollectionReference _comments;
    private readonly CollectionReference _stats;
    private readonly byte[] _likeKey;

    /// <param name="collectionPrefix">Put before the collection name, so tests can use their own collection.</param>
    public FirestoreBuildStore(FirestoreDb db, byte[] likeKey, string collectionPrefix = "")
    {
        _db = db;
        _builds = db.Collection(collectionPrefix + "builds");
        _contact = db.Collection(collectionPrefix + "contact");
        // accounts/{id} (+ saved/{buildId}); usernames/{lowercase username} → account id, which keeps usernames unique;
        // sessions/{token hash}.
        _accounts = db.Collection(collectionPrefix + "accounts");
        _usernames = db.Collection(collectionPrefix + "usernames");
        _sessions = db.Collection(collectionPrefix + "sessions");
        // emails/{lowercase email} → account id, which keeps emails unique; tokens/{token hash} (one-time email links).
        _emails = db.Collection(collectionPrefix + "emails");
        _tokens = db.Collection(collectionPrefix + "tokens");
        // comments/{id}, with the build's id in a field (FirestoreBuildStore.Comments.cs).
        _comments = db.Collection(collectionPrefix + "comments");
        // stats/{UTC day}: { uses: { buildId: n }, views: { buildId: n } }, for the admins' statistics page.
        _stats = db.Collection(collectionPrefix + "stats");
        _likeKey = likeKey;
    }

    // ---------- accounts ----------

    public Account? CreateAccount(string username, string passwordHash, string nickname, long? profileId, DateTimeOffset now, string? email = null)
    {
        if (!AccountValidator.ValidUsername(username))
            return null;
        DocumentReference? emailDoc = null;
        if (email is not null && (emailDoc = EmailDoc(email)) is null)
            return null;
        var account = new Account(StoreKeys.NewId(), username, nickname, profileId, now, emailDoc?.Id);
        var name = _usernames.Document(username.ToLowerInvariant());
        var fields = new Dictionary<string, object>
        {
            ["username"] = username,
            ["passwordHash"] = passwordHash,
            ["nickname"] = nickname,
            ["createdAt"] = Timestamp.FromDateTimeOffset(now),
        };
        if (profileId is { } id)
            fields["profileId"] = id;
        if (emailDoc is not null)
        {
            fields["email"] = emailDoc.Id;
            fields["emailVerified"] = false;
        }
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            if ((await transaction.GetSnapshotAsync(name)).Exists)
                return null;
            if (emailDoc is not null && (await transaction.GetSnapshotAsync(emailDoc)).Exists)
                return null;
            transaction.Create(name, new Dictionary<string, object> { ["accountId"] = account.Id });
            if (emailDoc is not null)
                transaction.Create(emailDoc, new Dictionary<string, object> { ["accountId"] = account.Id });
            transaction.Create(_accounts.Document(account.Id), fields);
            return account;
        }));
    }

    // The email is the document id: only one that passes the validator (no slashes, at most 254 characters) gets there.
    private DocumentReference? EmailDoc(string email) =>
        AccountValidator.NormalizeEmail(email) is { } clean ? _emails.Document(clean) : null;

    public Account? FindAccountByEmail(string email)
    {
        if (EmailDoc(email) is not { } emailDoc)
            return null;
        var entry = Wait(emailDoc.GetSnapshotAsync());
        return entry.Exists && Str(entry, "accountId") is { } id ? GetAccount(id) : null;
    }

    public EmailChange SetEmail(string accountId, string email)
    {
        if (EmailDoc(email) is not { } emailDoc || !ValidId(accountId))
            return EmailChange.Taken;
        var account = _accounts.Document(accountId);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(account);
            var old = Str(doc, "email");
            if (!doc.Exists || old == emailDoc.Id)
                return EmailChange.Unchanged;
            var entry = await transaction.GetSnapshotAsync(emailDoc);
            if (entry.Exists && Str(entry, "accountId") != accountId)
                return EmailChange.Taken;
            // The old email is free again; the new one waits for its confirmation.
            if (old is not null)
                transaction.Delete(_emails.Document(old));
            transaction.Set(emailDoc, new Dictionary<string, object> { ["accountId"] = accountId });
            transaction.Update(account, new Dictionary<string, object> { ["email"] = emailDoc.Id, ["emailVerified"] = false });
            return EmailChange.Changed;
        }));
    }

    public bool MarkEmailVerified(string accountId, string email)
    {
        if (!ValidId(accountId))
            return false;
        var account = _accounts.Document(accountId);
        var clean = email.ToLowerInvariant();
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(account);
            if (!doc.Exists || Str(doc, "email") != clean)
                return false;
            transaction.Update(account, "emailVerified", true);
            return true;
        }));
    }

    public void CreateToken(string tokenHash, AccountToken token, DateTimeOffset now)
    {
        if (!HashPattern().IsMatch(tokenHash) || !ValidId(token.AccountId))
            return;
        // The account's expired links go first (a handful at most: few are sent an hour).
        var expired = Wait(_tokens.WhereEqualTo("accountId", token.AccountId).GetSnapshotAsync()).Documents
            .Where(d => Time(d, "expiresAt") <= now).ToList();
        var batch = _db.StartBatch();
        foreach (var doc in expired)
            batch.Delete(doc.Reference);
        var fields = new Dictionary<string, object>
        {
            ["accountId"] = token.AccountId,
            ["kind"] = token.Kind,
            ["expiresAt"] = Timestamp.FromDateTimeOffset(token.ExpiresAt),
        };
        if (token.Subject is not null)
            fields["subject"] = token.Subject;
        batch.Create(_tokens.Document(tokenHash), fields);
        Wait(batch.CommitAsync());
    }

    public AccountToken? ConsumeToken(string tokenHash, string kind, DateTimeOffset now)
    {
        if (!HashPattern().IsMatch(tokenHash))
            return null;
        var reference = _tokens.Document(tokenHash);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(reference);
            if (!doc.Exists || ToToken(doc) is not { } token || token.Kind != kind)
                return null;
            if (token.ExpiresAt <= now)
            {
                transaction.Delete(reference);
                return null;
            }
            // Read before any write, as transactions require: the account's other links of this kind go too. Two requests
            // with the same link: the second one's transaction retries, finds no token, and gets nothing.
            var siblings = await transaction.GetSnapshotAsync(_tokens.WhereEqualTo("accountId", token.AccountId));
            transaction.Delete(reference);
            foreach (var sibling in siblings.Documents.Where(d => d.Id != tokenHash && Str(d, "kind") == kind))
                transaction.Delete(sibling.Reference);
            return token;
        }));
    }

    private static AccountToken? ToToken(DocumentSnapshot doc) =>
        Str(doc, "accountId") is { } account && Str(doc, "kind") is { } kind
            ? new AccountToken(account, kind, Str(doc, "subject"), Time(doc, "expiresAt"))
            : null;

    public (Account Account, string PasswordHash)? FindAccount(string username)
    {
        if (!AccountValidator.ValidUsername(username))
            return null;
        var name = Wait(_usernames.Document(username.ToLowerInvariant()).GetSnapshotAsync());
        if (!name.Exists || Str(name, "accountId") is not { } id || AccountSnapshot(id) is not { } doc)
            return null;
        return (ToAccount(doc), Str(doc, "passwordHash") ?? "");
    }

    public Account? GetAccount(string id) => AccountSnapshot(id) is { } doc ? ToAccount(doc) : null;

    // Only the two public fields are read (never the email). Ordered here, not in the query: usernames keep their case.
    public IReadOnlyList<AccountName> ListAccountNames(int limit) =>
        Wait(_accounts.Select("username", "nickname").GetSnapshotAsync()).Documents
            .Select(d => new AccountName(Str(d, "username") ?? "", Str(d, "nickname") ?? ""))
            .Where(a => a.Username.Length > 0)
            .OrderBy(a => a.Username, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, limit))
            .ToList();

    private DocumentSnapshot? AccountSnapshot(string id)
    {
        if (!ValidId(id))
            return null;
        var doc = Wait(_accounts.Document(id).GetSnapshotAsync());
        return doc.Exists ? doc : null;
    }

    private static Account ToAccount(DocumentSnapshot doc) => new(
        doc.Id, Str(doc, "username") ?? "", Str(doc, "nickname") ?? "",
        doc.TryGetValue<long>("profileId", out var profile) ? profile : null, Time(doc, "createdAt"),
        Str(doc, "email"), Bool(doc, "emailVerified"));

    public void UpdateProfile(string accountId, string nickname, long? profileId)
    {
        if (!ValidId(accountId))
            return;
        Wait(_accounts.Document(accountId).UpdateAsync(new Dictionary<string, object>
        {
            ["nickname"] = nickname,
            ["profileId"] = profileId is { } id ? id : FieldValue.Delete,
        }));
        // The account's builds show the new nickname (a few documents: what one player published).
        foreach (var chunk in Wait(_builds.WhereEqualTo("ownerId", accountId).GetSnapshotAsync()).Documents.Chunk(500))
        {
            var batch = _db.StartBatch();
            foreach (var build in chunk)
                batch.Update(build.Reference, "author", nickname);
            Wait(batch.CommitAsync());
        }
        // And so do the account's comments.
        foreach (var chunk in Wait(_comments.WhereEqualTo("accountId", accountId).GetSnapshotAsync()).Documents.Chunk(500))
        {
            var batch = _db.StartBatch();
            foreach (var comment in chunk)
                batch.Update(comment.Reference, "author", nickname);
            Wait(batch.CommitAsync());
        }
    }

    public void SetPassword(string accountId, string passwordHash)
    {
        if (ValidId(accountId))
            Wait(_accounts.Document(accountId).UpdateAsync("passwordHash", passwordHash));
    }

    public void CreateSession(string tokenHash, string accountId, DateTimeOffset expiresAt) =>
        Wait(_sessions.Document(tokenHash).CreateAsync(new Dictionary<string, object>
        {
            ["accountId"] = accountId,
            ["expiresAt"] = Timestamp.FromDateTimeOffset(expiresAt),
        }));

    public string? SessionAccount(string tokenHash, DateTimeOffset now)
    {
        if (!HashPattern().IsMatch(tokenHash))
            return null;
        var doc = Wait(_sessions.Document(tokenHash).GetSnapshotAsync());
        if (!doc.Exists)
            return null;
        if (Time(doc, "expiresAt") > now)
            return Str(doc, "accountId");
        Wait(doc.Reference.DeleteAsync());
        return null;
    }

    public void DeleteSession(string tokenHash)
    {
        if (HashPattern().IsMatch(tokenHash))
            Wait(_sessions.Document(tokenHash).DeleteAsync());
    }

    // An account has a handful of sessions (one per device and login in 30 days), 500 per batch at most anyway.
    public void DeleteSessions(string accountId)
    {
        if (!ValidId(accountId))
            return;
        foreach (var chunk in Wait(_sessions.WhereEqualTo("accountId", accountId).GetSnapshotAsync()).Documents.Chunk(500))
        {
            var batch = _db.StartBatch();
            foreach (var session in chunk)
                batch.Delete(session.Reference);
            Wait(batch.CommitAsync());
        }
    }

    public AccountToken? FindToken(string tokenHash, string kind, DateTimeOffset now)
    {
        if (!HashPattern().IsMatch(tokenHash))
            return null;
        var doc = Wait(_tokens.Document(tokenHash).GetSnapshotAsync());
        return doc.Exists && ToToken(doc) is { } token && token.Kind == kind && token.ExpiresAt > now ? token : null;
    }

    public IReadOnlyList<Build> BuildsBy(string accountId) =>
        !ValidId(accountId) ? [] : Wait(_builds.WhereEqualTo("ownerId", accountId).GetSnapshotAsync()).Documents
            .Select(ToBuild).OrderByDescending(b => b.UpdatedAt).ToList();

    public bool Claim(string buildId, string token, BuildOwner owner, string author)
    {
        if (!ValidId(buildId))
            return false;
        var build = _builds.Document(buildId);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(build);
            if (!doc.Exists || Bool(doc, "isBase") || Str(doc, "ownerId") is not null || !StoreKeys.TokenMatches(Str(doc, "editTokenHash"), token))
                return false;
            // The token stops working: from now on the account changes the build.
            transaction.Update(build, new Dictionary<string, object>
            {
                ["ownerId"] = owner.Id,
                ["ownerUsername"] = owner.Username,
                ["author"] = author,
                ["editTokenHash"] = FieldValue.Delete,
            });
            return true;
        }));
    }

    public bool SetSaved(string accountId, string buildId, bool saved, DateTimeOffset now)
    {
        if (!ValidId(accountId) || Snapshot(buildId) is null)
            return false;
        var entry = _accounts.Document(accountId).Collection("saved").Document(buildId);
        if (saved)
            Wait(entry.SetAsync(new Dictionary<string, object> { ["savedAt"] = Timestamp.FromDateTimeOffset(now) }));
        else
            Wait(entry.DeleteAsync());
        return true;
    }

    public bool IsSaved(string accountId, string buildId) =>
        ValidId(accountId) && ValidId(buildId) && Wait(_accounts.Document(accountId).Collection("saved").Document(buildId).GetSnapshotAsync()).Exists;

    public IReadOnlyList<Build> SavedBuilds(string accountId)
    {
        if (!ValidId(accountId))
            return [];
        var saved = Wait(_accounts.Document(accountId).Collection("saved").GetSnapshotAsync()).Documents
            .OrderByDescending(d => Time(d, "savedAt")).Select(d => d.Id).Where(ValidId).ToList();
        if (saved.Count == 0)
            return [];
        // One batched read for all of them; deleted builds simply do not come back.
        var docs = Wait(_db.GetAllSnapshotsAsync(saved.Select(id => _builds.Document(id))))
            .Where(d => d.Exists).ToDictionary(d => d.Id);
        return saved.Where(docs.ContainsKey).Select(id => ToBuild(docs[id])).ToList();
    }

    [GeneratedRegex("^[0-9A-F]{64}$")]
    private static partial Regex HashPattern();

    public IReadOnlyList<Build> List(string? faction, string? battlegroup, string? vsFaction, BuildSort sort = BuildSort.Top, string? mode = null)
    {
        var builds = Wait(_builds.GetSnapshotAsync()).Documents
            .Where(d => Bool(d, "isBase") || Num(d, "reports") < BuildStore.HideAtReports)
            .Select(ToBuild)
            .Where(b => (faction is null || b.Faction == faction)
                && (battlegroup is null || b.Battlegroup == battlegroup)
                && (vsFaction is null || b.VsFaction is null || b.VsFaction == vsFaction)
                && (mode is null || b.Mode is null || b.Mode == mode));
        var ordered = sort switch
        {
            BuildSort.New => builds.OrderByDescending(b => b.UpdatedAt),
            BuildSort.Used => builds.OrderByDescending(b => b.Uses).ThenByDescending(b => b.Likes).ThenByDescending(b => b.IsBase).ThenByDescending(b => b.UpdatedAt),
            _ => builds.OrderByDescending(b => b.Likes).ThenByDescending(b => b.IsBase).ThenByDescending(b => b.UpdatedAt),
        };
        return ordered.Take(200).ToList();
    }

    public Build? Get(string id) => Snapshot(id) is { } doc ? ToBuild(doc) : null;

    public LikeResult Like(string id, string visitorId, string network, DateTimeOffset now)
    {
        if (!ValidId(id))
            return LikeResult.NotFound;
        var build = _builds.Document(id);
        var likes = build.Collection("likes");
        var voter = likes.Document(Keyed("voter:" + visitorId));
        var hashedNetwork = Keyed("network:" + network);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            // All reads before any write, as Firestore transactions require.
            if (!(await transaction.GetSnapshotAsync(build)).Exists)
                return LikeResult.NotFound;
            if ((await transaction.GetSnapshotAsync(voter)).Exists)
                return LikeResult.Done;
            var fromNetwork = await transaction.GetSnapshotAsync(
                likes.WhereEqualTo("network", hashedNetwork).Limit(BuildStore.MaxLikesPerNetwork));
            if (fromNetwork.Count >= BuildStore.MaxLikesPerNetwork)
                return LikeResult.TooManyFromNetwork;
            transaction.Create(voter, new Dictionary<string, object>
            {
                ["network"] = hashedNetwork,
                ["createdAt"] = Timestamp.FromDateTimeOffset(now),
            });
            transaction.Update(build, "likes", FieldValue.Increment(1));
            return LikeResult.Done;
        }));
    }

    // One document per visitor, build and day in builds/{id}/uses (id = keyed hash, nothing in the clear), with expiresAt
    // for a Firestore TTL policy to clear the old ones; the count itself is a field of the build, raised in the same transaction.
    // Starts and page views share the subcollection: the hashed key starts with "use:" or "view:".
    public (UseResult Result, int Uses) Use(string id, string visitorId, DateTimeOffset now) => CountOnce(id, visitorId, now, "use", "uses");

    public (UseResult Result, int Views) View(string id, string visitorId, DateTimeOffset now) => CountOnce(id, visitorId, now, "view", "views");

    private (UseResult Result, int Count) CountOnce(string id, string visitorId, DateTimeOffset now, string kind, string field)
    {
        if (!ValidId(id))
            return (UseResult.NotFound, 0);
        var day = BuildStore.UseDay(now);
        var build = _builds.Document(id);
        var seen = build.Collection("uses").Document(Keyed(BuildStore.SeenKey(kind, visitorId, id, day)));
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(build);
            if (!doc.Exists)
                return (UseResult.NotFound, 0);
            var count = (int)Num(doc, field);
            if ((await transaction.GetSnapshotAsync(seen)).Exists)
                return (UseResult.AlreadyCounted, count);
            transaction.Create(seen, new Dictionary<string, object>
            {
                ["day"] = day,
                ["expiresAt"] = Timestamp.FromDateTime(now.UtcDateTime.Date.AddDays(2)),
            });
            transaction.Update(build, field, FieldValue.Increment(1));
            transaction.Set(_stats.Document(day), new Dictionary<string, object>
            {
                [field] = new Dictionary<string, object> { [id] = FieldValue.Increment(1) },
            }, SetOptions.MergeAll);
            return (UseResult.Counted, count + 1);
        }));
    }

    public IReadOnlyList<DailyCount> DailyCounts(string fromDay, string toDay)
    {
        var days = Wait(_stats.WhereGreaterThanOrEqualTo(FieldPath.DocumentId, _stats.Document(fromDay))
            .WhereLessThanOrEqualTo(FieldPath.DocumentId, _stats.Document(toDay)).GetSnapshotAsync());
        var counts = new List<DailyCount>();
        foreach (var doc in days.Documents.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            var uses = Counts(doc, "uses");
            var views = Counts(doc, "views");
            foreach (var id in uses.Keys.Union(views.Keys).Order(StringComparer.Ordinal))
                counts.Add(new DailyCount(doc.Id, id, (int)uses.GetValueOrDefault(id), (int)views.GetValueOrDefault(id)));
        }
        return counts;

        static Dictionary<string, long> Counts(DocumentSnapshot doc, string field) =>
            doc.TryGetValue<Dictionary<string, long>>(field, out var map) && map is not null ? map : [];
    }

    public bool Unlike(string id, string visitorId)
    {
        if (!ValidId(id))
            return false;
        var build = _builds.Document(id);
        var voter = build.Collection("likes").Document(Keyed("voter:" + visitorId));
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            if (!(await transaction.GetSnapshotAsync(build)).Exists)
                return false;
            if ((await transaction.GetSnapshotAsync(voter)).Exists)
            {
                transaction.Delete(voter);
                transaction.Update(build, "likes", FieldValue.Increment(-1));
            }
            return true;
        }));
    }

    public (bool Liked, int Likes) LikeState(string id, string visitorId)
    {
        if (Snapshot(id) is not { } doc)
            return (false, 0);
        var liked = Wait(doc.Reference.Collection("likes").Document(Keyed("voter:" + visitorId)).GetSnapshotAsync()).Exists;
        return (liked, (int)Num(doc, "likes"));
    }

    public (Build Build, string EditToken) Create(BuildInput input, DateTimeOffset now, string? network = null, BuildOwner? owner = null)
    {
        var token = StoreKeys.NewToken();
        var id = StoreKeys.NewId();
        var fields = Content(input, now, forUpdate: false);
        // An owned build changes only for its account, never with a token.
        if (owner is null)
            fields["editTokenHash"] = StoreKeys.Hash(token);
        else
        {
            fields["ownerId"] = owner.Id;
            fields["ownerUsername"] = owner.Username;
        }
        if (network is not null)
            fields["creatorNetwork"] = Keyed("creator:" + network);
        fields["isBase"] = false;
        fields["reports"] = 0;
        fields["likes"] = 0;
        fields["uses"] = 0;
        fields["views"] = 0;
        fields["comments"] = 0;
        fields["createdAt"] = Timestamp.FromDateTimeOffset(now);
        Wait(_builds.Document(id).CreateAsync(fields));
        return (Get(id)!, token);
    }

    // The total is a count query (one read per 1,000 builds). The recent ones are read (only two fields) and
    // filtered here: equality and range on different fields would need a composite index; and there are few,
    // since CreateGuard caps them per day.
    public CreatedCounts CountCreated(string network, DateTimeOffset since)
    {
        var total = Wait(_builds.WhereEqualTo("isBase", false).Count().GetSnapshotAsync()).Count ?? 0;
        var recent = Wait(_builds.WhereGreaterThanOrEqualTo("createdAt", Timestamp.FromDateTimeOffset(since))
                .Select("isBase", "creatorNetwork").GetSnapshotAsync()).Documents
            .Where(d => !Bool(d, "isBase")).ToList();
        var hashed = Keyed("creator:" + network);
        return new CreatedCounts((int)total, recent.Count, recent.Count(d => Str(d, "creatorNetwork") == hashed));
    }

    public ChangeResult Update(string id, string? token, BuildInput input, DateTimeOffset now, string? accountId = null)
    {
        if (!ValidId(id))
            return ChangeResult.NotFound;
        var build = _builds.Document(id);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(build);
            if (!doc.Exists)
                return ChangeResult.NotFound;
            if (!MayChange(doc, token, accountId))
                return ChangeResult.Forbidden;
            transaction.Update(build, Content(input, now, forUpdate: true));
            return ChangeResult.Done;
        }));
    }

    // An owned build: only its account. One from before accounts: only its edit token. A base build: neither.
    private static bool MayChange(DocumentSnapshot doc, string? token, string? accountId) =>
        Str(doc, "ownerId") is { } owner
            ? accountId is not null && owner == accountId
            : StoreKeys.TokenMatches(Str(doc, "editTokenHash"), token);

    public ChangeResult Delete(string id, string? token, string? accountId = null)
    {
        if (Snapshot(id) is not { } doc)
            return ChangeResult.NotFound;
        if (!MayChange(doc, token, accountId))
            return ChangeResult.Forbidden;
        // The build first (a like after this finds no build), then its likes, uses and comments, 500 per batch (the batch limit).
        Wait(doc.Reference.DeleteAsync());
        var likes = Wait(doc.Reference.Collection("likes").GetSnapshotAsync()).Documents
            .Concat(Wait(doc.Reference.Collection("uses").GetSnapshotAsync()).Documents)
            .Concat(Wait(_comments.WhereEqualTo("buildId", id).GetSnapshotAsync()).Documents);
        foreach (var chunk in likes.Chunk(500))
        {
            var batch = _db.StartBatch();
            foreach (var like in chunk)
                batch.Delete(like.Reference);
            Wait(batch.CommitAsync());
        }
        return ChangeResult.Done;
    }

    public bool Report(string id)
    {
        if (Snapshot(id) is not { } doc)
            return false;
        try
        {
            Wait(doc.Reference.UpdateAsync("reports", FieldValue.Increment(1)));
            return true;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return false;
        }
    }

    public void UpsertBase(string seedKey, BuildInput input, DateTimeOffset now)
    {
        var existing = Wait(_builds.WhereEqualTo("seedKey", seedKey).Limit(1).GetSnapshotAsync()).Documents.FirstOrDefault();
        if (existing is null)
        {
            var fields = Content(input, now, forUpdate: false);
            fields["isBase"] = true;
            fields["seedKey"] = seedKey;
            fields["reports"] = 0;
            fields["likes"] = 0;
            fields["createdAt"] = Timestamp.FromDateTimeOffset(now);
            Wait(_builds.Document(StoreKeys.NewId()).CreateAsync(fields));
            return;
        }
        // Unchanged steps and title keep their date, so a restart does not move base builds to the top of "newest".
        var same = Str(existing, "steps") == JsonSerializer.Serialize(input.Steps, Json) && Str(existing, "title") == input.Title
            && ReadLoop(existing) == input.Loop;
        Wait(existing.Reference.UpdateAsync(Content(input, same ? Time(existing, "updatedAt") : now, forUpdate: true)));
    }

    public void SaveContact(ContactMessage message)
    {
        var fields = new Dictionary<string, object>
        {
            ["kind"] = message.Kind,
            ["message"] = message.Message,
            ["createdAt"] = Timestamp.FromDateTimeOffset(message.CreatedAt),
        };
        if (message.Contact is not null)
            fields["contact"] = message.Contact;
        Wait(_contact.Document(message.Id).CreateAsync(fields));
    }

    public IReadOnlyList<ContactMessage> ListContacts() =>
        Wait(_contact.GetSnapshotAsync()).Documents
            .Select(d => new ContactMessage(d.Id, Str(d, "kind") ?? "", Str(d, "message") ?? "", Str(d, "contact"), Time(d, "createdAt")))
            .OrderByDescending(m => m.CreatedAt)
            .ToList();

    private DocumentSnapshot? Snapshot(string id)
    {
        if (!ValidId(id))
            return null;
        var doc = Wait(_builds.Document(id).GetSnapshotAsync());
        return doc.Exists ? doc : null;
    }

    // What NewId makes; anything else (slashes, long input) never reaches Firestore as a document path.
    private static bool ValidId(string id) => IdPattern().IsMatch(id);

    [GeneratedRegex("^[a-z0-9]{1,32}$")]
    private static partial Regex IdPattern();

    private string Keyed(string value) => StoreKeys.Keyed(_likeKey, value);

    // The store interface is synchronous (SQLite); ASP.NET Core has no synchronization context to deadlock on.
    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>The fields a build's author controls. On an update, a missing optional field is deleted.</summary>
    private static Dictionary<string, object> Content(BuildInput input, DateTimeOffset updatedAt, bool forUpdate)
    {
        var fields = new Dictionary<string, object>
        {
            ["title"] = input.Title,
            ["author"] = input.Author,
            ["faction"] = input.Faction,
            ["steps"] = JsonSerializer.Serialize(input.Steps, Json),
            ["updatedAt"] = Timestamp.FromDateTimeOffset(updatedAt),
        };
        void Optional(string key, object? value)
        {
            if (value is not null)
                fields[key] = value;
            else if (forUpdate)
                fields[key] = FieldValue.Delete;
        }
        Optional("battlegroup", input.Battlegroup);
        Optional("vsFaction", input.VsFaction);
        Optional("notes", input.Notes);
        Optional("loopFrom", input.Loop?.From);
        Optional("loopEvery", input.Loop?.Every);
        Optional("mode", input.Mode);
        Optional("patch", input.Patch);
        Optional("source", input.Source);
        Optional("map", input.Map);
        return fields;
    }

    private static string? Str(DocumentSnapshot doc, string field) => doc.TryGetValue<string>(field, out var value) ? value : null;

    private static long Num(DocumentSnapshot doc, string field) => doc.TryGetValue<long>(field, out var value) ? value : 0;

    private static bool Bool(DocumentSnapshot doc, string field) => doc.TryGetValue<bool>(field, out var value) && value;

    private static DateTimeOffset Time(DocumentSnapshot doc, string field) =>
        doc.TryGetValue<Timestamp>(field, out var value) ? value.ToDateTimeOffset() : DateTimeOffset.MinValue;

    private static BuildLoop? ReadLoop(DocumentSnapshot doc) =>
        doc.TryGetValue<long>("loopFrom", out var from) && doc.TryGetValue<long>("loopEvery", out var every)
            ? new BuildLoop((int)from, (int)every)
            : null;

    private static Build ToBuild(DocumentSnapshot doc) => new(
        doc.Id,
        Str(doc, "title") ?? "",
        Str(doc, "author") ?? "",
        Str(doc, "faction") ?? "",
        Str(doc, "battlegroup"),
        Str(doc, "vsFaction"),
        Str(doc, "notes"),
        JsonSerializer.Deserialize<List<BuildStep>>(Str(doc, "steps") ?? "[]", Json) ?? [],
        Bool(doc, "isBase"),
        Time(doc, "createdAt"),
        Time(doc, "updatedAt"),
        (int)Num(doc, "likes"),
        ReadLoop(doc),
        Str(doc, "ownerUsername"),
        Str(doc, "ownerId"),
        Mode: Str(doc, "mode"),
        Patch: Str(doc, "patch"),
        Source: Str(doc, "source"),
        Map: Str(doc, "map"),
        Uses: (int)Num(doc, "uses"),
        Views: (int)Num(doc, "views"),
        Comments: (int)Num(doc, "comments"));
}
