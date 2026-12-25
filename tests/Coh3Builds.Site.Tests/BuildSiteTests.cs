using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Coh3Builds.Site;
using Coh3Builds.GameData.Preprocessing;

namespace Coh3Builds.Site.Tests;

public sealed class BuildValidatorTests
{
    internal static readonly SiteCatalogData Catalog = new(
        Portraits: false,
        Factions:
        [
            new FactionCatalog("British",
                [
                    new CatalogUnit("Infantry Section", "infantry", 260, 0, 0, 6, 20, ["Bren Light Machine Gun"], null),
                    new CatalogUnit("ML 4.2-inch Heavy Mortar Team", "team_weapons", 300, 0, 0, 6, null, [], null),
                ],
                ["Platoon Command Post"],
                [new CatalogUpgrade("Grenade Package", 125, 15, 0, 25)],
                [
                    new CatalogBattlegroup("indian_artillery", "Indian Artillery Battlegroup", ["Infantry Section", "ML 4.2-inch Heavy Mortar Team"]),
                    new CatalogBattlegroup("polish_cavalry", "Polish Cavalry", ["Infantry Section"]),
                ]),
        ],
        Signals: new Dictionary<string, string[]> { ["otherwise"] = ["otherwise", "senão"], ["lightVehicles"] = ["if you see light vehicles", "se vir veículos leves"] });

    private static BuildInput Input(params BuildStep[] steps) =>
        new("Mortar opener", "tester", "British", null, null, null, steps);

    [Fact]
    public void Accepts_units_buildings_and_upgrades_of_the_faction_and_sorts_by_time()
    {
        var (errors, clean) = BuildValidator.Validate(Input(
            new BuildStep(60, "building", "Platoon Command Post"),
            new BuildStep(25, "unit", "Infantry Section", 2),
            new BuildStep(90, "upgrade", "Bren Light Machine Gun", Squad: "Infantry Section"),
            new BuildStep(120, "upgrade", "Grenade Package")), Catalog);

        Assert.Empty(errors);
        Assert.Equal([25, 60, 90, 120], clean.Steps.Select(s => s.At));
    }

    [Fact]
    public void Rejects_names_the_faction_does_not_have()
    {
        var (errors, _) = BuildValidator.Validate(Input(
            new BuildStep(25, "unit", "Panzergrenadier Squad"),
            new BuildStep(30, "upgrade", "Thompson Submachine Gun Package", Squad: "Infantry Section"),
            new BuildStep(40, "building", "Panzerarmee Kommand")), Catalog);

        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void A_battlegroup_removes_the_units_only_another_one_gives()
    {
        var mortar = new BuildStep(60, "unit", "ML 4.2-inch Heavy Mortar Team");
        Assert.Empty(BuildValidator.Validate(Input(mortar) with { Battlegroup = "indian artillery battlegroup" }, Catalog).Errors);
        Assert.Single(BuildValidator.Validate(Input(mortar) with { Battlegroup = "Polish Cavalry" }, Catalog).Errors);
        Assert.Single(BuildValidator.Validate(Input(mortar) with { Battlegroup = "Kriegsmarine" }, Catalog).Errors);
    }

    [Fact]
    public void Checks_sizes_and_strips_control_characters()
    {
        var (errors, clean) = BuildValidator.Validate(
            Input(new BuildStep(4000, "unit", "Infantry Section", 11)) with { Title = "  A\u0007B\u0000C  ", Author = "" }, Catalog);

        Assert.Equal("ABC", clean.Title);
        Assert.Contains(errors, e => e.Contains("author"));
        // Size errors stop before the per-step checks.
        Assert.DoesNotContain(errors, e => e.Contains("60:00"));
        var stepErrors = BuildValidator.Validate(Input(new BuildStep(4000, "unit", "Infantry Section", 11)), Catalog).Errors;
        Assert.Contains(stepErrors, e => e.Contains("60:00"));
        Assert.Contains(stepErrors, e => e.Contains("quantity"));
    }

    [Fact]
    public void Choices_use_the_fixed_signals_and_cannot_nest()
    {
        var choice = new BuildStep(90, "choice", "Choice", Options:
        [
            new BuildOption("lightVehicles", null, "upgrade", "Bren Light Machine Gun", Squad: "Infantry Section"),
            new BuildOption("whenItRains", "Wehrmacht", "unit", "Infantry Section"),
            new BuildOption("otherwise", null, "choice", "Choice"),
        ]);
        var errors = BuildValidator.Validate(Input(choice), Catalog).Errors;

        Assert.Contains(errors, e => e.Contains("whenItRains"));
        Assert.Contains(errors, e => e.Contains("cannot hold another choice"));
        Assert.Equal(2, errors.Count);
    }
}

public sealed class ModeTests
{
    private static BuildInput Input(string? mode) =>
        new("Mode test", "tester", "British", null, null, null, [new BuildStep(25, "unit", "Infantry Section")], Mode: mode);

    [Theory]
    [InlineData("1v1", "1v1")]
    [InlineData(" 4V4 ", "4v4")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_mode_is_one_of_the_four_or_none(string? mode, string? expected)
    {
        var (errors, clean) = BuildValidator.Validate(Input(mode), BuildValidatorTests.Catalog);
        Assert.Empty(errors);
        Assert.Equal(expected, clean.Mode);
    }

    [Theory]
    [InlineData("2v1")]
    [InlineData("5v5")]
    [InlineData("1v1v1")]
    public void Other_modes_are_refused(string mode) =>
        Assert.Contains(BuildValidator.Validate(Input(mode), BuildValidatorTests.Catalog).Errors, e => e.Contains("mode"));

    [Fact]
    public void Base_builds_read_their_mode_patch_and_source()
    {
        var input = BaseBuilds.Read(JsonNode.Parse("""
            { "title": "Heavy Armor", "myFaction": "British", "mode": "2v2", "patch": "3.0.2", "source": "Community tip", "steps": [] }
            """)!);
        Assert.Equal(("2v2", "3.0.2", "Community tip"), (input.Mode, input.Patch, input.Source));
    }

    [Theory]
    [InlineData("ancona_railyard_2p", "ancona_railyard_2p", true)]
    [InlineData(" Wadi_Darnah_4P ", "wadi_darnah_4p", true)]
    [InlineData("", null, true)]
    [InlineData("ancona railyard", "ancona railyard", false)]
    [InlineData("../maps", "../maps", false)]
    public void A_map_is_the_game_scenario_name(string map, string? expected, bool valid)
    {
        var (errors, clean) = BuildValidator.Validate(Input(null) with { Map = map }, BuildValidatorTests.Catalog);
        Assert.Equal(expected, clean.Map);
        Assert.Equal(valid, !errors.Any(e => e.Contains("map")));
        Assert.Contains(BuildValidator.Validate(Input(null) with { Map = new string('a', 61) }, BuildValidatorTests.Catalog).Errors, e => e.Contains("map"));
    }

    [Fact]
    public void Base_builds_read_their_map() =>
        Assert.Equal("ancona_railyard_2p", BaseBuilds.Read(JsonNode.Parse("""{ "title": "X", "myFaction": "British", "map": "ancona_railyard_2p", "steps": [] }""")!).Map);

    [Fact]
    public void A_source_is_cleaned_and_has_at_most_80_characters()
    {
        var (errors, clean) = BuildValidator.Validate(Input(null) with { Source = " From a\tstream " }, BuildValidatorTests.Catalog);
        Assert.Empty(errors);
        Assert.Equal("From astream", clean.Source);
        Assert.Contains(BuildValidator.Validate(Input(null) with { Source = new string('s', 81) }, BuildValidatorTests.Catalog).Errors,
            e => e.Contains("source"));
    }

    [Theory]
    [InlineData("3.0.4", true)]
    [InlineData("3.0", true)]
    [InlineData("10.12.100", true)]
    [InlineData("3", false)]
    [InlineData("v3.0.4", false)]
    [InlineData("3.0.4.1", false)]
    [InlineData("3.0.4-1", false)]
    [InlineData("1234567.12345", false)] // 13 characters
    public void A_patch_is_written_like_3_0_4(string patch, bool valid)
    {
        var errors = BuildValidator.Validate(Input(null) with { Patch = patch }, BuildValidatorTests.Catalog).Errors;
        Assert.Equal(valid, !errors.Any(e => e.Contains("patch")));
    }

    [Fact]
    public void An_empty_patch_is_none() =>
        Assert.Null(BuildValidator.Validate(Input(null) with { Patch = "  " }, BuildValidatorTests.Catalog).Clean.Patch);
}

public sealed class TextStepTests
{
    private static BuildInput Input(params BuildStep[] steps) =>
        new("Text opener", "tester", "British", null, null, null, steps);

    [Fact]
    public void A_text_step_is_kept_cleaned_and_a_choice_can_answer_with_text()
    {
        var (errors, clean) = BuildValidator.Validate(Input(
            new BuildStep(10, "note", "  Scout the left\u0007 flank  "),
            new BuildStep(90, "choice", "Choice", Options:
            [
                new BuildOption("lightVehicles", "Wehrmacht", "note", " Push the\u0000 center "),
                new BuildOption("otherwise", null, "unit", "Infantry Section"),
            ])), BuildValidatorTests.Catalog);

        Assert.Empty(errors);
        Assert.Equal("Scout the left flank", clean.Steps[0].Name);
        Assert.Equal("Push the center", clean.Steps[1].Options![0].Name);
    }

    [Fact]
    public void A_text_step_needs_1_to_140_characters_and_a_choice_needs_a_condition()
    {
        var errors = BuildValidator.Validate(Input(
            new BuildStep(10, "note", "   "),
            new BuildStep(20, "note", new string('a', BuildValidator.MaxNoteLength + 1)),
            new BuildStep(30, "choice", "Choice", Options: [new BuildOption(null!, null, "note", "Hold")])), BuildValidatorTests.Catalog).Errors;

        Assert.Equal(3, errors.Count);
        Assert.Equal(2, errors.Count(e => e.Contains("text step")));
        Assert.Contains(errors, e => e.Contains("unknown condition"));
    }
}

/// <summary>The rules every build store keeps; runs on SQLite always, and on Firestore when an emulator is given.</summary>
public abstract class BuildStoreContract
{
    protected abstract IBuildStore NewStore();

    protected static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    protected static BuildInput Input(string title = "Mortar opener", string? vs = "Wehrmacht") =>
        new(title, "tester", "British", null, vs, null, [new BuildStep(25, "unit", "Infantry Section", 2)]);

    [SkippableFact]
    public void Comments_are_listed_newest_first_and_counted_on_the_build()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);
        var ana = store.CreateAccount("ana", "hash", "Ana", null, Now)!;
        var bia = store.CreateAccount("bia", "hash", "Bia", null, Now)!;

