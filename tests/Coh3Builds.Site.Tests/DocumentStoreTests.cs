using Coh3Builds.Site;
using Microsoft.AspNetCore.Builder;

namespace Coh3Builds.Site.Tests;

/// <summary>The rules every <see cref="IDocumentStore"/> keeps.</summary>
public abstract class DocumentStoreContract
{
    protected static readonly DateTimeOffset Now = new(2026, 12, 5, 22, 0, 0, TimeSpan.Zero);

    protected abstract IDocumentStore NewStore();

    [SkippableFact]
    public void A_document_is_created_once_then_changes_only_from_the_version_read()
    {
        var store = NewStore();
        Assert.Equal(1, store.Save("drafts", "d1", """{"a":1}""", ["acc1", "acc2"], 0, Now));
        Assert.Null(store.Save("drafts", "d1", """{"a":9}""", ["acc1"], 0, Now)); // exists already

        Assert.Equal(2, store.Save("drafts", "d1", """{"a":2}""", ["acc1", "acc2"], 1, Now.AddMinutes(1)));
        Assert.Null(store.Save("drafts", "d1", """{"a":3}""", ["acc1"], 1, Now.AddMinutes(2))); // someone wrote version 2 first

        var doc = store.Get("drafts", "d1")!;
        Assert.Equal(("""{"a":2}""", 2L, Now.AddMinutes(1)), (doc.Json, doc.Version, doc.UpdatedAt));
        Assert.Equal(["acc1", "acc2"], doc.Members.Order());
    }

    [SkippableFact]
    public void Members_list_their_documents_newest_first_and_only_in_that_collection()
    {
        var store = NewStore();
        store.Save("drafts", "old", "{}", ["acc1"], 0, Now);
        store.Save("drafts", "new", "{}", ["acc1", "acc2"], 0, Now.AddMinutes(5));
        store.Save("other", "x", "{}", ["acc1"], 0, Now);

        Assert.Equal(["new", "old"], store.ListFor("drafts", "acc1").Select(d => d.Id));
        Assert.Equal(["new"], store.ListFor("drafts", "acc2").Select(d => d.Id));

        // A member taken out stops seeing it.
        store.Save("drafts", "new", "{}", ["acc1"], 1, Now.AddMinutes(6));
        Assert.Empty(store.ListFor("drafts", "acc2"));
    }

    [SkippableFact]
    public void ListAll_returns_the_whole_collection_newest_first_up_to_the_limit()
    {
        var store = NewStore();
        store.Save("drafts", "old", "{}", ["acc1"], 0, Now);
        store.Save("drafts", "new", "{}", ["acc2"], 0, Now.AddMinutes(5));
        store.Save("drafts", "nobody", "{}", [], 0, Now.AddMinutes(2));
        store.Save("other", "x", "{}", ["acc1"], 0, Now.AddMinutes(9));

        Assert.Equal(["new", "nobody", "old"], store.ListAll("drafts").Select(d => d.Id));
        Assert.Equal(["new"], store.ListAll("drafts", 1).Select(d => d.Id));
        Assert.Empty(store.ListAll("drafts", 0));
        Assert.Empty(store.ListAll("../drafts"));
    }

    [SkippableFact]
    public void Delete_removes_it_and_bad_names_never_reach_the_database()
    {
        var store = NewStore();
        store.Save("drafts", "d1", "{}", ["acc1"], 0, Now);

        Assert.True(store.Delete("drafts", "d1"));
        Assert.False(store.Delete("drafts", "d1"));
        Assert.Null(store.Get("drafts", "d1"));
        Assert.Empty(store.ListFor("drafts", "acc1"));

        Assert.Null(store.Save("../builds", "d1", "{}", [], 0, Now));
        Assert.Null(store.Save("drafts", "a/b", "{}", [], 0, Now));
        Assert.Null(store.Save("drafts", "d2", "{}", ["a/b"], 0, Now));
        Assert.Null(store.Save("drafts", "d2", new string('x', DocumentRules.MaxJsonLength + 1), [], 0, Now));
        Assert.Null(store.Get("Drafts", "d1"));
    }
}

public sealed class SqliteDocumentStoreTests : DocumentStoreContract, IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"documents-test-{Guid.NewGuid():N}.db");

    protected override IDocumentStore NewStore() => new SqliteDocumentStore(_path);

    [Fact]
    public void Shares_the_database_file_with_the_build_store()
    {
        var builds = new BuildStore(_path);
        var documents = NewStore();
        documents.Save("drafts", "d1", "{}", ["acc1"], 0, Now);
        Assert.Empty(builds.List(null, null, null));
        Assert.NotNull(new SqliteDocumentStore(_path).Get("drafts", "d1"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }
}

/// <summary>Needs the Firestore emulator (FIRESTORE_EMULATOR_HOST), like <see cref="FirestoreBuildStoreTests"/>.</summary>
public sealed class FirestoreDocumentStoreTests : DocumentStoreContract
{
    private static readonly string? Emulator = Environment.GetEnvironmentVariable("FIRESTORE_EMULATOR_HOST");
    private readonly string _prefix = "t" + Guid.NewGuid().ToString("N")[..12];

    protected override IDocumentStore NewStore()
    {
        Skip.If(string.IsNullOrEmpty(Emulator), "Set FIRESTORE_EMULATOR_HOST to a running Firestore emulator.");
        var db = new Google.Cloud.Firestore.FirestoreDbBuilder
        {
            ProjectId = "coh3-builds-test",
            EmulatorDetection = Google.Api.Gax.EmulatorDetection.EmulatorOnly,
        }.Build();
        return new FirestoreDocumentStore(db, _prefix);
    }
}

public sealed class SiteExtensionsTests
{
    [Fact]
    public void A_missing_folder_or_files_that_are_not_modules_load_nothing()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"extensions-{Guid.NewGuid():N}");
        var app = WebApplication.CreateBuilder().Build();
        var host = new SiteExtensionHost(app, new SqliteDocumentStore(Path.Combine(folder, "x.db")),
            new BuildStore(Path.Combine(folder, "x.db")), _ => null, new TournamentAccess(null));
        try
        {
            Assert.Empty(SiteExtensions.Load(Path.Combine(folder, "missing"), host));
            File.WriteAllText(Path.Combine(folder, "notes.dll"), "not an assembly");
            Assert.Empty(SiteExtensions.Load(folder, host));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, true);
        }
    }
}
