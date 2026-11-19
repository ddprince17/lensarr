using System.Text.Json;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPlanOwnershipMappingTests
{
    [DataTestMethod]
    [DataRow("one", 1)]
    [DataRow("multiple", 3)]
    [DataRow("none", 0)]
    [DataRow("indexing", 0)]
    public void PreparedAdminShapeAddsOnlyFlattenedAuthoritativeOwnership(string state, int count)
    {
        var conflict = state == "none" ? null : new CleanupPlanConflict("scope", state == "indexing" ? null : "plan",
            state == "indexing" ? null : "Existing plan", count, state != "indexing");
        var node = new TvHierarchyNode
        {
            Key = "scope",
            Complete = state == "none",
            Candidate = new(new TitleMetrics
            {
                Item = new CatalogTitle
                {
                    Key = "scope",
                    Title = "Synthetic",
                    Fingerprint = "fingerprint",
                    Sources = [new SourceItem { Id = "source", Files = [new MediaFile("/never-rendered-private-path.mkv", 1000)] }],
                    FileReferenceKeys = ["never-rendered-private-claim"]
                }
            }, state == "none", state == "indexing" ? ["Existing plan ownership is still being indexed."] : [])
            { ActivePlan = conflict }
        };
        var prepared = JsonSerializer.SerializeToElement(TvResponseMapping.PreparedNode(node, true, "revision"), ModelJson.Options);
        Assert.IsTrue(prepared.TryGetProperty("eligible", out _));
        Assert.IsTrue(prepared.TryGetProperty("reasons", out _));
        Assert.IsFalse(prepared.TryGetProperty("candidate", out _));
        Assert.IsFalse(prepared.GetRawText().Contains("never-rendered", StringComparison.Ordinal));
        var active = prepared.GetProperty("activePlan");
        if (state == "none")
        {
            Assert.AreEqual(JsonValueKind.Null, active.ValueKind);
        }
        else
        {
            Assert.AreEqual(count, active.GetProperty("ownerCount").GetInt32());
            Assert.AreEqual(state != "indexing", active.GetProperty("indexReady").GetBoolean());
            Assert.AreEqual(state == "indexing" ? null : "plan", active.GetProperty("owningPlanId").GetString());
            if (state == "indexing")
            {
                Assert.IsFalse(prepared.GetProperty("eligible").GetBoolean());
                StringAssert.Contains(prepared.GetProperty("reasons")[0].GetString()!, "being indexed");
            }
        }
        var ordinary = JsonSerializer.SerializeToElement(TvResponseMapping.Node(node, true), ModelJson.Options);
        Assert.IsFalse(ordinary.TryGetProperty("activePlan", out _));
        var viewer = JsonSerializer.SerializeToElement(TvResponseMapping.PreparedNode(node, false, "revision"), ModelJson.Options);
        Assert.AreEqual(JsonValueKind.Null, viewer.GetProperty("activePlan").ValueKind);
    }
}