        var first = store.AddComment(build.Id, ana, "Nice opener", Now)!;
        var second = store.AddComment(build.Id, bia, "Works vs DAK too", Now.AddMinutes(1))!;

        Assert.Null(store.AddComment("missing", ana, "Lost", Now));
        Assert.Equal(new[] { second.Id, first.Id }, store.Comments(build.Id, includeHidden: false).Select(c => c.Id));
        var read = store.GetComment(first.Id)!;
        Assert.Equal((build.Id, ana.Id, "ana", "Ana", "Nice opener", Now, (DateTimeOffset?)null),
            (read.BuildId, read.AccountId, read.Username, read.Author, read.Text, read.CreatedAt, read.EditedAt));
        Assert.Equal(2, store.Get(build.Id)!.Comments);
        Assert.Equal(2, Assert.Single(store.List(null, null, null)).Comments);
    }

    [SkippableFact]
    public void Only_the_author_edits_a_comment_and_a_new_nickname_renames_it()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);
        var ana = store.CreateAccount("ana", "hash", "Ana", null, Now)!;
        var bia = store.CreateAccount("bia", "hash", "Bia", null, Now)!;
        var comment = store.AddComment(build.Id, ana, "Typo hree", Now)!;

        Assert.False(store.EditComment(comment.Id, bia.Id, "Hijacked", Now.AddMinutes(1)));
        Assert.False(store.EditComment("missing", ana.Id, "Nothing", Now.AddMinutes(1)));
        Assert.True(store.EditComment(comment.Id, ana.Id, "Typo here", Now.AddMinutes(2)));
        store.UpdateProfile(ana.Id, "Ana Renamed", null);

        var edited = store.GetComment(comment.Id)!;
        Assert.Equal(("Typo here", (DateTimeOffset?)Now.AddMinutes(2), "Ana Renamed"), (edited.Text, edited.EditedAt, edited.Author));
    }

    [SkippableFact]
    public void Reports_count_once_per_account_hide_at_three_and_a_moderator_restores()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);
        var author = store.CreateAccount("author", "hash", "Author", null, Now)!;
        var comment = store.AddComment(build.Id, author, "Rude words", Now)!;
        var reporters = Enumerable.Range(0, CommentRules.HideAtReports + 1).Select(i => store.CreateAccount($"rep{i}", "hash", $"Rep {i}", null, Now)!).ToList();

        Assert.Equal(CommentReport.Own, store.ReportComment(comment.Id, author.Id));
        Assert.Equal(CommentReport.NotFound, store.ReportComment("missing", reporters[0].Id));
        Assert.Equal(CommentReport.Counted, store.ReportComment(comment.Id, reporters[0].Id));
        Assert.Equal(CommentReport.AlreadyReported, store.ReportComment(comment.Id, reporters[0].Id));
        for (var i = 1; i < CommentRules.HideAtReports; i++)
            Assert.Equal(CommentReport.Counted, store.ReportComment(comment.Id, reporters[i].Id));

        Assert.True(store.GetComment(comment.Id)!.Hidden);
        Assert.Empty(store.Comments(build.Id, includeHidden: false));
        Assert.True(Assert.Single(store.Comments(build.Id, includeHidden: true)).Hidden);
        Assert.Equal(0, store.Get(build.Id)!.Comments);

        Assert.True(store.RestoreComment(comment.Id));
        Assert.Single(store.Comments(build.Id, includeHidden: false));
        Assert.Equal(1, store.Get(build.Id)!.Comments);
        // Reports a moderator already looked at no longer count; new ones from others still do.
        Assert.Equal(CommentReport.Counted, store.ReportComment(comment.Id, reporters[CommentRules.HideAtReports].Id));
        Assert.False(store.GetComment(comment.Id)!.Hidden);
        Assert.False(store.RestoreComment("missing"));
    }

    [SkippableFact]
    public void Deleting_a_comment_or_its_build_removes_it_for_good()
    {
        var store = NewStore();
        var (build, token) = store.Create(Input(), Now);
        var ana = store.CreateAccount("ana", "hash", "Ana", null, Now)!;
        var bia = store.CreateAccount("bia", "hash", "Bia", null, Now)!;
        var kept = store.AddComment(build.Id, ana, "Kept until the build goes", Now)!;
        var gone = store.AddComment(build.Id, bia, "Deleted", Now)!;
        store.ReportComment(gone.Id, ana.Id);

        Assert.True(store.DeleteComment(gone.Id));
        Assert.False(store.DeleteComment(gone.Id));
        Assert.Null(store.GetComment(gone.Id));
        Assert.Equal(1, store.Get(build.Id)!.Comments);

        Assert.Equal(ChangeResult.Done, store.Delete(build.Id, token));
        Assert.Null(store.GetComment(kept.Id));
        Assert.Empty(store.Comments(build.Id, includeHidden: true));
    }

    [SkippableFact]
    public void Only_the_edit_token_changes_or_deletes_a_build()
    {
        var store = NewStore();
        var (build, token) = store.Create(Input(), Now);

        Assert.Equal(ChangeResult.Forbidden, store.Update(build.Id, null, Input("hijacked"), Now));
        Assert.Equal(ChangeResult.Forbidden, store.Update(build.Id, token + "x", Input("hijacked"), Now));
        Assert.Equal(ChangeResult.Done, store.Update(build.Id, token, Input("v2"), Now.AddMinutes(1)));
        Assert.Equal("v2", store.Get(build.Id)!.Title);
        Assert.Equal(ChangeResult.NotFound, store.Delete("missing", token));
        Assert.Equal(ChangeResult.Done, store.Delete(build.Id, token));
        Assert.Null(store.Get(build.Id));
    }

    [SkippableFact]
    public void Filters_and_hides_after_enough_reports_but_never_base_builds()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);
        store.UpsertBase("indian-artillery-1v1", Input("Base build", vs: null), Now);

        Assert.Equal(2, store.List("British", null, "Wehrmacht").Count);
        // A build for any opponent matches every opponent filter; one made against Wehrmacht does not match DAK.
        Assert.True(Assert.Single(store.List("British", null, "AfrikaKorps")).IsBase);
        Assert.Empty(store.List("Americans", null, null));

        for (var i = 0; i < BuildStore.HideAtReports; i++)
            store.Report(build.Id);
        var listed = store.List(null, null, null);
        Assert.DoesNotContain(listed, b => b.Id == build.Id);
        Assert.Contains(listed, b => b.IsBase);
    }

    [SkippableFact]
    public void A_base_build_is_updated_from_its_file_not_duplicated()
    {
        var store = NewStore();
        store.UpsertBase("indian-artillery-1v1", Input("First"), Now);
        store.UpsertBase("indian-artillery-1v1", Input("Second"), Now.AddDays(1));

        var build = Assert.Single(store.List(null, null, null));
        Assert.Equal("Second", build.Title);
        Assert.Equal(ChangeResult.Forbidden, store.Update(build.Id, "anything", Input("hijacked"), Now));
    }

    [SkippableFact]
    public void The_late_game_loop_is_saved_changed_and_cleared()
    {
        var store = NewStore();
        var (build, token) = store.Create(Input() with { Loop = new BuildLoop(1200, 180) }, Now);
        Assert.Equal(new BuildLoop(1200, 180), store.Get(build.Id)!.Loop);

        store.Update(build.Id, token, Input() with { Loop = new BuildLoop(900, 240) }, Now);
        Assert.Equal(new BuildLoop(900, 240), store.Get(build.Id)!.Loop);

        store.Update(build.Id, token, Input(), Now);
        Assert.Null(store.Get(build.Id)!.Loop);

        // A base build whose file only changed the loop is updated too.
        store.UpsertBase("late", Input("Late", vs: null), Now);
        store.UpsertBase("late", Input("Late", vs: null) with { Loop = new BuildLoop(1200, 180) }, Now.AddDays(1));
        var based = Assert.Single(store.List(null, null, null), b => b.IsBase);
        Assert.Equal((new BuildLoop(1200, 180), Now.AddDays(1)), (based.Loop, based.UpdatedAt));
    }

    [SkippableFact]
    public void A_visitor_likes_once_and_can_take_it_back()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);

        Assert.Equal(LikeResult.Done, store.Like(build.Id, "visitor-aaaaaaaaaaaa", "10.0.0.1", Now));
        Assert.Equal(LikeResult.Done, store.Like(build.Id, "visitor-aaaaaaaaaaaa", "10.0.0.1", Now));
        Assert.Equal((true, 1), store.LikeState(build.Id, "visitor-aaaaaaaaaaaa"));
        Assert.Equal(1, store.Get(build.Id)!.Likes);

        Assert.True(store.Unlike(build.Id, "visitor-aaaaaaaaaaaa"));
        Assert.Equal((false, 0), store.LikeState(build.Id, "visitor-aaaaaaaaaaaa"));
        Assert.Equal(LikeResult.NotFound, store.Like("missing", "visitor-aaaaaaaaaaaa", "10.0.0.1", Now));
        Assert.False(store.Unlike("missing", "visitor-aaaaaaaaaaaa"));
    }

    [SkippableFact]
    public void One_network_counts_a_few_likes_per_build_not_one_per_cleared_browser()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);

        for (var i = 0; i < BuildStore.MaxLikesPerNetwork; i++)
            Assert.Equal(LikeResult.Done, store.Like(build.Id, $"visitor-{i:D12}", "10.0.0.1", Now));
        Assert.Equal(LikeResult.TooManyFromNetwork, store.Like(build.Id, "visitor-next00000000", "10.0.0.1", Now));
        Assert.Equal(LikeResult.Done, store.Like(build.Id, "visitor-next00000000", "10.0.0.2", Now));
        Assert.Equal(BuildStore.MaxLikesPerNetwork + 1, store.Get(build.Id)!.Likes);
    }

    [SkippableFact]
    public void The_most_liked_come_first_then_base_builds_and_newest_sort_ignores_likes()
    {
        var store = NewStore();
        store.UpsertBase("indian-artillery-1v1", Input("Base build", vs: null), Now);
        var (older, _) = store.Create(Input("Older"), Now.AddMinutes(1));
        store.Create(Input("Newer"), Now.AddMinutes(2));
        store.Like(older.Id, "visitor-aaaaaaaaaaaa", "10.0.0.1", Now);

        Assert.Equal(["Older", "Base build", "Newer"], store.List(null, null, null).Select(b => b.Title));
        Assert.Equal(["Newer", "Older", "Base build"], store.List(null, null, null, BuildSort.New).Select(b => b.Title));
    }

    [SkippableFact]
    public void The_mode_is_saved_changed_and_a_build_without_one_matches_every_mode_filter()
    {
        var store = NewStore();
        var (duel, token) = store.Create(Input("Duel") with { Mode = "1v1" }, Now);
        store.Create(Input("Anything"), Now);
        store.UpsertBase("team", Input("Team", vs: null) with { Mode = "2v2" }, Now);

        Assert.Equal("1v1", store.Get(duel.Id)!.Mode);
        Assert.Equal(["Anything", "Duel"], store.List(null, null, null, mode: "1v1").Select(b => b.Title).Order());
        Assert.Equal(["Anything", "Team"], store.List(null, null, null, mode: "2v2").Select(b => b.Title).Order());
        Assert.Equal(3, store.List(null, null, null).Count);

        store.Update(duel.Id, token, Input("Duel"), Now);
        Assert.Null(store.Get(duel.Id)!.Mode);
    }

    [SkippableFact]
    public void The_patch_is_saved_changed_and_cleared()
    {
        var store = NewStore();
        var (build, token) = store.Create(Input() with { Patch = "3.0.2" }, Now);
        Assert.Equal("3.0.2", store.Get(build.Id)!.Patch);

        store.Update(build.Id, token, Input() with { Patch = "3.0.4" }, Now);
        Assert.Equal("3.0.4", store.Get(build.Id)!.Patch);
        store.Update(build.Id, token, Input(), Now);
        Assert.Null(store.Get(build.Id)!.Patch);

        store.UpsertBase("patched", Input("Base", vs: null) with { Patch = "3.0.1" }, Now);
        store.UpsertBase("patched", Input("Base", vs: null) with { Patch = "3.0.3" }, Now);
        Assert.Equal("3.0.3", Assert.Single(store.List(null, null, null), b => b.IsBase).Patch);
    }

    [SkippableFact]
    public void The_source_is_saved_changed_and_cleared()
    {
        var store = NewStore();
        var (build, token) = store.Create(Input() with { Source = "Imported from a replay" }, Now);
        Assert.Equal("Imported from a replay", store.Get(build.Id)!.Source);
        store.Update(build.Id, token, Input(), Now);
        Assert.Null(store.Get(build.Id)!.Source);

        store.UpsertBase("sourced", Input("Base", vs: null) with { Source = "Community tip" }, Now);
        Assert.Equal("Community tip", Assert.Single(store.List(null, null, null), b => b.IsBase).Source);
    }

    [SkippableFact]
    public void A_start_counts_once_per_visitor_build_and_day()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);
        var (other, _) = store.Create(Input("Other"), Now);
        Assert.Equal(0, store.Get(build.Id)!.Uses);

        Assert.Equal((UseResult.Counted, 1), store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now));
        Assert.Equal((UseResult.AlreadyCounted, 1), store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now.AddHours(11)));
        Assert.Equal((UseResult.Counted, 2), store.Use(build.Id, "visitor-bbbbbbbbbbbb", Now));
        // The same visitor on another build, and the next UTC day, count again.
        Assert.Equal((UseResult.Counted, 1), store.Use(other.Id, "visitor-aaaaaaaaaaaa", Now));
        Assert.Equal((UseResult.Counted, 3), store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now.AddHours(12)));
        Assert.Equal((UseResult.AlreadyCounted, 3), store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now.AddHours(13)));
        Assert.Equal((UseResult.NotFound, 0), store.Use("missing", "visitor-aaaaaaaaaaaa", Now));
        Assert.Equal(3, store.Get(build.Id)!.Uses);
    }

    [SkippableFact]
    public void A_page_view_counts_once_per_visitor_build_and_day_apart_from_starts()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);
        Assert.Equal(0, store.Get(build.Id)!.Views);

        Assert.Equal((UseResult.Counted, 1), store.View(build.Id, "visitor-aaaaaaaaaaaa", Now));
        Assert.Equal((UseResult.AlreadyCounted, 1), store.View(build.Id, "visitor-aaaaaaaaaaaa", Now.AddHours(11)));
        // A start by the same visitor the same day is its own count, and does not spend the view.
        Assert.Equal((UseResult.Counted, 1), store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now));
        Assert.Equal((UseResult.Counted, 2), store.View(build.Id, "visitor-bbbbbbbbbbbb", Now));
        Assert.Equal((UseResult.Counted, 3), store.View(build.Id, "visitor-aaaaaaaaaaaa", Now.AddHours(12)));
        Assert.Equal((UseResult.NotFound, 0), store.View("missing", "visitor-aaaaaaaaaaaa", Now));
        var saved = store.Get(build.Id)!;
        Assert.Equal((3, 1), (saved.Views, saved.Uses));
    }

    [SkippableFact]
    public void Starts_and_views_are_kept_per_day_and_build()
    {
        var store = NewStore();
        var (build, _) = store.Create(Input(), Now);
        var (other, otherToken) = store.Create(Input("Other"), Now);
        var nextDay = Now.AddDays(1);

        store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now);
        store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now.AddHours(1)); // already counted: not a second one
        store.Use(build.Id, "visitor-bbbbbbbbbbbb", Now);
        store.View(build.Id, "visitor-aaaaaaaaaaaa", Now);
        store.View(other.Id, "visitor-aaaaaaaaaaaa", Now);
        store.View(build.Id, "visitor-aaaaaaaaaaaa", nextDay);
        store.Use("missing", "visitor-aaaaaaaaaaaa", Now);

        var expected = new[]
        {
            new DailyCount("2026-11-19", build.Id, 2, 1), new DailyCount("2026-11-19", other.Id, 0, 1),
            new DailyCount("2026-11-20", build.Id, 0, 1),
        }.OrderBy(c => c.Day, StringComparer.Ordinal).ThenBy(c => c.BuildId, StringComparer.Ordinal);
        Assert.Equal(expected, store.DailyCounts("2026-11-19", "2026-11-20"));
        Assert.Equal(new DailyCount("2026-11-20", build.Id, 0, 1), Assert.Single(store.DailyCounts("2026-11-20", "2026-12-31")));
        Assert.Empty(store.DailyCounts("2026-11-01", "2026-11-18"));

        // The report lists every day of the period, and a deleted build keeps its numbers without a title.
        Assert.Equal(ChangeResult.Done, store.Delete(other.Id, otherToken));
        var report = SiteStats.Report(store, 3, nextDay);
        Assert.Equal(("2026-11-18", "2026-11-20", 2, 3), (report.From, report.To, report.Uses, report.Views));
        Assert.Equal(new[] { new StatsDay("2026-11-18", 0, 0), new StatsDay("2026-11-19", 2, 2), new StatsDay("2026-11-20", 0, 1) }, report.Days);
        Assert.Equal(new[] { new StatsBuild(build.Id, "Mortar opener", 2, 2), new StatsBuild(other.Id, null, 0, 1) }, report.Builds);
        Assert.Equal(SiteStats.MaxDays, SiteStats.Report(store, 100000, nextDay).Days.Count);
    }

    [SkippableFact]
    public void Most_used_sorts_by_starts_then_likes()
    {
        var store = NewStore();
        var (liked, _) = store.Create(Input("Liked"), Now);
        var (used, _) = store.Create(Input("Used"), Now.AddMinutes(1));
        store.Create(Input("Neither"), Now.AddMinutes(2));
        store.Like(liked.Id, "visitor-aaaaaaaaaaaa", "10.0.0.1", Now);
        store.Use(used.Id, "visitor-aaaaaaaaaaaa", Now);
        store.Use(used.Id, "visitor-bbbbbbbbbbbb", Now);

        Assert.Equal(["Used", "Liked", "Neither"], store.List(null, null, null, BuildSort.Used).Select(b => b.Title));
        Assert.Equal(["Liked", "Neither", "Used"], store.List(null, null, null).Select(b => b.Title));
    }

    [SkippableFact]
    public void The_map_is_saved_changed_and_cleared()
    {
        var store = NewStore();
        var (build, token) = store.Create(Input() with { Map = "ancona_railyard_2p" }, Now);
        Assert.Equal("ancona_railyard_2p", store.Get(build.Id)!.Map);
        store.Update(build.Id, token, Input(), Now);
        Assert.Null(store.Get(build.Id)!.Map);

        store.UpsertBase("mapped", Input("Base", vs: null) with { Map = "wadi_darnah_4p" }, Now);
        Assert.Equal("wadi_darnah_4p", Assert.Single(store.List(null, null, null), b => b.IsBase).Map);
    }

    [SkippableFact]
    public void Contact_messages_are_kept_newest_first_with_or_without_a_contact()
    {
        var store = NewStore();
        store.SaveContact(new ContactMessage("c1first", "problem", "The alarm stops at 20:00.", null, Now));
        store.SaveContact(new ContactMessage("c2second", "suggestion", "Add a USF 2v2 build.", "someone#1234", Now.AddMinutes(5)));

        var messages = store.ListContacts();
        Assert.Equal(["c2second", "c1first"], messages.Select(m => m.Id));
        Assert.Equal(("suggestion", "someone#1234", Now.AddMinutes(5)), (messages[0].Kind, messages[0].Contact, messages[0].CreatedAt));
        Assert.Null(messages[1].Contact);
    }

    [SkippableFact]
    public void Accounts_have_unique_usernames_in_any_case_and_keep_the_profile()
    {
        var store = NewStore();
        var account = store.CreateAccount("Frodo_eric", "hash-1", "frodoeric", 1373102, Now)!;

        Assert.Null(store.CreateAccount("frodo_ERIC", "hash-2", "someone", null, Now));
        var found = store.FindAccount("FRODO_eric")!.Value;
        Assert.Equal((account.Id, "Frodo_eric", "frodoeric", (long?)1373102, "hash-1"),
            (found.Account.Id, found.Account.Username, found.Account.Nickname, found.Account.ProfileId, found.PasswordHash));
        Assert.Equal("https://coh3stats.com/players/1373102/frodoeric", store.GetAccount(account.Id)!.Coh3StatsUrl);
        Assert.Null(store.FindAccount("nobody"));
        Assert.Null(store.GetAccount("missing"));

        store.SetPassword(account.Id, "hash-3");
        Assert.Equal("hash-3", store.FindAccount("frodo_eric")!.Value.PasswordHash);
    }

    [SkippableFact]
    public void Account_names_list_usernames_and_nicknames_by_username_without_the_email()
    {
        var store = NewStore();
        store.CreateAccount("zulu", "hash", "Zulu Nick", null, Now, "zulu@example.com");
        store.CreateAccount("Alpha", "hash", "Alpha Nick", 42, Now);
        store.CreateAccount("bravo", "hash", "Bravo Nick", null, Now);

        Assert.Equal([new AccountName("Alpha", "Alpha Nick"), new AccountName("bravo", "Bravo Nick"), new AccountName("zulu", "Zulu Nick")],
            store.ListAccountNames(10));
        Assert.Equal(["Alpha", "bravo"], store.ListAccountNames(2).Select(a => a.Username));
    }

    [SkippableFact]
    public void Sessions_last_until_they_expire_or_end()
    {
        var store = NewStore();
        var account = store.CreateAccount("player1", "hash", "Player", null, Now)!;
        var live = StoreKeys.Hash("token-live");
        var old = StoreKeys.Hash("token-old");
        store.CreateSession(live, account.Id, Now.AddDays(30));
        store.CreateSession(old, account.Id, Now.AddMinutes(-1));

        Assert.Equal(account.Id, store.SessionAccount(live, Now));
        Assert.Null(store.SessionAccount(old, Now));
        Assert.Null(store.SessionAccount(StoreKeys.Hash("never-made"), Now));
        store.DeleteSession(live);
        Assert.Null(store.SessionAccount(live, Now));
    }

    [SkippableFact]
    public void An_owned_build_changes_only_for_its_account_and_follows_the_nickname()
    {
        var store = NewStore();
        var owner = store.CreateAccount("owner", "hash", "Owner Nick", null, Now)!;
        var other = store.CreateAccount("other", "hash", "Other", null, Now)!;
        var (build, token) = store.Create(Input() with { Author = owner.Nickname }, Now, "10.0.0.1", new BuildOwner(owner.Id, owner.Username));

        Assert.Equal("owner", build.OwnerUsername);
        Assert.Equal(ChangeResult.Forbidden, store.Update(build.Id, token, Input("by token"), Now));
        Assert.Equal(ChangeResult.Forbidden, store.Update(build.Id, null, Input("by other"), Now, other.Id));
        Assert.Equal(ChangeResult.Done, store.Update(build.Id, null, Input("v2") with { Author = owner.Nickname }, Now.AddMinutes(1), owner.Id));
        Assert.Equal(["v2"], store.BuildsBy(owner.Id).Select(b => b.Title));
        Assert.Empty(store.BuildsBy(other.Id));

        store.UpdateProfile(owner.Id, "New Nick", 42);
        Assert.Equal(("New Nick", (long?)42), (store.GetAccount(owner.Id)!.Nickname, store.GetAccount(owner.Id)!.ProfileId));
        Assert.Equal("New Nick", store.Get(build.Id)!.Author);

        Assert.Equal(ChangeResult.Forbidden, store.Delete(build.Id, token, other.Id));
        Assert.Equal(ChangeResult.Done, store.Delete(build.Id, null, owner.Id));
    }

    [SkippableFact]
    public void A_build_from_before_accounts_moves_to_the_account_holding_its_token()
    {
        var store = NewStore();
        var account = store.CreateAccount("claimer", "hash", "Claimer", null, Now)!;
        var owner = new BuildOwner(account.Id, account.Username);
        var (build, token) = store.Create(Input(), Now);
        store.UpsertBase("base-x", Input("Base", vs: null), Now);
        var baseBuild = store.List(null, null, null).Single(b => b.IsBase);

        Assert.False(store.Claim(build.Id, token + "x", owner, "Claimer"));
        Assert.True(store.Claim(build.Id, token, owner, "Claimer"));
        Assert.False(store.Claim(build.Id, token, owner, "Claimer"));
        Assert.False(store.Claim(baseBuild.Id, token, owner, "Claimer"));
        Assert.Equal(("claimer", "Claimer"), (store.Get(build.Id)!.OwnerUsername, store.Get(build.Id)!.Author));
        // The token no longer changes it; the account does.
        Assert.Equal(ChangeResult.Forbidden, store.Update(build.Id, token, Input("by token"), Now));
        Assert.Equal(ChangeResult.Done, store.Update(build.Id, null, Input("mine"), Now, account.Id));
    }

    [SkippableFact]
    public void Saved_builds_come_back_newest_saved_first_and_deleted_ones_drop_out()
    {
        var store = NewStore();
        var account = store.CreateAccount("saver", "hash", "Saver", null, Now)!;
        var (first, firstToken) = store.Create(Input("First"), Now);
        var (second, _) = store.Create(Input("Second"), Now);

        Assert.True(store.SetSaved(account.Id, first.Id, true, Now));
        Assert.True(store.SetSaved(account.Id, second.Id, true, Now.AddMinutes(1)));
        Assert.False(store.SetSaved(account.Id, "missing", true, Now));
        Assert.True(store.IsSaved(account.Id, first.Id));
        Assert.Equal(["Second", "First"], store.SavedBuilds(account.Id).Select(b => b.Title));

        Assert.True(store.SetSaved(account.Id, second.Id, false, Now));
        Assert.False(store.IsSaved(account.Id, second.Id));
        store.Delete(first.Id, firstToken);
        Assert.Empty(store.SavedBuilds(account.Id));
    }

    [SkippableFact]
    public void Counts_the_builds_visitors_publish_in_all_since_a_moment_and_per_network()
    {
        var store = NewStore();
        store.UpsertBase("base-1", Input("Base build", vs: null), Now.AddMinutes(-5));
        store.Create(Input("two days ago"), Now.AddDays(-2), "10.0.0.1");
        store.Create(Input("an hour ago"), Now.AddHours(-1), "10.0.0.1");
        store.Create(Input("now"), Now, "10.0.0.1");
        store.Create(Input("other network"), Now, "10.0.0.2");
        store.Create(Input("no network"), Now);

        // Base builds never count; the build from two days ago counts only in the total.
        Assert.Equal(new CreatedCounts(5, 4, 2), store.CountCreated("10.0.0.1", Now.AddDays(-1)));
        Assert.Equal(1, store.CountCreated("10.0.0.2", Now.AddDays(-1)).FromNetworkSince);
        Assert.Equal(0, store.CountCreated("10.0.0.3", Now.AddDays(-1)).FromNetworkSince);
    }

    [SkippableFact]
    public void Emails_are_unique_in_any_case_and_a_change_frees_the_old_one_unconfirmed()
    {
        var store = NewStore();
        var first = store.CreateAccount("first", "hash", "First", null, Now, "player@example.com")!;
        var old = store.CreateAccount("oldtimer", "hash", "Old", null, Now)!; // made before emails: none

        Assert.Equal(("player@example.com", false), (first.Email, first.EmailVerified));
        Assert.Null(store.CreateAccount("second", "hash", "Second", null, Now, "PLAYER@example.com"));
        Assert.Null(store.FindAccount("second")); // nothing half made: the username is still free
        Assert.NotNull(store.CreateAccount("second", "hash", "Second", null, Now)); // accounts without email do not clash
        Assert.Null(store.GetAccount(old.Id)!.Email);
        Assert.Equal(first.Id, store.FindAccountByEmail("Player@Example.com")!.Id);
        Assert.Null(store.FindAccountByEmail("nobody@example.com"));

        Assert.True(store.MarkEmailVerified(first.Id, "player@example.com"));
        Assert.False(store.MarkEmailVerified(old.Id, "player@example.com"));
        Assert.True(store.FindAccount("first")!.Value.Account.EmailVerified);
        Assert.Equal(EmailChange.Unchanged, store.SetEmail(first.Id, "PLAYER@example.com"));
        Assert.True(store.GetAccount(first.Id)!.EmailVerified);
        Assert.Equal(EmailChange.Taken, store.SetEmail(old.Id, "player@example.com"));
        Assert.Null(store.GetAccount(old.Id)!.Email);

        Assert.Equal(EmailChange.Changed, store.SetEmail(first.Id, "New@example.com"));
        Assert.Equal(("new@example.com", false), (store.GetAccount(first.Id)!.Email, store.GetAccount(first.Id)!.EmailVerified));
        Assert.False(store.MarkEmailVerified(first.Id, "player@example.com")); // the old address confirms nothing now
        Assert.Equal(EmailChange.Changed, store.SetEmail(old.Id, "player@example.com")); // it was freed
        Assert.Equal(old.Id, store.FindAccountByEmail("player@example.com")!.Id);
        Assert.Equal(first.Id, store.FindAccountByEmail("new@example.com")!.Id);
        Assert.Null(store.CreateAccount("third", "hash", "Third", null, Now, "new@example.com"));
    }

    protected static string NewTokenHash() => StoreKeys.Hash(StoreKeys.NewToken());

    [SkippableFact]
    public void One_time_links_work_once_until_they_expire_and_only_for_their_kind()
    {
        var store = NewStore();
        var account = store.CreateAccount("linker", "hash", "Linker", null, Now, "linker@example.com")!;
        var other = store.CreateAccount("someone", "hash", "Someone", null, Now)!;
        string Issue(string kind, TimeSpan life, string? subject = null, string? accountId = null)
        {
            var hash = NewTokenHash();
            store.CreateToken(hash, new AccountToken(accountId ?? account.Id, kind, subject, Now + life), Now);
            return hash;
        }
        var first = Issue(AccountTokens.Verify, AccountTokens.VerifyLifetime, "subject-1");
        var second = Issue(AccountTokens.Verify, AccountTokens.VerifyLifetime);
        var reset = Issue(AccountTokens.Reset, AccountTokens.ResetLifetime);
        var othersLink = Issue(AccountTokens.Verify, AccountTokens.VerifyLifetime, accountId: other.Id);

        Assert.Null(store.ConsumeToken(first, AccountTokens.Reset, Now)); // the wrong kind does not use it up
        var used = store.ConsumeToken(first, AccountTokens.Verify, Now)!;
        Assert.Equal((account.Id, "verify", "subject-1", Now.AddHours(48)), (used.AccountId, used.Kind, used.Subject, used.ExpiresAt));
        Assert.Null(store.ConsumeToken(first, AccountTokens.Verify, Now)); // once
        Assert.Null(store.ConsumeToken(second, AccountTokens.Verify, Now)); // using one voids the account's others of that kind,
        Assert.NotNull(store.ConsumeToken(othersLink, AccountTokens.Verify, Now)); // not another account's
        Assert.NotNull(store.ConsumeToken(reset, AccountTokens.Reset, Now)); // nor another kind

        var late = Issue(AccountTokens.Reset, AccountTokens.ResetLifetime);
        Assert.Null(store.ConsumeToken(late, AccountTokens.Reset, Now.AddHours(1))); // expired at its time
        Assert.Null(store.ConsumeToken(late, AccountTokens.Reset, Now)); // and deleted then
        Assert.Null(store.ConsumeToken(NewTokenHash(), AccountTokens.Verify, Now));
    }

    [SkippableFact]
    public void Expired_links_are_dropped_when_the_account_gets_a_new_one()
    {
        var store = NewStore();
        var account = store.CreateAccount("cleaner", "hash", "Cleaner", null, Now)!;
        var old = NewTokenHash();
        store.CreateToken(old, new AccountToken(account.Id, AccountTokens.Reset, null, Now.AddHours(1)), Now);
        var fresh = NewTokenHash();
        store.CreateToken(fresh, new AccountToken(account.Id, AccountTokens.Reset, null, Now.AddHours(3)), Now.AddHours(2));

        // Even read back at a time when the old one would still work, it is gone.
        Assert.Null(store.ConsumeToken(old, AccountTokens.Reset, Now));
        Assert.NotNull(store.ConsumeToken(fresh, AccountTokens.Reset, Now.AddHours(2)));
    }

    [SkippableFact]
    public void A_reset_link_is_checked_without_spending_it_and_works_once_within_its_hour()
    {
        var store = NewStore();
        var account = store.CreateAccount("resetter", "hash", "Resetter", null, Now, "resetter@example.com")!;
        var subject = AccountTokens.EmailSubject("resetter@example.com");
        var link = NewTokenHash();
        store.CreateToken(link, new AccountToken(account.Id, AccountTokens.Reset, subject, Now + AccountTokens.ResetLifetime), Now);
        var confirmation = NewTokenHash();
        store.CreateToken(confirmation, new AccountToken(account.Id, AccountTokens.Verify, subject, Now + AccountTokens.VerifyLifetime), Now);

        // Wrong kind either way: a confirmation link resets nothing, and a reset link confirms nothing.
        Assert.Null(store.FindToken(confirmation, AccountTokens.Reset, Now));
        Assert.Null(store.ConsumeToken(confirmation, AccountTokens.Reset, Now));
        Assert.Null(store.FindToken(link, AccountTokens.Verify, Now));
        // Expired after its hour (for reading and using alike), but still there before it.
        Assert.Null(store.FindToken(link, AccountTokens.Reset, Now.AddHours(1)));
        Assert.Equal((account.Id, subject), (store.FindToken(link, AccountTokens.Reset, Now)!.AccountId, store.FindToken(link, AccountTokens.Reset, Now)!.Subject));
        Assert.NotNull(store.FindToken(link, AccountTokens.Reset, Now.AddMinutes(59))); // reading twice spends nothing
        Assert.NotNull(store.ConsumeToken(link, AccountTokens.Reset, Now.AddMinutes(59)));
        // Used: gone for reading and using; the confirmation link of the same account is untouched.
        Assert.Null(store.FindToken(link, AccountTokens.Reset, Now));
        Assert.Null(store.ConsumeToken(link, AccountTokens.Reset, Now));
        Assert.NotNull(store.FindToken(confirmation, AccountTokens.Verify, Now));
    }

    [SkippableFact]
    public void Ending_an_accounts_sessions_logs_it_out_everywhere_and_no_one_else()
    {
        var store = NewStore();
        var account = store.CreateAccount("everywhere", "hash", "Everywhere", null, Now)!;
        var other = store.CreateAccount("bystander", "hash", "Bystander", null, Now)!;
        var phone = StoreKeys.Hash("session-phone");
        var desktop = StoreKeys.Hash("session-desktop");
        var others = StoreKeys.Hash("session-other");
        store.CreateSession(phone, account.Id, Now.AddDays(30));
        store.CreateSession(desktop, account.Id, Now.AddDays(30));
        store.CreateSession(others, other.Id, Now.AddDays(30));

        store.SetPassword(account.Id, "new-hash");
        store.DeleteSessions(account.Id);

        Assert.Null(store.SessionAccount(phone, Now));
        Assert.Null(store.SessionAccount(desktop, Now));
        Assert.Equal(other.Id, store.SessionAccount(others, Now));
        Assert.Equal("new-hash", store.FindAccount("everywhere")!.Value.PasswordHash);
        store.DeleteSessions("missing"); // nothing to end: no error
    }
}

