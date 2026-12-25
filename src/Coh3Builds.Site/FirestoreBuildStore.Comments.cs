using Google.Cloud.Firestore;

namespace Coh3Builds.Site;

// Comments under builds (Comments.cs) in Firestore: collection comments/{id} with the build's id in a field (equality on one
// field: no composite index to create). The count a build shows is a field of the build ("comments"), changed in the same
// transaction as the comment whenever one appears or disappears for everyone (new, deleted, hidden by reports, restored).
// Reports: the reporters' keyed hashes in the comment (one per account).
public sealed partial class FirestoreBuildStore
{
    public BuildComment? AddComment(string buildId, Account author, string text, DateTimeOffset now)
    {
        if (!ValidId(buildId))
            return null;
        var comment = new BuildComment(StoreKeys.NewId(), buildId, author.Id, author.Username, author.Nickname, text, now.ToUniversalTime());
        var build = _builds.Document(buildId);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            if (!(await transaction.GetSnapshotAsync(build)).Exists)
                return null;
            transaction.Create(_comments.Document(comment.Id), new Dictionary<string, object>
            {
                ["buildId"] = buildId,
                ["accountId"] = author.Id,
                ["username"] = author.Username,
                ["author"] = author.Nickname,
                ["text"] = text,
                ["createdAt"] = Timestamp.FromDateTimeOffset(comment.CreatedAt),
                ["reports"] = 0,
                ["cleared"] = 0,
            });
            transaction.Update(build, "comments", FieldValue.Increment(1));
            return comment;
        }));
    }

    public BuildComment? GetComment(string id)
    {
        if (!ValidId(id))
            return null;
        var doc = Wait(_comments.Document(id).GetSnapshotAsync());
        return doc.Exists ? ToComment(doc) : null;
    }

    // Read whole and ordered here: a build has tens of comments, and ordering in the query would need a composite index.
    public IReadOnlyList<BuildComment> Comments(string buildId, bool includeHidden) =>
        !ValidId(buildId)
            ? []
            : Wait(_comments.WhereEqualTo("buildId", buildId).GetSnapshotAsync()).Documents
                .Select(ToComment)
                .Where(c => includeHidden || !c.Hidden)
                .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id, StringComparer.Ordinal)
                .Take(CommentRules.MaxPerBuild)
                .ToList();

    public bool EditComment(string id, string accountId, string text, DateTimeOffset now)
    {
        if (!ValidId(id))
            return false;
        var reference = _comments.Document(id);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(reference);
            if (!doc.Exists || Str(doc, "accountId") != accountId)
                return false;
            transaction.Update(reference, new Dictionary<string, object>
            {
                ["text"] = text,
                ["editedAt"] = Timestamp.FromDateTimeOffset(now),
            });
            return true;
        }));
    }

    public bool DeleteComment(string id)
    {
        if (!ValidId(id))
            return false;
        var reference = _comments.Document(id);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(reference);
            if (!doc.Exists)
                return false;
            var comment = ToComment(doc);
            var build = ValidId(comment.BuildId) ? await transaction.GetSnapshotAsync(_builds.Document(comment.BuildId)) : null;
            transaction.Delete(reference);
            if (!comment.Hidden && build is { Exists: true })
                transaction.Update(build.Reference, "comments", FieldValue.Increment(-1));
            return true;
        }));
    }

    public CommentReport ReportComment(string id, string reporterAccountId)
    {
        if (!ValidId(id))
            return CommentReport.NotFound;
        var reference = _comments.Document(id);
        var reporter = Keyed("comment-reporter:" + reporterAccountId);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(reference);
            if (!doc.Exists)
                return CommentReport.NotFound;
            var comment = ToComment(doc);
            if (comment.AccountId == reporterAccountId)
                return CommentReport.Own;
            if (doc.TryGetValue<List<string>>("reporters", out var reporters) && reporters.Contains(reporter))
                return CommentReport.AlreadyReported;
            // All reads before any write, as Firestore transactions require.
            var hides = !comment.Hidden && CommentRules.IsHidden(comment.Reports + 1, comment.Cleared);
            var build = hides && ValidId(comment.BuildId) ? await transaction.GetSnapshotAsync(_builds.Document(comment.BuildId)) : null;
            transaction.Update(reference, new Dictionary<string, object>
            {
                ["reports"] = FieldValue.Increment(1),
                ["reporters"] = FieldValue.ArrayUnion(reporter),
            });
            if (build is { Exists: true })
                transaction.Update(build.Reference, "comments", FieldValue.Increment(-1));
            return CommentReport.Counted;
        }));
    }

    public bool RestoreComment(string id)
    {
        if (!ValidId(id))
            return false;
        var reference = _comments.Document(id);
        return Wait(_db.RunTransactionAsync(async transaction =>
        {
            var doc = await transaction.GetSnapshotAsync(reference);
            if (!doc.Exists)
                return false;
            var comment = ToComment(doc);
            var build = comment.Hidden && ValidId(comment.BuildId) ? await transaction.GetSnapshotAsync(_builds.Document(comment.BuildId)) : null;
            transaction.Update(reference, "cleared", comment.Reports);
            if (build is { Exists: true })
                transaction.Update(build.Reference, "comments", FieldValue.Increment(1));
            return true;
        }));
    }

    private static BuildComment ToComment(DocumentSnapshot doc) => new(
        doc.Id,
        Str(doc, "buildId") ?? "",
        Str(doc, "accountId") ?? "",
        Str(doc, "username") ?? "",
        Str(doc, "author") ?? "",
        Str(doc, "text") ?? "",
        Time(doc, "createdAt"),
        doc.TryGetValue<Timestamp>("editedAt", out var edited) ? edited.ToDateTimeOffset() : null,
        (int)Num(doc, "reports"),
        (int)Num(doc, "cleared"));
}
