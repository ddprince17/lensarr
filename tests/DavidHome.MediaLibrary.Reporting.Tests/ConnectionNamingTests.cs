using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Controllers;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ConnectionNamingTests
{
    [TestMethod]
    public async Task OmittedBlankAndNullNamesReceiveUniquePlatformNamesDuringConcurrentSaves()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var controller = Controller(fixture);
        const string json = """{"kind":"plex","baseUrl":"http://local.test","enabled":false,"libraryIds":[],"storageRoots":[]}""";
        var omitted = JsonSerializer.Deserialize<ConnectionInput>(json, ModelJson.Options)!;

        await Task.WhenAll(
            controller.SaveConnectionAsync("first", omitted, default),
            controller.SaveConnectionAsync("second", omitted with
            {
                Name = "  "
            }, default),
            controller.SaveConnectionAsync("third", omitted with
            {
                Name = null
            }, default));

        var saved = await fixture.Store.ReadAllAsync<Connection>();
        CollectionAssert.AreEquivalent(new[] { "Plex", "Plex 2", "Plex 3" }, saved.Select(x => x.Name).ToArray());
        Assert.IsTrue(saved.All(x => !x.Enabled));
    }

    [TestMethod]
    public async Task DefaultNamesReserveDisabledNamesIgnoreCaseAndExcludeTheEditedConnection()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new Connection { Id = "reserved", Kind = ProviderKind.Plex, Name = " plex ", Enabled = false });
        var controller = Controller(fixture);
        var input = new ConnectionInput(ProviderKind.Plex, "", "http://local.test", null, false, null, [], [], null, false, false, false);

        await controller.SaveConnectionAsync("editable", input, default);
        await controller.SaveConnectionAsync("editable", input with
        {
            Name = " "
        }, default);
        await controller.SaveConnectionAsync("jellyfin", input with
        {
            Kind = ProviderKind.Jellyfin
        }, default);

        Assert.AreEqual("Plex 2", (await fixture.Store.ReadAsync<Connection>("editable"))!.Name);
        Assert.AreEqual("Jellyfin", (await fixture.Store.ReadAsync<Connection>("jellyfin"))!.Name);
    }

    [TestMethod]
    public async Task CustomNamesArePreservedAndOverlongNamesAreRejected()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var controller = Controller(fixture);
        var input = new ConnectionInput(ProviderKind.Plex, " Living room ", "http://local.test", null, false, null, [], [], null, false, false, false);

        await controller.SaveConnectionAsync("custom", input, default);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.SaveConnectionAsync("too-long", input with { Name = new string('x', 101) }, default));

        Assert.AreEqual("Living room", (await fixture.Store.ReadAsync<Connection>("custom"))!.Name);
        Assert.IsNull(await fixture.Store.ReadAsync<Connection>("too-long"));
    }

    private static ConnectionsController Controller(TestFixture fixture) => new(fixture.Gate, fixture.Store, new ReportingRuntime(false), fixture.Cleanup, fixture.Sync, new PlainSecrets(), fixture.PlexSetup)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
    };
}