public sealed class AccountEmailTests
{
    [Fact]
    public void Links_come_from_the_configured_public_address()
    {
        Assert.Equal("https://coh3builds.com/#/verify?token=abc-_1", AccountEmails.FromConfig(null).Link("verify", "abc-_1"));
        Assert.Equal("https://coh3builds.com", AccountEmails.FromConfig("javascript:alert(1)").PublicUrl);
        var local = AccountEmails.FromConfig("http://127.0.0.1:5180/");
        var message = local.Verify("player@example.com", "tok");
        Assert.Equal(("player@example.com", "verify", "http://127.0.0.1:5180/#/verify?token=tok"), (message.To, message.Kind, message.Link));
        Assert.Contains(message.Link!, message.Text);
        Assert.Contains("href=\"http://127.0.0.1:5180/#/verify?token=tok\"", message.Html);
        Assert.Contains("http://127.0.0.1:5180/#/reset?token=tok", local.Reset("player@example.com", "tok").Text);
    }

    [Theory]
    [InlineData(true, new[] { "http://127.0.0.1:5180" })]
    [InlineData(true, new[] { "http://localhost:5000", "http://[::1]:5000" })]
    [InlineData(false, new[] { "http://127.0.0.1:5180", "http://0.0.0.0:8080" })]
    [InlineData(false, new[] { "http://+:8080" })]
    [InlineData(false, new[] { "http://*:8080" })]
    [InlineData(false, new string[0])]
    public void Links_are_logged_only_on_a_loopback_server(bool expected, string[] addresses) =>
        Assert.Equal(expected, LogEmailSender.OnlyLoopback(addresses));

