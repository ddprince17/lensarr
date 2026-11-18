using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.AI.OpenAI;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PreservationRuleTests
{
    private static readonly RuleVocabulary Vocabulary = new(["Animation", "Anime", "Drama"], ["Kids"], ["Favourites"], ["PG", "R"], ["plex:movies", "plex:tv"]);
    private static MetadataCondition Value(string field, string value) => new() { Field = field, Value = value };
    private static MetadataCondition Group(string match, params MetadataCondition[] conditions) => new() { Match = match, Conditions = conditions };

    [DataTestMethod]
    [DataRow("Animation", "plex:movies", true)]
    [DataRow("Anime", "plex:movies", true)]
    [DataRow("Animation", "plex:tv", false)]
    [DataRow("Drama", "plex:movies", false)]
    [DataRow("Drama", "plex:tv", false)]
    public void ParenthesizedOrIsEvaluatedBeforeTheOuterAnd(string genre, string library, bool expected)
    {
        var rule = new MetadataRule { Expression = Group("all", Group("any", Value("genre", "Animation"), Value("genre", "Anime")), Value("library", "plex:movies")) };
        ProtectionService.Validate(rule, Vocabulary);
        Assert.AreEqual(expected, ProtectionService.Matches(rule, new()
        {
            Genres = [genre],
            LibraryIds = [library]
        }));
    }

    [TestMethod]
    public void SeveralNestedGroupsCanMixEverySupportedMetadataField()
    {
        var rule = new MetadataRule
        {
            Expression = Group("all",
            Group("any", Value("genre", "Animation"), Value("genre", "Anime")),
            Group("any", Value("rating", "PG"), Group("all", Value("tag", "Kids"), Value("collection", "Favourites"))),
            Value("library", "plex:movies"), Value("kind", "movie"))
        };
        ProtectionService.Validate(rule, Vocabulary);
        var item = new CatalogTitle { Genres = ["anime"], Ratings = ["R"], Tags = ["Kids"], Collections = ["Favourites"], LibraryIds = ["plex:movies"], Kind = MediaKind.Movie };
        Assert.IsTrue(ProtectionService.Matches(rule, item));
        Assert.IsFalse(ProtectionService.Matches(rule, item with
        {
            Collections = []
        }));
        Assert.IsTrue(ProtectionService.Matches(rule, item with
        {
            Collections = [],
            Ratings = ["PG"]
        }));
        Assert.IsFalse(ProtectionService.Matches(rule, item with
        {
            Kind = MediaKind.Series
        }));
        Assert.IsFalse(ProtectionService.Matches(rule, item with
        {
            LibraryIds = ["plex:tv"]
        }));
    }

    [DataTestMethod]
    [DataRow("{}")]
    [DataRow("{\"match\":\"all\",\"conditions\":[]}")]
    [DataRow("{\"match\":\"xor\",\"conditions\":[{\"field\":\"genre\",\"value\":\"Anime\"}]}")]
    [DataRow("{\"field\":\"genre\",\"value\":\"Unsupported\"}")]
    [DataRow("{\"field\":\"sql\",\"value\":\"delete\"}")]
    [DataRow("{\"field\":\"kind\",\"value\":\"episode\"}")]
    [DataRow("{\"field\":\"genre\",\"value\":\"Anime\",\"match\":\"all\"}")]
    [DataRow("{\"field\":\"genre\",\"value\":\"Anime\",\"conditions\":[{\"field\":\"tag\",\"value\":\"Kids\"}]}")]
    [DataRow("{\"match\":\"any\",\"value\":\"ambiguous\",\"conditions\":[{\"field\":\"genre\",\"value\":\"Anime\"}]}")]
    [DataRow("{\"match\":\"all\",\"conditions\":[null]}")]
    [DataRow("{\"match\":\"all\",\"conditions\":null}")]
    public void InvalidAmbiguousOrUnsupportedConditionsAreRejected(string json)
    {
        var rule = new MetadataRule { Expression = JsonSerializer.Deserialize<MetadataCondition>(json, ModelJson.Options) };
        Assert.ThrowsException<ReportingException>(() => ProtectionService.Validate(rule, Vocabulary));
    }

    [TestMethod]
    public void RulesHaveBoundedDepthAndSizeAndCannotMixOldAndNewRepresentations()
    {
        var maximum = new MetadataRule { Expression = Group("all", [.. Enumerable.Range(0, 99).Select(_ => Value("genre", "Anime"))]) };
        ProtectionService.Validate(maximum, Vocabulary);
        var over = maximum with
        {
            Expression = maximum.Expression! with
            {
                Conditions = [.. maximum.Expression.Conditions, Value("tag", "Kids")]
            }
        };
        Assert.ThrowsException<ReportingException>(() => ProtectionService.Validate(over, Vocabulary));
        MetadataCondition nested = Value("genre", "Anime");
        for (var index = 0; index < 5; index++)
        {
            nested = Group("any", nested);
        }

        ProtectionService.Validate(new()
        {
            Expression = nested
        }, Vocabulary);
        Assert.ThrowsException<ReportingException>(() => ProtectionService.Validate(new() { Expression = Group("all", nested) }, Vocabulary));
        Assert.ThrowsException<ReportingException>(() => ProtectionService.Validate(new() { Expression = nested, Tags = ["Kids"] }, Vocabulary));
        Assert.IsFalse(ProtectionService.Matches(new()
        {
            Expression = Group("all")
        }, new()
        {
            Genres = ["Anime"]
        }), "An empty AND group must never preserve every title.");
    }

    [DataTestMethod]
    [DataRow("all")]
    [DataRow("any")]
    public void LegacySavedAndAiRulesRetainOrWithinSelectionsAndMediaKindRestrictions(string match)
    {
        var old = JsonSerializer.Deserialize<MetadataRule>($$"""{"match":"{{match}}","genres":["Animation","Anime"],"tags":["Kids"],"kinds":["movie"]}""", ModelJson.Options)!;
        ProtectionService.Validate(old, Vocabulary);
        Assert.IsNull(old.Expression);
        Assert.IsTrue(ProtectionService.Matches(old, new()
        {
            Kind = MediaKind.Movie,
            Genres = ["Anime"],
            Tags = ["Kids"]
        }));
        Assert.AreEqual(match == "any", ProtectionService.Matches(old, new()
        {
            Kind = MediaKind.Movie,
            Genres = ["Drama"],
            Tags = ["Kids"]
        }));
        Assert.IsFalse(ProtectionService.Matches(old, new()
        {
            Kind = MediaKind.Series,
            Genres = ["Anime"],
            Tags = ["Kids"]
        }));
    }

    [TestMethod]
    public async Task ApiPreviewPersistenceReloadAndCleanupUseTheSameExpression()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex", "1", "1") with
        {
            Title = "Family film",
            Genres = ["Anime"],
            ContentRating = "PG",
            Files = [new("/movies/family/movie.mkv", 1000)]
        },
            fixture.Movie("plex", "2", "2") with
            {
                Title = "Drama",
                Genres = ["Drama"],
                ContentRating = "PG",
                Files = [new("/movies/drama/movie.mkv", 1000)]
            },
            fixture.Movie("plex", "3", "3") with
            {
                Title = "TV library anime",
                Genres = ["Anime"],
                LibraryId = "tv",
                LibraryName = "Television",
                ContentRating = "PG",
                Files = [new("/movies/anime/movie.mkv", 1000)]
            });
        using var http = new HttpClient(new ResponseHandler(_ => throw new InvalidOperationException("AI must not be called")));
        var controller = new PreservationController(fixture.Gate, fixture.Store, new(false), fixture.Catalog, fixture.Cleanup, new OpenAiRuleInterpreter(http, new PlainSecrets()), fixture.Listings, fixture.Queries, new ProtectionRemovalService(fixture.Store, fixture.Gate, fixture.Clock))
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, "admin")], "test")) } }
        };
        var rule = new MetadataRule { Expression = Group("all", Group("any", Value("genre", "Anime"), Value("genre", "Drama")), Value("library", "plex:movies"), Value("rating", "PG")) };
        var preview = (OkObjectResult)await controller.PreviewRuleAsync(new(rule), default);
        using var before = JsonDocument.Parse(JsonSerializer.Serialize(preview.Value, ModelJson.Options));
        Assert.AreEqual(2, before.RootElement.GetArrayLength());
        await controller.SaveProtectionAsync("nested", new("Keep selected genres in Movies", null, rule, null, null), default);
        var saved = (await fixture.Store.ReadAsync<Protection>("nested"))!;
        Assert.AreEqual("all", saved.Rule!.Expression!.Match);
        Assert.AreEqual("any", saved.Rule.Expression.Conditions[0].Match);
        var after = (OkObjectResult)await controller.PreviewRuleAsync(new(saved.Rule), default);
        Assert.AreEqual(JsonSerializer.Serialize(preview.Value, ModelJson.Options), JsonSerializer.Serialize(after.Value, ModelJson.Options));
        var candidates = await fixture.Cleanup.PreviewAsync(new()
        {
            IncludeNeverPlayed = true
        }, default);
        Assert.AreEqual(2, candidates.Count(candidate => candidate.Reasons.Any(reason => reason.Contains("Keep selected genres"))));
        Assert.IsTrue(candidates.Single(candidate => candidate.Metrics.Item.Title == "TV library anime").Eligible);
        var vocabulary = ProtectionService.Vocabulary((await fixture.Catalog.ReadAsync()).Titles);
        Assert.AreEqual("Movies", vocabulary.LibraryNames["plex:movies"]);
    }

    [TestMethod]
    public async Task NestedProtectionAddedAfterFinalReviewIsCheckedAgainBeforeDeleting()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movie = fixture.Movie("plex");
        await fixture.SeedAsync(movie);
        fixture.Plex.Verified = [movie];
        fixture.Plex.Snapshot = new()
        {
            CatalogComplete = true,
            Items = [movie]
        };
        var key = (await fixture.Catalog.ReadAsync()).Titles.Single().Key;
        var batch = await fixture.Cleanup.CreateAsync("Reviewed", new()
        {
            IncludeNeverPlayed = true
        }, [key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.PrepareExecutionAsync(batch.Id);
        await fixture.Store.WriteAsync(new Protection { Name = "Nested preservation", Rule = new() { Expression = Group("all", Group("any", Value("genre", "Drama"), Value("kind", "series")), Value("library", "plex:movies")) } });
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(TargetStatus.Skipped, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().Status);
    }
}
