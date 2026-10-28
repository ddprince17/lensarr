using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Controllers;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class SharedMediaConnectionTests
{
    [TestMethod]
    public async Task LinkingAndRemovingFromEitherConnectionUpdatesBothSidesAndPreservesOtherSettings()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jf", ProviderKind.Jellyfin)]);
        var controller = Controller(fixture);
        var input = new ConnectionInput(ProviderKind.Plex, "Plex", "http://local.test", null, false, null, [], [], null, false, false, false,
            SharedMediaConnectionIds: ["jf"]);

        await controller.SaveConnectionAsync("plex", input, default);

        var plex = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        var jellyfin = (await fixture.Store.ReadAsync<Connection>("jf"))!;
        Assert.IsNotNull(plex.SharedMediaGroupId);
        Assert.AreEqual(plex.SharedMediaGroupId, jellyfin.SharedMediaGroupId);
        Assert.IsTrue(jellyfin.Enabled);
        Assert.IsTrue(jellyfin.DeletionEnabled);
        Assert.AreEqual(fixture.Now, jellyfin.LastSuccessfulSync);
        await controller.SaveConnectionAsync("jf", input with { Kind = ProviderKind.Jellyfin, Name = "Jellyfin", SharedMediaConnectionIds = [] }, default);
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.SharedMediaGroupId);
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("jf"))!.SharedMediaGroupId);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    [TestMethod]
    public void JoiningExistingGroupsAndRemovingOneMemberRetainsTheRemainingRelationships()
    {
        Connection[] connections = [new() { Id = "a", Kind = ProviderKind.Plex, SharedMediaGroupId = "old" },
            new() { Id = "b", Kind = ProviderKind.Jellyfin, SharedMediaGroupId = "old" }, new() { Id = "c", Kind = ProviderKind.Plex },
            new() { Id = "unrelated", Kind = ProviderKind.Plex, SharedMediaGroupId = "other" }];
        var joined = SharedMediaGroups.Update(connections[2], ["a", "b"], connections);
        Assert.AreEqual(3, joined.Length);
        Assert.AreEqual(1, joined.Select(connection => connection.SharedMediaGroupId).Distinct().Count());
        var all = joined.Append(connections[3]).ToArray();
        var split = SharedMediaGroups.Update(all.Single(connection => connection.Id == "b"), ["c"], all);
        Assert.IsNull(split.Single(connection => connection.Id == "a").SharedMediaGroupId);
        Assert.AreEqual(split.Single(connection => connection.Id == "b").SharedMediaGroupId, split.Single(connection => connection.Id == "c").SharedMediaGroupId);
        Assert.IsFalse(split.Any(connection => connection.Id == "unrelated"));
        Assert.AreEqual("other", connections[3].SharedMediaGroupId);
    }

    [DataTestMethod]
    [DataRow("plex")]
    [DataRow("missing")]
    [DataRow("tautulli")]
    [DataRow("")]
    [DataRow(null)]
    public async Task InvalidSharingChoicesCannotPartiallyChangeConnections(string? selected)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("tautulli", ProviderKind.Tautulli)]);
        var input = new ConnectionInput(ProviderKind.Plex, "Changed", "http://local.test", null, false, null, [], [], null, false, false, false,
            SharedMediaConnectionIds: [selected!]);

        await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture).SaveConnectionAsync("plex", input, default));

        Assert.AreEqual("plex", (await fixture.Store.ReadAsync<Connection>("plex"))!.Name);
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.SharedMediaGroupId);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    [TestMethod]
    public async Task AFailedProbeDoesNotPersistEitherSideOfASharingChange()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jf", ProviderKind.Jellyfin)]);
        fixture.Plex.Probe = (_, _) => throw new HttpRequestException("Provider unavailable");
        var input = new ConnectionInput(ProviderKind.Plex, "Plex", "http://local.test", "key", true, null, [], [], null, false, false, false,
            SharedMediaConnectionIds: ["jf"]);

        await Assert.ThrowsExceptionAsync<HttpRequestException>(() => Controller(fixture).SaveConnectionAsync("plex", input, default));

        Assert.IsTrue((await fixture.Store.ReadAllAsync<Connection>()).All(connection => connection.SharedMediaGroupId is null));
    }

    private static ConnectionsController Controller(TestFixture fixture) => new(fixture.Gate, fixture.Store, new(false), fixture.Cleanup,
        fixture.Sync, new PlainSecrets(), fixture.PlexSetup)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
    };
}