    private sealed class Capture : HttpMessageHandler
    {
        public readonly List<(HttpRequestMessage Request, JsonNode Body)> Requests = [];
        public readonly Queue<HttpStatusCode> Statuses = new();
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!));
            return new HttpResponseMessage(Statuses.Count > 0 ? Statuses.Dequeue() : Status);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static ResendEmailSender Sender(Capture capture, bool useTemplates = true) =>
        new(new Factory(capture), "re_test_key", "coh3builds <no-reply@coh3builds.com>",
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ResendEmailSender>.Instance, useTemplates);

    private static void AssertInline(JsonNode body, EmailMessage message)
    {
        Assert.Equal((message.Subject, message.Text, message.Html), ((string?)body["subject"], (string?)body["text"], (string?)body["html"]));
        Assert.Null(body["template"]);
    }

    [Fact]
    public async Task Resend_gets_the_template_and_its_link_with_the_key_as_a_bearer_token()
    {
        var capture = new Capture();
        var message = AccountEmails.FromConfig(null).Verify("player@example.com", "tok");

        Assert.True(await Sender(capture).SendAsync(message, CancellationToken.None));
        var (request, body) = Assert.Single(capture.Requests);
        Assert.Equal(("POST", "https://api.resend.com/emails", "Bearer re_test_key"),
            (request.Method.Method, request.RequestUri!.ToString(), request.Headers.Authorization!.ToString()));
        Assert.Equal("coh3builds <no-reply@coh3builds.com>", (string?)body["from"]);
        Assert.Equal("player@example.com", (string?)body["to"]![0]);
        Assert.Equal(message.Subject, (string?)body["subject"]);
        Assert.Equal("confirm-email", (string?)body["template"]!["id"]);
        Assert.Equal("https://coh3builds.com/#/verify?token=tok", (string?)body["template"]!["variables"]!["CONFIRM_URL"]);
        Assert.Null(body["html"]);
        Assert.Null(body["text"]);
    }

    [Fact]
    public void Each_account_email_names_its_template_and_fills_its_link()
    {
        var emails = AccountEmails.FromConfig(null);
        Assert.Equal(("reset-password", "https://coh3builds.com/#/reset?token=t"),
            (emails.Reset("a@example.com", "t").Template, emails.Reset("a@example.com", "t").Variables!["RESET_URL"]));
        var changed = emails.PasswordChanged("a@example.com");
        Assert.Equal(("password-changed", "https://coh3builds.com/#/forgot"), (changed.Template, changed.Variables!["FORGOT_URL"]));
    }

    [Fact]
    public async Task A_refused_template_falls_back_to_the_built_in_text_once()
    {
        var capture = new Capture();
        capture.Statuses.Enqueue(HttpStatusCode.UnprocessableEntity);
        var message = AccountEmails.FromConfig(null).Reset("player@example.com", "tok");

        Assert.True(await Sender(capture).SendAsync(message, CancellationToken.None));
        Assert.Equal(2, capture.Requests.Count);
        AssertInline(capture.Requests[1].Body, message);

        capture.Requests.Clear();
        capture.Status = HttpStatusCode.Forbidden;
        Assert.False(await Sender(capture).SendAsync(message, CancellationToken.None));
        Assert.Equal(2, capture.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_busy_or_broken_provider_is_not_asked_twice(HttpStatusCode status)
    {
        var capture = new Capture { Status = status };
        Assert.False(await Sender(capture).SendAsync(AccountEmails.FromConfig(null).Verify("player@example.com", "tok"), CancellationToken.None));
        Assert.Single(capture.Requests);
    }

    [Fact]
    public async Task With_templates_off_the_built_in_text_goes_out()
    {
        var capture = new Capture();
        var message = AccountEmails.FromConfig(null).Verify("player@example.com", "tok");

        Assert.True(await Sender(capture, useTemplates: false).SendAsync(message, CancellationToken.None));
        AssertInline(Assert.Single(capture.Requests).Body, message);
    }
}

public sealed class AssetVersionsTests
{
    private static string WebRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Coh3Builds.sln")))
                return Path.Combine(dir.FullName, "src", "Coh3Builds.Site", "wwwroot");
        throw new DirectoryNotFoundException("Repo root not found.");
    }

    [Fact]
    public void The_page_and_its_scripts_ask_for_each_other_with_the_version()
    {
        var assets = new AssetVersions(WebRoot());
        var v = "?v=" + assets.Version;

        Assert.Empty(assets.Missing);
        Assert.Matches("^[0-9a-f]{12}$", assets.Version);
        Assert.Contains($"src=\"app.js{v}\"", assets.For("/")!.Value.Content);
        Assert.Contains($"src=\"theme.js{v}\"", assets.For("/")!.Value.Content);
        Assert.Contains($"href=\"styles.css{v}\"", assets.For("/index.html")!.Value.Content);
        Assert.Contains($"from './alarm.js{v}'", assets.For("/app.js")!.Value.Content);
        Assert.Contains($"from './i18n.js{v}'", assets.For("/app.js")!.Value.Content);
        Assert.Contains($"new Worker('ticker.js{v}')", assets.For("/alarm.js")!.Value.Content);
        Assert.Equal("text/html; charset=utf-8", assets.For("/")!.Value.ContentType);
        Assert.Null(assets.For("/styles.css"));
    }
}

