using System.Reflection;
using System.Text.Json;
using DavidHome.Lensarr.AI.OpenAI;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ManualPreservationControllerTests
{
    private const string Prompt = "Preserve family movies";

    [TestMethod]
    public async Task MetadataImportUsesExistingMatchPreviewAndDoesNotCallOpenAiOrSave()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex") with { Genres = ["Family"] }, fixture.Movie("plex", "2", "456"));
        using var http = new HttpClient(new ResponseHandler(_ => throw new InvalidOperationException("Copy and paste must not call OpenAI.")));
        var controller = new PreservationController(fixture.Gate, fixture.Store, new(true), fixture.Catalog, fixture.Cleanup,
            new OpenAiRuleInterpreter(http, new PlainSecrets()), fixture.Listings, fixture.Queries, new ProtectionRemovalService(fixture.Store, fixture.Gate, fixture.Clock));
        var exported = (ManualAiExport)((OkObjectResult)await controller.ExportAiPromptsAsync(new(Prompt), default)).Value!;
        var response = Reply(exported, 1, new
        {
            rule = new { match = "all", genres = new[] { "Family" }, tags = Array.Empty<string>(), collections = Array.Empty<string>(), ratings = Array.Empty<string>(), libraryIds = Array.Empty<string>(), kinds = new[] { "movie" } },
            explanation = "Use the imported Family genre.",
            unresolvedTerms = new[] { "Check audience suitability." }
        });

        var result = Json(((OkObjectResult)await controller.ImportAiRuleAsync(new(Prompt, exported.RequestId, 1, response), default)).Value);

        Assert.AreEqual("Family", result.GetProperty("rule").GetProperty("genres")[0].GetString());
        Assert.AreEqual(1, result.GetProperty("matches").GetArrayLength());
        Assert.AreEqual("Use the imported Family genre.", result.GetProperty("explanation").GetString());
        Assert.AreEqual("Check audience suitability.", result.GetProperty("unresolvedTerms")[0].GetString());
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        Assert.IsFalse((await fixture.Store.ReadAsync<AppSettings>("settings"))!.AiEnabled);
    }

    [TestMethod]
    public async Task TitlePartsReturnCanonicalReviewableTitlesWithFullCatalogCoverageWithoutCallingOrSaving()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync([.. Enumerable.Range(0, 201).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with { Title = $"Title {index}" })]);
        var selector = new FakeTitleSelector();
        var controller = new PreservationTitlesController(fixture.Catalog, fixture.Store, new(true), selector, fixture.Queries);
        var exported = (ManualAiExport)((OkObjectResult)await controller.ExportAiPromptsAsync(new(Prompt), default)).Value!;
        Assert.AreEqual(2, exported.Prompts.Length);
        var response = Reply(exported, 2, new
        {
            selections = new[] { new { candidateIndex = 0, reason = "Review this title." } },
            explanation = "Metadata is incomplete.",
            unresolvedTerms = new[] { "Review suitability." }
        });

        var result = Json(((OkObjectResult)await controller.ImportAiTitlesAsync(new(Prompt, exported.RequestId, 2, response), default)).Value);

        Assert.AreEqual(201, result.GetProperty("catalogCount").GetInt32());
        var item = result.GetProperty("items")[0];
        var key = item.GetProperty("title").GetProperty("key").GetString();
        var snapshot = await fixture.Catalog.ReadCatalogAsync();
        Assert.IsTrue(snapshot.Titles.Any(title => title.Key == key));
        Assert.IsTrue(item.GetProperty("title").GetProperty("available").GetBoolean());
        Assert.AreEqual("Review this title.", item.GetProperty("reason").GetString());
        Assert.AreEqual("Review suitability.", result.GetProperty("unresolvedTerms")[0].GetString());
        Assert.AreEqual(0, selector.Calls);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);

        await fixture.SeedAsync(fixture.Movie("plex", "new", "new"));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.ImportAiTitlesAsync(new(Prompt, exported.RequestId, 2, response), default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
    }

    [TestMethod]
    public void CopyPasteEndpointsRequireTheSameAdministratorPolicyAsConnectedSuggestions()
    {
        foreach (var name in new[] { nameof(PreservationController.ExportAiPromptsAsync), nameof(PreservationController.ImportAiRuleAsync) })
        {
            Assert.IsTrue(typeof(PreservationController).GetMethod(name)!.GetCustomAttributes<AuthorizeAttribute>().Any(attribute => attribute.Policy == "admin"));
        }
        Assert.IsTrue(typeof(PreservationTitlesController).GetCustomAttributes<AuthorizeAttribute>().Any(attribute => attribute.Policy == "admin"));
        foreach (var name in new[] { nameof(PreservationTitlesController.ExportAiPromptsAsync), nameof(PreservationTitlesController.ImportAiTitlesAsync) })
        {
            Assert.IsFalse(typeof(PreservationTitlesController).GetMethod(name)!.IsDefined(typeof(AllowAnonymousAttribute)));
        }
    }

    private static string Reply(ManualAiExport exported, int part, object result) => JsonSerializer.Serialize(new { exported.RequestId, part, result }, ModelJson.Options);
    private static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value, ModelJson.Options);
}
