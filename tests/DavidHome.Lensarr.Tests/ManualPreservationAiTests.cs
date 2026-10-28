using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ManualPreservationAiTests
{
    private const string Prompt = "Preserve family movies";
    private static readonly RuleVocabulary Vocabulary = new(["Family", "Drama"], ["Kids"], ["Favourites"], ["PG"], ["movies"]);
    private const string RuleResult = """{"rule":{"match":"all","genres":["Family"],"tags":[],"collections":[],"ratings":[],"libraryIds":[],"kinds":["movie"]},"explanation":"Imported family metadata.","unresolvedTerms":["Review audience suitability."]}""";
    private const string TitleResult = """{"selections":[{"candidateIndex":0,"reason":"Family metadata."}],"explanation":"Review this family title.","unresolvedTerms":["Audience suitability needs review."]}""";

    [DataTestMethod]
    [DataRow("")]
    [DataRow("```json\n")]
    [DataRow("```\n")]
    [DataRow("```JSON\r\n")]
    public void RuleRoundTripPreservesExplanationLimitationsAndEditableConditions(string fence)
    {
        var exported = ManualPreservationAi.ExportRule(Prompt, Vocabulary);
        var reply = Reply(exported, 1, RuleResult);
        if (fence.Length > 0)
        {
            reply = fence + reply + "\n```";
        }

        var draft = ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 1, " \n" + reply + "\n ", Vocabulary);

        CollectionAssert.AreEqual(new[] { "Family" }, draft.Rule.Genres);
        CollectionAssert.AreEqual(new[] { MediaKind.Movie }, draft.Rule.Kinds);
        Assert.AreEqual("all", draft.Rule.Match);
        Assert.AreEqual("Imported family metadata.", draft.Explanation);
        CollectionAssert.AreEqual(new[] { "Review audience suitability." }, draft.UnresolvedTerms);
        Assert.IsTrue(exported.Prompts.Single().Contains(Prompt));
    }

    [TestMethod]
    public void PortablePromptsContainTheSameInstructionsInputAndResultSchemaAsConnectedAi()
    {
        var definition = PreservationAiPrompts.Rule(Prompt, Vocabulary);
        var exported = ManualPreservationAi.ExportRule(Prompt, Vocabulary);
        var text = exported.Prompts.Single();
        Assert.IsTrue(text.Contains(definition.Instructions));
        Assert.IsTrue(text.EndsWith(definition.Input, StringComparison.Ordinal));
        using var schema = JsonDocument.Parse(text.Split("Required response schema:\n")[1].Split("\n\nInput data:\n")[0]);
        Assert.IsTrue(JsonElement.DeepEquals(definition.Schema, schema.RootElement.GetProperty("properties").GetProperty("result")));
        Assert.AreEqual(exported.RequestId, schema.RootElement.GetProperty("properties").GetProperty("requestId").GetProperty("enum")[0].GetString());
        Assert.AreEqual(1, schema.RootElement.GetProperty("properties").GetProperty("part").GetProperty("enum")[0].GetInt32());
    }

    [DataTestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"rule\":null,\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"rule\":{\"genres\":[\"Family\"]},\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"rule\":{},\"explanation\":null,\"unresolvedTerms\":[]}")]
    public void MissingOrNullRuleFieldsAreRejectedLocally(string result)
    {
        var exported = ManualPreservationAi.ExportRule(Prompt, Vocabulary);
        var error = Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 1, Reply(exported, 1, result), Vocabulary));
        Assert.AreEqual(400, error.StatusCode);
    }

    [DataTestMethod]
    [DataRow("Family", "Invented genre")]
    [DataRow("\"genres\":[\"Family\"]", "\"genres\":null")]
    [DataRow("\"movie\"", "0")]
    [DataRow("\"movie\"", "\"episode\"")]
    [DataRow("\"match\":\"all\"", "\"match\":\"xor\"")]
    [DataRow("\"match\":\"all\"", "\"match\":\"all\",\"match\":\"any\"")]
    [DataRow("\"rule\":{", "\"rule\":{\"expression\":null,")]
    [DataRow("\"explanation\":\"Imported family metadata.\"", "\"explanation\":\"\"")]
    [DataRow("\"unresolvedTerms\":[\"Review audience suitability.\"]", "\"unresolvedTerms\":null")]
    public void UnsupportedMetadataWrongTypesDuplicateFieldsAndExtraFieldsCannotBecomeRules(string old, string replacement)
    {
        var exported = ManualPreservationAi.ExportRule(Prompt, Vocabulary);
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 1,
            Reply(exported, 1, RuleResult.Replace(old, replacement)), Vocabulary));
    }

    [DataTestMethod]
    [DataRow("not JSON private-key")]
    [DataRow("Here is the reply: {}")]
    [DataRow("```javascript\n{}\n```")]
    [DataRow("```json\n{}")]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("{}")]
    public void InvalidEnvelopesAreUserSafeAndNeverExtractArbitraryEmbeddedJson(string response)
    {
        var exported = ManualPreservationAi.ExportRule(Prompt, Vocabulary);
        var error = Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 1, response, Vocabulary));
        Assert.IsFalse(error.Message.Contains("private-key"));
        if (response == "not JSON private-key")
        {
            Assert.IsInstanceOfType<JsonException>(error.InnerException);
        }
    }

    [TestMethod]
    public void WrongRequestsPartsChangedPromptsAndChangedVocabularyAreRejected()
    {
        var exported = ManualPreservationAi.ExportRule(Prompt, Vocabulary);
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 2, Reply(exported, 2, RuleResult), Vocabulary));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 1, Reply(exported, 2, RuleResult), Vocabulary));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 1, Reply(exported with { RequestId = "another-request" }, 1, RuleResult), Vocabulary));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule("Preserve dramas", exported.RequestId, 1, Reply(exported, 1, RuleResult), Vocabulary));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportRule(Prompt, exported.RequestId, 1, Reply(exported, 1, RuleResult), Vocabulary with { Genres = ["Family", "Drama", "Animation"] }));
    }

    [TestMethod]
    public void EveryTitleIsExportedOnceInBoundedNumberedPartsWithoutInternalIdentities()
    {
        var candidates = Enumerable.Range(0, 405).Select(Candidate).ToArray();
        var exported = ManualPreservationAi.ExportTitles(Prompt, candidates);
        Assert.AreEqual(405, exported.CatalogCount);
        Assert.AreEqual(3, exported.Prompts.Length);
        var seen = new HashSet<string>();
        for (var index = 0; index < exported.Prompts.Length; index++)
        {
            var text = exported.Prompts[index];
            Assert.IsTrue(text.StartsWith($"Lensarr preservation proposal — part {index + 1} of 3."));
            Assert.IsTrue(text.Length < 90000);
            Assert.IsFalse(text.Contains("canonical-key"));
            Assert.IsFalse(text.Contains("filePath"));
            Assert.IsFalse(text.Contains("activeSeconds"));
            Assert.IsTrue(text.Contains("catalog-wide rankings"));
            using var input = JsonDocument.Parse(text.Split("\n\nInput data:\n")[1]);
            var catalog = input.RootElement.GetProperty("catalog");
            Assert.IsTrue(catalog.GetArrayLength() <= 200);
            foreach (var title in catalog.EnumerateArray())
            {
                Assert.IsTrue(seen.Add(title.GetProperty("title").GetString()!));
            }
        }
        Assert.AreEqual(405, seen.Count);
    }

    [TestMethod]
    public void MetadataHeavyCatalogsAreSplitWithoutDroppingCandidates()
    {
        var labels = Enumerable.Repeat(new string('x', 400), 24).ToArray();
        var candidates = Enumerable.Range(0, 9).Select(index => Candidate(index) with { Genres = labels, Tags = labels, Collections = labels, Ratings = labels }).ToArray();
        var exported = ManualPreservationAi.ExportTitles(Prompt, candidates);
        Assert.IsTrue(exported.Prompts.Length > 1);
        Assert.IsTrue(exported.Prompts.All(text => text.Length < 90000));
        Assert.AreEqual(9, PreservationAiPrompts.TitleBatches(candidates).Sum(batch => batch.Length));
    }

    [TestMethod]
    public void CatalogReorderingRetainsTheSnapshotAndEachReplyResolvesWithinItsOwnPart()
    {
        var candidates = Enumerable.Range(0, 405).Select(Candidate).ToArray();
        var exported = ManualPreservationAi.ExportTitles(Prompt, candidates);
        var reversed = candidates.Reverse().ToArray();
        Assert.AreEqual(exported.RequestId, ManualPreservationAi.ExportTitles(Prompt, reversed).RequestId);
        var batches = PreservationAiPrompts.TitleBatches(candidates);
        var keys = new HashSet<string>();
        for (var part = 1; part <= batches.Length; part++)
        {
            var draft = ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, part, Reply(exported, part, TitleResult), reversed);
            Assert.AreEqual(batches[part - 1][0].Key, draft.Selections.Single().ItemKey);
            Assert.IsTrue(keys.Add(draft.Selections.Single().ItemKey));
            Assert.AreEqual("Family metadata.", draft.Selections.Single().Reason);
            Assert.AreEqual("Review this family title.", draft.Explanation);
            Assert.AreEqual("Audience suitability needs review.", draft.UnresolvedTerms.Single());
        }
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 2, Reply(exported, 1, TitleResult), candidates));
    }

    [TestMethod]
    public void ChangedKeysWithIdenticalVisibleMetadataCannotRetargetAnOldTitleReply()
    {
        var candidates = new[] { Candidate(0) };
        var exported = ManualPreservationAi.ExportTitles(Prompt, candidates);
        var changed = new[] { candidates[0] with { Key = "different-canonical-key" } };
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, Reply(exported, 1, TitleResult), changed));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, Reply(exported, 1, TitleResult), [candidates[0], Candidate(1)]));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, Reply(exported, 1, TitleResult), [candidates[0] with { Genres = ["Drama"] }]));
    }

    [DataTestMethod]
    [DataRow("{}")]
    [DataRow("{\"selections\":null,\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":-1,\"reason\":\"Wrong\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":1,\"reason\":\"Invented\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":\"0\",\"reason\":\"Wrong type\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":0.5,\"reason\":\"Wrong type\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":0,\"reason\":null}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":0,\"reason\":\"\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[{\"candidateIndex\":0,\"reason\":\"A\"},{\"candidateIndex\":0,\"reason\":\"B\"}],\"explanation\":\"Review\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[],\"explanation\":\"\",\"unresolvedTerms\":[]}")]
    [DataRow("{\"selections\":[],\"explanation\":\"Review\",\"unresolvedTerms\":[null]}")]
    [DataRow("{\"selections\":[],\"explanation\":\"Review\",\"unresolvedTerms\":[],\"save\":true}")]
    public void InvalidTitleSelectionsAreRejectedLocally(string result)
    {
        var candidates = new[] { Candidate(0) };
        var exported = ManualPreservationAi.ExportTitles(Prompt, candidates);
        var error = Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, Reply(exported, 1, result), candidates));
        Assert.AreEqual(400, error.StatusCode);
    }

    [TestMethod]
    public void EmptySelectionsAreValidAndOversizedOrIncompleteRepliesRemainErrors()
    {
        var candidates = new[] { Candidate(0) };
        var exported = ManualPreservationAi.ExportTitles(Prompt, candidates);
        var result = """{"selections":[],"explanation":"No titles matched.","unresolvedTerms":[]}""";
        Assert.AreEqual(0, ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, Reply(exported, 1, result), candidates).Selections.Length);
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, new string('x', ManualPreservationAi.MaximumReplyCharacters + 1), candidates));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, Reply(exported, 1, result)[..^2], candidates));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ImportTitles(Prompt, exported.RequestId, 1, Reply(exported, 1, TitleResult.Replace("Family metadata.", new string('x', 601))), candidates));
        Assert.AreEqual(0, ManualPreservationAi.ExportTitles(Prompt, []).Prompts.Length);
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    [DataRow("ab")]
    public void InvalidPromptsAreRejectedBeforeExport(string? prompt)
    {
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ExportRule(prompt!, Vocabulary));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ExportTitles(prompt!, []));
        Assert.ThrowsException<ReportingException>(() => ManualPreservationAi.ExportRule(new string('x', 2001), Vocabulary));
    }

    private static TitleSelectionCandidate Candidate(int index) => new($"canonical-key-{index:D4}", $"Title {index}", MediaKind.Movie, 2000, ["Family"], [], [], ["PG"]);

    private static string Reply(ManualAiExport exported, int part, string result) =>
        JsonSerializer.Serialize(new { exported.RequestId, part, result = JsonSerializer.Deserialize<JsonElement>(result) }, ModelJson.Options);
}