public sealed class ReplayImportTests
{
    private static readonly FactionCatalog British = new("British",
        [
            new CatalogUnit("Infantry Section", "infantry", 280, 0, 0, 6, 26, [], null),
            new CatalogUnit("Humber Armored Car", "vehicles", 260, 45, 0, 6, 30, [], null),
        ],
        ["Section Command Post", "Platoon Command Post"],
        [new CatalogUpgrade("Grenade Package", 150, 0, 0, 40)],
        [new CatalogBattlegroup("polish_cavalry", "Polish Cavalry", ["Infantry Section"]), new CatalogBattlegroup("indian_artillery", "Indian Artillery Battlegroup", [])]);

    private static BuildOrderStep Step(double at, string kind, string name, bool unit = false) => new(at, kind, name, 1, unit);

    [Fact]
    public void A_build_order_becomes_the_editor_steps_in_time_order()
    {
        var order = new[]
        {
            Step(4, "UseAbility", "Construct Section Command Post"),
            Step(11, "SelectBattlegroup", "polish_cavalry_uk"),
            Step(22, "BuildSquad", "Infantry Section", unit: true),
            Step(48, "BuildSquad", "Infantry Section", unit: true), // queued right after: same step
            Step(107, "BuildSquad", "Infantry Section", unit: true), // much later: its own step
            Step(158, "BuildGlobalUpgrade", "Grenade Package"),
            Step(170, "BuildGlobalUpgrade", "Grenade Package"), // researched once
            Step(291, "SelectBattlegroupAbility", ReplayBuildOrder.UnlockPrefix + "Strategic Targets"),
            Step(300, "UseBattlegroupAbility", "Tulip Rocket Launchers", unit: true), // a call-in, not a catalog unit
            Step(320, "UseAbility", "Strategic Targets"), // an ability: only in the timeline
            Step(527, "UseAbility", "Construct Platoon Command Post"),
            Step(550, "BuildSquad", "Humber Armored Car", unit: true),
        };

        var player = ReplayImport.ToPlayer("frodoeric", 2, "British", order, British);

        Assert.Equal("Polish Cavalry", player.Battlegroup);
        Assert.Equal(
            ["0:04 building Section Command Post", "0:22 unit Infantry Section x2", "1:47 unit Infantry Section x1", "2:38 upgrade Grenade Package",
             "4:51 note Unlock Strategic Targets", "5:00 note Call in Tulip Rocket Launchers", "8:47 building Platoon Command Post", "9:10 unit Humber Armored Car x1"],
            player.Steps.Select(s => $"{s.At / 60}:{s.At % 60:D2} {s.Kind} {s.Name}{(s.Kind == "unit" ? $" x{s.Quantity}" : "")}"));
        Assert.False(player.Truncated);
        Assert.Equal(order.Length, player.Timeline.Count);
        Assert.Equal(("battlegroup", "polish_cavalry_uk"), (player.Timeline[1].Kind, player.Timeline[1].Name));
        Assert.Equal(("unlock", "Strategic Targets"), (player.Timeline[7].Kind, player.Timeline[7].Name));
        Assert.Equal("ability", player.Timeline[9].Kind);
    }

