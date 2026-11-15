using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SyncProgressHttpTests
{
    [TestMethod]
    public async Task StatusExposesBoundedProgressOnlyToAdministrators()
    {
        await using var app = new StartupApplicationFixture();
        await MediaHistoryHttpTests.SeedAsync(app);
        await MediaHistoryHttpTests.StartAsync(app);
        await app.Worker.StopAsync(default);
        var status = app.Services.GetRequiredService<SyncStatus>();
        status.Started();
        status.ConnectionStarted("plex");
        status.Report(new ProviderReadProgress("plex", SyncPhase.ReadingCounters, 0, 100, 1));
        try
        {
            await MediaHistoryHttpTests.SignInAsync(app, "progress-admin", null, true);
            var admin = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/status");
            var progress = admin.GetProperty("syncProgress");
            Assert.AreEqual("readingCounters", progress.GetProperty("phase").GetString());
            Assert.AreEqual(100, progress.GetProperty("counterRowsRead").GetInt32());
            Assert.AreEqual(1, progress.GetProperty("pagesRead").GetInt32());
            Assert.IsTrue(progress.GetProperty("elapsedMilliseconds").GetDouble() >= 0);
            Assert.AreEqual(14, progress.EnumerateObject().Count());
            var text = progress.GetRawText();
            Assert.IsFalse(text.Contains("plex", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(text.Contains("secret", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(text.Contains("http", StringComparison.OrdinalIgnoreCase));
            await MediaHistoryHttpTests.SignInAsync(app, "progress-viewer", "alice", false);
            var viewer = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/status");
            Assert.AreEqual(JsonValueKind.Null, viewer.GetProperty("syncProgress").ValueKind);
            Assert.AreEqual(JsonValueKind.Null, viewer.GetProperty("activeConnection").ValueKind);
        }
        finally
        {
            status.Completed();
        }
    }
}