    [Fact]
    public void A_long_match_keeps_the_first_steps_a_build_holds()
    {
        var order = Enumerable.Range(0, 100).Select(i => Step(i * 60, "BuildSquad", i % 2 == 0 ? "Infantry Section" : "Humber Armored Car", unit: true)).ToList();

        var player = ReplayImport.ToPlayer("p", 1, "British", order, British);

        Assert.Equal(BuildValidator.MaxSteps, player.Steps.Count);
        Assert.True(player.Truncated);
        Assert.Equal(100, player.Timeline.Count);
    }

    [Theory]
    [InlineData("Polish Cavalry", "Polish Cavalry")]
    [InlineData("polish_cavalry_uk", "Polish Cavalry")]
    [InlineData("indian_artillery", "Indian Artillery Battlegroup")]
    [InlineData("something_else", null)]
    public void The_battlegroup_is_found_by_name_or_technical_name(string picked, string? expected) =>
        Assert.Equal(expected, ReplayImport.Battlegroup(British, picked));

    [Fact]
    public void Exported_blueprint_names_resolve_like_coh3_data()
    {
        var map = new Coh3Builds.GameData.BlueprintLookup.BlueprintNameMap("v3.0.4-1", new Dictionary<long, Coh3Builds.GameData.BlueprintLookup.BlueprintNameMap.Entry>
        {
            [203607] = new("Infantry Section", false),
            [999] = new("Tulip Rocket Launchers", true),
        });
        var resolver = new Coh3Builds.GameData.BlueprintLookup.MapBlueprintNameResolver(Coh3Builds.GameData.BlueprintLookup.BlueprintNameMap.FromJson(map.ToJson()));

        var unit = resolver.ResolveAsync("50313", 203607).Result;
        var callIn = resolver.ResolveAsync("50313", 999).Result;
        Assert.Equal(("Infantry Section", false, "v3.0.4-1"), (unit.Name, unit.CallsInUnit, unit.ResolvedFromPatchTag));
        Assert.True(callIn.CallsInUnit);
        Assert.Null(resolver.ResolveAsync("50313", 1).Result.Name);
    }
}

public sealed class AccountTests
{
    [Theory]
    [InlineData("frodoeric", true)]
    [InlineData("Frodo_eric.2", true)]
    [InlineData("ab", false)]
    [InlineData("_lead", false)]
    [InlineData("has space", false)]
    [InlineData("slash/name", false)]
    [InlineData("abcdefghijklmnopqrstuvwxy", false)] // 25 characters
    public void Usernames_are_short_safe_names(string username, bool valid) => Assert.Equal(valid, AccountValidator.ValidUsername(username));

    [Fact]
    public void Registration_checks_email_password_nickname_and_profile_id()
    {
        const string Email = "player@example.com";
        Assert.Empty(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "a good password", " frodoeric ", 1373102, " Player@Example.com "),
            out var nickname, out var email));
        Assert.Equal(("frodoeric", "player@example.com"), (nickname, email));
        Assert.Single(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "a good password", "x", null), out _)); // no email
        Assert.Single(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "a good password", "x", null, "not an email"), out _));
        Assert.Single(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "short", "x", null, Email), out _));
        Assert.Single(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "FRODOERIC", "x", null, Email), out _));
        Assert.Single(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "a good password", "\u0007", null, Email), out _));
        Assert.Single(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "a good password", "x", -5, Email), out _));
        Assert.Single(AccountValidator.CheckRegistration(new RegisterInput("frodoeric", "a good password", new string('n', 33), null, Email), out _));
    }

    [Theory]
    [InlineData(" Player@Example.COM ", "player@example.com")]
    [InlineData("a.b+tag@sub.example.co.uk", "a.b+tag@sub.example.co.uk")]
    [InlineData("o'neil_1@mail-host.io", "o'neil_1@mail-host.io")]
    [InlineData("", null)]
    [InlineData("no-at-sign", null)]
    [InlineData("two@@example.com", null)]
    [InlineData("space in@example.com", null)]
    [InlineData("slash/x@example.com", null)] // the email is a Firestore document id
    [InlineData("x@localhost", null)]
    [InlineData("x@-bad.com", null)]
    [InlineData(".x@example.com", null)]
    [InlineData("x.@example.com", null)]
    [InlineData("x..y@example.com", null)]
    [InlineData("x@example..com", null)]
    [InlineData("\"quoted\"@example.com", null)]
    [InlineData("josé@example.com", null)]
    public void Emails_are_trimmed_lowercased_and_sanely_checked(string input, string? expected) =>
        Assert.Equal(expected, AccountValidator.NormalizeEmail(input));

    [Fact]
    public void Emails_have_at_most_254_characters()
    {
        static string Email(int lastLabel) => $"{new string('a', 64)}@{new string('b', 63)}.{new string('c', 63)}.{new string('d', lastLabel)}.com";
        Assert.Equal(254, Email(57).Length);
        Assert.NotNull(AccountValidator.NormalizeEmail(Email(57)));
        Assert.Null(AccountValidator.NormalizeEmail(Email(58)));
        Assert.Null(AccountValidator.NormalizeEmail(new string('a', 65) + "@example.com")); // local part over 64
    }

    [Fact]
    public void Passwords_are_kept_only_as_salted_hashes()
    {
        var hash = Passwords.Hash("a good password");
        Assert.DoesNotContain("a good password", hash);
        Assert.NotEqual(hash, Passwords.Hash("a good password"));
        Assert.True(Passwords.Verify(hash, "a good password"));
        Assert.False(Passwords.Verify(hash, "a good passworD"));
        Assert.False(Passwords.Verify(null, "not a real password"));
    }
}

public sealed class EdgeProxyTests
{
    private static readonly System.Net.IPAddress Cloudflare = System.Net.IPAddress.Parse("162.158.10.20");
    private static readonly System.Net.IPAddress CloudflareV6 = System.Net.IPAddress.Parse("2a06:98c0:3600::103");
    private static readonly System.Net.IPAddress Elsewhere = System.Net.IPAddress.Parse("203.0.113.9");

    [Fact]
    public void The_visitor_address_comes_from_the_worker_of_this_zone_through_Cloudflare()
    {
        Assert.Equal("198.51.100.7", EdgeProxy.ClientAddress("coh3builds.com", Cloudflare, "coh3builds.com", "198.51.100.7")?.ToString());
        Assert.Equal("2001:db8::5", EdgeProxy.ClientAddress("coh3builds.com", CloudflareV6, "COH3BUILDS.COM", "2001:db8::5")?.ToString());
    }

    [Theory]
    [InlineData("other-zone.com", "198.51.100.7")] // someone else's Worker
    [InlineData(null, "198.51.100.7")] // no Worker at all
    [InlineData("coh3builds.com", "not an address")]
    [InlineData("coh3builds.com", null)]
    public void Anything_else_through_Cloudflare_is_not_believed(string? cfWorker, string? clientIp) =>
        Assert.Null(EdgeProxy.ClientAddress("coh3builds.com", Cloudflare, cfWorker, clientIp));

    [Fact]
    public void Both_headers_sent_straight_to_run_app_are_not_believed() =>
        Assert.Null(EdgeProxy.ClientAddress("coh3builds.com", Elsewhere, "coh3builds.com", "198.51.100.7"));

    [Fact]
    public void Without_a_zone_configured_nothing_is_believed() =>
        Assert.Null(EdgeProxy.ClientAddress(null, Cloudflare, "coh3builds.com", "198.51.100.7"));
}

public sealed class CreateGuardTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"build-site-guard-{Guid.NewGuid():N}.db");

    private static BuildInput Input(string title = "Opener") =>
        new(title, "tester", "British", null, null, null, [new BuildStep(25, "unit", "Infantry Section", 1)]);

    private CreateGuard Guard(CreateLimits limits) => new(new BuildStore(_path), limits);

    private static async Task<CreateVerdict> Publish(CreateGuard guard, string network, DateTimeOffset when) =>
        (await guard.TryCreateAsync(Input(), network, when, CancellationToken.None)).Verdict;

    [Fact]
    public async Task One_network_publishes_a_few_builds_a_day_and_others_still_can()
    {
        var guard = Guard(new CreateLimits(PerNetworkPerDay: 2, PerDay: 100, MaxBuilds: 100));

        Assert.Equal(CreateVerdict.Allowed, await Publish(guard, "10.0.0.1", Now));
        Assert.Equal(CreateVerdict.Allowed, await Publish(guard, "10.0.0.1", Now.AddMinutes(1)));
        Assert.Equal(CreateVerdict.NetworkDailyLimit, await Publish(guard, "10.0.0.1", Now.AddMinutes(2)));
        Assert.Equal(CreateVerdict.Allowed, await Publish(guard, "10.0.0.2", Now.AddMinutes(2)));
        // A day later the first network can publish again.
        Assert.Equal(CreateVerdict.Allowed, await Publish(guard, "10.0.0.1", Now.AddDays(1).AddMinutes(1)));
    }

    [Fact]
    public async Task The_site_takes_a_limited_number_of_new_builds_a_day_from_all_networks()
    {
        var guard = Guard(new CreateLimits(PerNetworkPerDay: 10, PerDay: 3, MaxBuilds: 100));
        for (var i = 1; i <= 3; i++)
            Assert.Equal(CreateVerdict.Allowed, await Publish(guard, $"10.0.0.{i}", Now));

        Assert.Equal(CreateVerdict.SiteDailyLimit, await Publish(guard, "10.0.0.9", Now.AddMinutes(1)));
        Assert.Equal(CreateVerdict.Allowed, await Publish(guard, "10.0.0.9", Now.AddDays(1).AddMinutes(1)));
    }

    [Fact]
    public async Task A_full_site_takes_no_new_builds_however_old_the_others_are()
    {
        var guard = Guard(new CreateLimits(PerNetworkPerDay: 10, PerDay: 10, MaxBuilds: 2));
        Assert.Equal(CreateVerdict.Allowed, await Publish(guard, "10.0.0.1", Now.AddDays(-30)));
        Assert.Equal(CreateVerdict.Allowed, await Publish(guard, "10.0.0.2", Now.AddDays(-20)));

        Assert.Equal(CreateVerdict.SiteFull, await Publish(guard, "10.0.0.3", Now));
    }

    [Fact]
    public async Task Builds_sent_at_the_same_moment_cannot_pass_the_limit_together()
    {
        var guard = Guard(new CreateLimits(PerNetworkPerDay: 5, PerDay: 100, MaxBuilds: 100));

        var verdicts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => Publish(guard, "10.0.0.1", Now))));

        Assert.Equal(5, verdicts.Count(v => v == CreateVerdict.Allowed));
        Assert.Equal(15, verdicts.Count(v => v == CreateVerdict.NetworkDailyLimit));
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1234:5678:aaaa:bbbb:cccc:dddd", "2001:db8:1234:5678::/64")]
    [InlineData("2001:db8:1234:5678::1", "2001:db8:1234:5678::/64")]
    public void A_network_is_the_address_or_its_IPv6_64(string address, string network) =>
        Assert.Equal(network, Networks.Of(System.Net.IPAddress.Parse(address)));

    [Fact]
    public void No_address_is_one_network() => Assert.Equal("unknown", Networks.Of(null));

    public void Dispose()
    {
        if (File.Exists(_path))
            File.Delete(_path);
    }
}

public sealed class BuildStoreTests : BuildStoreContract, IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"build-site-test-{Guid.NewGuid():N}.db");

    protected override IBuildStore NewStore() => new BuildStore(_path);

    [Fact]
    public void Likes_keep_no_visitor_id_or_address_in_the_clear_and_go_with_the_build()
    {
        var store = (BuildStore)NewStore();
        var (build, token) = store.Create(Input(), Now);
        store.Like(build.Id, "visitor-aaaaaaaaaaaa", "10.0.0.1", Now);

        store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var raw = File.ReadAllText(_path, System.Text.Encoding.Latin1);
        Assert.DoesNotContain("visitor-aaaaaaaaaaaa", raw);
        Assert.DoesNotContain("10.0.0.1", raw);

        Assert.Equal(ChangeResult.Done, store.Delete(build.Id, token));
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path};Pooling=False");
        connection.Open();
        using var count = connection.CreateCommand();
        count.CommandText = "SELECT (SELECT COUNT(*) FROM likes) + (SELECT COUNT(*) FROM uses_seen)";
        Assert.Equal(0L, count.ExecuteScalar());
    }

    [Fact]
    public void Accounts_from_before_emails_get_the_columns_and_stay_usable()
    {
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE accounts (id TEXT PRIMARY KEY, username TEXT NOT NULL UNIQUE COLLATE NOCASE, password_hash TEXT NOT NULL,
                    nickname TEXT NOT NULL, profile_id INTEGER NULL, created_at TEXT NOT NULL);
                INSERT INTO accounts VALUES ('acc1', 'veteran', 'hash', 'Veteran', NULL, '2026-11-01T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var store = NewStore();

        Assert.Equal(("veteran", null, false), (store.GetAccount("acc1")!.Username, store.GetAccount("acc1")!.Email, store.GetAccount("acc1")!.EmailVerified));
        Assert.Equal(EmailChange.Changed, store.SetEmail("acc1", "veteran@example.com"));
        Assert.Null(store.CreateAccount("newcomer", "hash", "New", null, Now, "VETERAN@example.com"));
    }

    [Fact]
    public void A_database_from_before_the_loop_gets_the_column_and_keeps_its_builds()
    {
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE builds (id TEXT PRIMARY KEY, title TEXT NOT NULL, author TEXT NOT NULL, faction TEXT NOT NULL,
                    battlegroup TEXT NULL, vs_faction TEXT NULL, notes TEXT NULL, steps TEXT NOT NULL, is_base INTEGER NOT NULL DEFAULT 0,
                    seed_key TEXT NULL UNIQUE, edit_token_hash TEXT NULL, reports INTEGER NOT NULL DEFAULT 0,
                    created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
                INSERT INTO builds (id, title, author, faction, steps, created_at, updated_at)
                VALUES ('old1', 'Old build', 'tester', 'British', '[{"at":25,"kind":"unit","name":"Infantry Section","quantity":1}]',
                    '2026-11-01T00:00:00.0000000+00:00', '2026-11-01T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var store = NewStore();

        var old = store.Get("old1")!;
        Assert.Equal(("Old build", null, null, null, null, 0, null, 0), (old.Title, old.Loop, old.Mode, old.Patch, old.Source, old.Uses, old.Map, old.Views));
        Assert.Equal(UseResult.Counted, store.Use("old1", "visitor-aaaaaaaaaaaa", Now).Result);
        Assert.Equal(UseResult.Counted, store.View("old1", "visitor-aaaaaaaaaaaa", Now).Result);
        var (build, _) = store.Create(Input() with { Loop = new BuildLoop(1200, 180) }, Now);
        Assert.Equal(new BuildLoop(1200, 180), store.Get(build.Id)!.Loop);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }
}

/// <summary>
/// The same rules on Firestore. Needs the emulator: run it (see CLAUDE.md "Hospedagem") and set
/// FIRESTORE_EMULATOR_HOST=localhost:8085; skipped otherwise. Each test uses its own collection.
/// </summary>
public sealed class FirestoreBuildStoreTests : BuildStoreContract
{
    private static readonly string? Emulator = Environment.GetEnvironmentVariable("FIRESTORE_EMULATOR_HOST");
    private readonly string _prefix = "t" + Guid.NewGuid().ToString("N")[..12];

    protected override IBuildStore NewStore()
    {
        Skip.If(string.IsNullOrEmpty(Emulator), "Set FIRESTORE_EMULATOR_HOST to a running Firestore emulator.");
        var db = new Google.Cloud.Firestore.FirestoreDbBuilder
        {
            ProjectId = "coh3-builds-test",
            EmulatorDetection = Google.Api.Gax.EmulatorDetection.EmulatorOnly,
        }.Build();
        return new FirestoreBuildStore(db, new byte[32], _prefix);
    }

    [SkippableFact]
    public void Cleared_fields_round_trip_and_bad_ids_never_reach_the_database()
    {
        var store = NewStore();
        var steps = Enumerable.Range(0, 60).Select(i => new BuildStep(i * 10, "note", new string('x', 140))).ToList();
        var (build, token) = store.Create(new BuildInput("Long", "tester", "British", "Indian Artillery", "Wehrmacht", "some notes", steps), Now);

        Assert.Equal(60, store.Get(build.Id)!.Steps.Count);
        Assert.Equal(ChangeResult.Done, store.Update(build.Id, token, Input("Short", vs: null), Now.AddMinutes(1)));
        var updated = store.Get(build.Id)!;
        Assert.Single(updated.Steps);
        Assert.Equal((null, null, null), (updated.Notes, updated.Battlegroup, updated.VsFaction));
        Assert.Equal(Now.AddMinutes(1), updated.UpdatedAt);
        Assert.Null(store.Get("../builds"));
        Assert.Equal(LikeResult.NotFound, store.Like("a/b", "visitor-aaaaaaaaaaaa", "10.0.0.1", Now));
    }

    [SkippableFact]
    public void Deleting_a_build_takes_its_likes_and_a_new_like_finds_nothing()
    {
        var store = NewStore();
        var (build, token) = store.Create(Input(), Now);
        store.Like(build.Id, "visitor-aaaaaaaaaaaa", "10.0.0.1", Now);
        store.Like(build.Id, "visitor-bbbbbbbbbbbb", "10.0.0.2", Now);

        store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now);

        Assert.Equal(ChangeResult.Done, store.Delete(build.Id, token));
        Assert.Equal(LikeResult.NotFound, store.Like(build.Id, "visitor-cccccccccccc", "10.0.0.3", Now));
        Assert.Equal(UseResult.NotFound, store.Use(build.Id, "visitor-aaaaaaaaaaaa", Now).Result);
        Assert.Equal((false, 0), store.LikeState(build.Id, "visitor-aaaaaaaaaaaa"));
    }
}

public sealed class ContactValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_good_message_is_trimmed_and_an_empty_contact_becomes_null()
    {
        var (errors, message) = ContactValidator.Validate(new ContactInput("suggestion", "  Add a DAK 2v2 build please.\nThanks!  ", "   "), Now);

        Assert.Empty(errors);
        Assert.Equal(("suggestion", "Add a DAK 2v2 build please.\nThanks!", null, Now), (message!.Kind, message.Message, message.Contact, message.CreatedAt));
    }

    [Theory]
    [InlineData("spam", "A long enough message.", null, "about")]
    [InlineData("other", "short", null, "10 to 2000")]
    [InlineData("other", "Hidden \u0007 bell inside.", null, "not allowed")]
    [InlineData("other", "A long enough message.", "line\nbreak", "not allowed")]
    public void Bad_input_is_refused_with_a_reason(string kind, string text, string? contact, string reason)
    {
        var (errors, message) = ContactValidator.Validate(new ContactInput(kind, text, contact), Now);

        Assert.Null(message);
        Assert.Contains(errors, e => e.Contains(reason));
    }

    [Fact]
    public void Limits_and_the_bot_trap()
    {
        Assert.NotEmpty(ContactValidator.Validate(new ContactInput("other", new string('x', ContactValidator.MaxMessage + 1), null), Now).Errors);
        Assert.NotEmpty(ContactValidator.Validate(new ContactInput("other", "A long enough message.", new string('x', ContactValidator.MaxContact + 1)), Now).Errors);
        Assert.True(ContactValidator.IsBot(new ContactInput("other", "A long enough message.", null, "http://spam.example")));
        Assert.False(ContactValidator.IsBot(new ContactInput("other", "A long enough message.", null)));
    }
}

public sealed class LikeKeyTests
{
    [Fact]
    public void A_key_with_a_bom_and_line_break_around_it_still_parses()
    {
        var key = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());

        Assert.Equal(32, StoreKeys.ParseLikeKey("\uFEFF" + key + "\r\n")!.Length);
        Assert.Null(StoreKeys.ParseLikeKey(""));
        Assert.Throws<InvalidOperationException>(() => StoreKeys.ParseLikeKey(Convert.ToBase64String(new byte[16])));
    }
}

public sealed class LoopTests
{
    private static BuildInput Input(BuildLoop? loop) =>
        new("Late game", "tester", "British", null, null, null,
        [
            new BuildStep(25, "unit", "Infantry Section"),
            new BuildStep(1200, "unit", "ML 4.2-inch Heavy Mortar Team"),
            new BuildStep(1290, "note", "Spend munitions on upgrades"),
        ], loop);

    [Fact]
    public void A_loop_repeats_the_steps_from_its_start_that_fit_in_one_round()
    {
        Assert.Empty(BuildValidator.Validate(Input(new BuildLoop(1200, 180)), BuildValidatorTests.Catalog).Errors);
        Assert.Empty(BuildValidator.Validate(Input(null), BuildValidatorTests.Catalog).Errors);
    }

    [Theory]
    [InlineData(1200, 20, "every 0:30 to 15:00")]
    [InlineData(1200, 901, "every 0:30 to 15:00")]
    [InlineData(1300, 180, "no step at or after 21:40")]
    [InlineData(1200, 90, "(20:00 to 21:30) must fit in one round of 1:30")]
    [InlineData(4000, 180, "between 0:00 and 60:00")]
    public void A_loop_that_could_not_play_is_refused(int from, int every, string error)
    {
        var errors = BuildValidator.Validate(Input(new BuildLoop(from, every)), BuildValidatorTests.Catalog).Errors;

        Assert.Contains(errors, e => e.Contains(error));
    }
}

public sealed class BaseBuildsTests
{
    [Fact]
    public void Reads_the_loop_and_text_steps()
    {
        var input = BaseBuilds.Read(JsonNode.Parse("""
            { "title": "Late", "myFaction": "British", "loop": { "from": "20:00", "every": "3:00" },
              "steps": [ { "at": "20:00", "unitName": "Check CP for a call-in", "unitNamePt": "Confira os pontos de comando", "kind": "note" } ] }
            """)!);

        Assert.Equal(new BuildLoop(1200, 180), input.Loop);
        var step = Assert.Single(input.Steps);
        Assert.Equal(("note", "Confira os pontos de comando"), (step.Kind, step.NamePt));
    }

    [Fact]
    public void The_Portuguese_text_is_kept_only_on_text_steps_and_has_the_same_limit()
    {
        var input = new BuildInput("Text test", "me", "British", null, null, null,
        [
            new BuildStep(10, "note", "Scout left", NamePt: "  Explore a esquerda  "),
            new BuildStep(20, "unit", "Infantry Section", NamePt: "ignored"),
            new BuildStep(30, "choice", "Choice", Options: [new BuildOption("otherwise", null, "note", "Save it", NamePt: "Guarde")]),
        ]);

        var (errors, clean) = BuildValidator.Validate(input, null);

        Assert.Empty(errors);
        Assert.Equal(["Explore a esquerda", null, null], clean.Steps.Select(s => s.NamePt));
        Assert.Equal("Guarde", clean.Steps[2].Options![0].NamePt);

        var tooLong = input with { Steps = [new BuildStep(10, "note", "Scout left", NamePt: new string('a', BuildValidator.MaxNoteLength + 1))] };
        Assert.Contains(BuildValidator.Validate(tooLong, null).Errors, e => e.Contains("Portuguese"));
    }

    [Fact]
    public void Reads_the_alarm_builds_format()
    {
        var input = BaseBuilds.Read(JsonNode.Parse("""
            {
              "title": "Indian Artillery 1v1", "myFaction": "British", "battlegroup": "Indian Artillery Battlegroup", "notes": "Community build.",
              "steps": [
                { "at": "0:04", "unitName": "Section Command Post", "kind": "building" },
                { "at": "0:25", "unitName": "Infantry Section", "quantity": 2 },
                { "at": "6:20", "unitName": "Thompson Submachine Gun Package", "kind": "upgrade", "squad": "Gurkha Rifles Section" },
                { "at": "1:30", "unitName": "Choice", "kind": "choice", "options": [
                  { "vsFaction": "Wehrmacht", "if": "earlyMachineGun", "unitName": "Dingo Light Scout Car", "quantity": 1 } ] }
              ]
            }
            """)!);

        Assert.Equal(("British", "Indian Artillery Battlegroup", "community"), (input.Faction, input.Battlegroup, input.Author));
        Assert.Equal([4, 25, 380, 90], input.Steps.Select(s => s.At));
        Assert.Equal(["building", "unit", "upgrade", "choice"], input.Steps.Select(s => s.Kind));
        Assert.Equal(2, input.Steps[1].Quantity);
        Assert.Equal("Gurkha Rifles Section", input.Steps[2].Squad);
        var option = Assert.Single(input.Steps[3].Options!);
        Assert.Equal(("earlyMachineGun", "Wehrmacht", "unit", "Dingo Light Scout Car"), (option.If, option.VsFaction, option.Kind, option.Name));
    }
}

public sealed class TournamentAccessTests
{
    private static Account Named(string username) => new("id-" + username, username, username, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Only_the_listed_usernames_see_the_draft_in_any_case()
    {
        var access = new TournamentAccess(["frodoeric", " "]);
        Assert.True(access.Allows(Named("frodoeric")));
        Assert.True(access.Allows(Named("FrodoEric")));
        Assert.False(access.Allows(Named("someone")));
        Assert.False(access.Allows(null));
        Assert.False(new TournamentAccess(null).Allows(Named("frodoeric")));
    }

    [Fact]
    public void The_list_comes_from_Site_TournamentUsers()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Site:TournamentUsers:0"] = "frodoeric" }).Build();
        Assert.True(TournamentAccess.FromConfig(config, AppContext.BaseDirectory).Allows(Named("frodoeric")));
        Assert.False(TournamentAccess.FromConfig(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), AppContext.BaseDirectory)
            .Allows(Named("frodoeric")));
    }

    [Fact]
    public void The_script_is_only_handed_to_an_allowed_account()
    {
        // The real script lives in the private deploy repository, so the test writes its own.
        var script = Path.Combine(Path.GetTempPath(), $"tournament-{Guid.NewGuid():N}.js");
        File.WriteAllText(script, "export function tournamentPage() {}");
        try
        {
            var access = new TournamentAccess(["frodoeric"], script);
            Assert.Contains("export function tournamentPage", access.Script(Named("frodoeric")));
            Assert.Null(access.Script(Named("someone")));
            Assert.Null(access.Script(null));
        }
        finally { File.Delete(script); }
    }

    [Fact]
    public void A_missing_script_is_a_404_even_for_an_allowed_account()
    {
        var access = new TournamentAccess(["frodoeric"], Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.js"));
        Assert.Null(access.Script(Named("frodoeric")));
    }

    [Fact]
    public void A_module_can_let_more_accounts_in_but_only_the_list_is_listed()
    {
        var access = new TournamentAccess(["frodoeric"]);
        access.AlsoAllow(a => a.Username == "invited");

        Assert.True(access.Allows(Named("invited")));
        Assert.False(access.IsListed(Named("invited")));
        Assert.True(access.IsListed(Named("frodoeric")));
        Assert.False(access.Allows(Named("someone")));
    }
}

public sealed class CommentRulesTests
{
    private static Account Named(string username) => new("id-" + username, username, username, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_comment_is_plain_text_of_1_to_1000_characters_and_30_lines()
    {
        Assert.Null(CommentRules.Check("  Good build\r\n\r\n\r\n\r\nthanks\t!\u0007  ", out var clean));
        Assert.Equal("Good build\n\nthanks !", clean);
        Assert.Equal("Write something first.", CommentRules.Check(" \n\u0000 ", out _));
        Assert.Equal("Write something first.", CommentRules.Check(null, out _));
        Assert.Null(CommentRules.Check(new string('a', CommentRules.MaxLength), out _));
        Assert.Equal("A comment can have at most 1000 characters.", CommentRules.Check(new string('a', CommentRules.MaxLength + 1), out _));
        Assert.Equal("A comment can have at most 30 lines.", CommentRules.Check(string.Join("\n", Enumerable.Repeat("a", CommentRules.MaxLines + 1)), out _));
        Assert.Null(CommentRules.Check("<script>alert(1)</script>", out var tags));
        Assert.Equal("<script>alert(1)</script>", tags); // kept as written: the page shows it as text, never as HTML
    }

    [Fact]
    public void Direction_overrides_are_dropped_and_a_comment_that_shows_nothing_is_empty()
    {
        Assert.Null(CommentRules.Check("abc\u202Edef\u2066ghi\u2069", out var clean));
        Assert.Equal("abcdefghi", clean);
        Assert.Equal("Write something first.", CommentRules.Check("\u3164\u200D \u202E\u200F", out _));
        Assert.Null(CommentRules.Check("a\u200Db", out var joined)); // a joiner inside real text stays (emoji, some scripts)
        Assert.Equal("a\u200Db", joined);
    }

    [Fact]
    public void Moderators_come_from_their_own_list_or_else_the_tournament_admins()
    {
        Assert.True(new CommentModerators(["frodoeric"]).Allows(Named("FrodoEric")));
        Assert.False(new CommentModerators(["frodoeric"]).Allows(Named("someone")));
        Assert.False(new CommentModerators(null).Allows(Named("frodoeric")));
        Assert.False(new CommentModerators(["frodoeric"]).Allows(null));

        static Microsoft.Extensions.Configuration.IConfiguration Config(Dictionary<string, string?> values) =>
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var fallback = CommentModerators.FromConfig(Config(new() { ["Site:TournamentUsers:0"] = "admin" }));
        Assert.True(fallback.Allows(Named("admin")));
        var own = CommentModerators.FromConfig(Config(new() { ["Site:TournamentUsers:0"] = "admin", ["Site:CommentModerators:0"] = "mod" }));
        Assert.True(own.Allows(Named("mod")));
        Assert.False(own.Allows(Named("admin")));
    }
}
