using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DavidHome.Lensarr.Operations;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class StartupApplicationTests
{
    [TestMethod]
    public async Task HttpShellAndProgressDoNotWaitForIdentityOrSynchronousReportingPreparation()
    {
        await using var fixture = new StartupApplicationFixture();
        fixture.Control.SynchronousReporting = true;
        await fixture.StartAsync();
        await fixture.Control.EnteredAsync("identity");
        fixture.SendExistingCookie();
        await PublicAsync(fixture);
        Assert.AreEqual(0, fixture.Store.Reads);
        Assert.AreEqual(0, fixture.Store.Writes);
        await BlockedAsync(fixture);
        fixture.Client.DefaultRequestHeaders.Remove("Cookie");
        fixture.Control.Release("identity");
        await fixture.Control.EnteredAsync("reporting");
        Assert.IsTrue(fixture.State.Snapshot.IdentityReady);
        await PublicAsync(fixture);

        var session = await fixture.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        Assert.IsTrue(session.GetProperty("setupRequired").GetBoolean());
        using var setup = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/setup")
        {
            Content = JsonContent.Create(new { username = "startup-admin", password = "synthetic-startup-password" })
        };
        setup.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        using var created = await fixture.Client.SendAsync(setup);
        Assert.AreEqual(HttpStatusCode.OK, created.StatusCode, await created.Content.ReadAsStringAsync());
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByNameAsync("startup-admin"))!;
            user.PersonId = "prior-person";
            (await users.UpdateAsync(user)).RequireSuccess();
        }
        var pendingSession = await fixture.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        Assert.IsTrue(pendingSession.GetProperty("authenticated").GetBoolean());
        Assert.IsTrue(pendingSession.GetProperty("personLinkPending").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, pendingSession.GetProperty("personId").ValueKind);
        Assert.AreEqual(0, fixture.Store.Reads, "An identity-only session must not follow reporting aliases yet.");
        await BlockedAsync(fixture);
        Assert.AreEqual(0, fixture.Store.Writes);
        fixture.Control.Release("reporting");
        await fixture.Control.EnteredAsync("sync-recovery");
        await fixture.Store.WriteManyAsync([
            new Person { Id = "prior-person", Name = "Prior profile", MergedIntoId = "canonical-person" },
            new Person { Id = "canonical-person", Name = "Current profile" }
        ]);
        fixture.Control.ReleaseAll();
        Assert.IsTrue(await fixture.State.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(15)));
        var completeSession = await fixture.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        Assert.IsFalse(completeSession.GetProperty("personLinkPending").GetBoolean());
        Assert.AreEqual("canonical-person", completeSession.GetProperty("personId").GetString());
    }

    [TestMethod]
    public async Task EachRecoveryMustFinishBeforeReadinessOrAnyWorkerOperationIsReleased()
    {
        await using var fixture = new StartupApplicationFixture();
        await fixture.StartAsync();
        var phases = new[] { "identity", "reporting", "sync-recovery", "cleanup-recovery", "report-recovery", "notification-recovery" };
        foreach (var phase in phases)
        {
            await fixture.Control.EnteredAsync(phase);
            Assert.IsFalse(fixture.State.Snapshot.Ready);
            Assert.AreEqual(0, fixture.Sender.Calls);
            Assert.AreEqual(0, fixture.Plex.Deletes);
            Assert.AreEqual(0, fixture.Plex.Unmonitors);
            await PublicAsync(fixture);
            await BlockedAsync(fixture);
            var rejection = Assert.ThrowsException<DavidHome.Lensarr.Models.ReportingException>(() => fixture.Worker.Enqueue((_, _) => Task.CompletedTask));
            Assert.AreEqual(503, rejection.StatusCode);
            fixture.Control.Release(phase);
        }
        Assert.IsTrue(await fixture.State.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(15)));
        CollectionAssert.AreEqual(phases, fixture.Control.Completed.ToArray());
        using var ready = await fixture.Client.GetAsync("/ready");
        Assert.AreEqual(HttpStatusCode.OK, ready.StatusCode);
        var calls = 0;
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Worker.Enqueue((_, _) =>
        {
            Interlocked.Increment(ref calls);
            dispatched.TrySetResult();
            return Task.CompletedTask;
        });
        await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.AreEqual(1, calls);
        Assert.AreEqual(6, fixture.State.Snapshot.CompletedSteps);
    }

    [DataTestMethod]
    [DataRow("identity")]
    [DataRow("reporting")]
    [DataRow("demo")]
    [DataRow("sync-recovery")]
    [DataRow("cleanup-recovery")]
    [DataRow("report-recovery")]
    [DataRow("notification-recovery")]
    public async Task FailureIsPubliclySafeKeepsHttpAliveAndNeverOpensTheBarrier(string phase)
    {
        await using var fixture = new StartupApplicationFixture();
        fixture.Control.FailurePhase = phase;
        fixture.DemoMode = phase == "demo";
        fixture.Control.ReleaseAll();
        await fixture.StartAsync();
        Assert.IsFalse(await fixture.State.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.AreEqual("failed", fixture.State.Snapshot.Status);
        await PublicAsync(fixture);
        var body = await fixture.Client.GetStringAsync("/api/v1/startup");
        Assert.IsFalse(body.Contains("synthetic-private-startup-sentinel", StringComparison.Ordinal));
        Assert.IsTrue(body.Contains("initialization_failed", StringComparison.Ordinal));
        await fixture.Services.GetRequiredService<ApplicationStartupService>().ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(15));
        await BlockedAsync(fixture);
        Assert.AreEqual(0, fixture.Sender.Calls);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [DataTestMethod]
    [DataRow("identity")]
    [DataRow("reporting")]
    [DataRow("demo")]
    [DataRow("sync-recovery")]
    [DataRow("cleanup-recovery")]
    [DataRow("report-recovery")]
    [DataRow("notification-recovery")]
    public async Task CancellationEndsOwnedWorkAndReadinessWaitersWithoutStoppingHttp(string phase)
    {
        await using var fixture = new StartupApplicationFixture();
        fixture.DemoMode = phase == "demo";
        foreach (var other in new[] { "identity", "reporting", "demo", "sync-recovery", "cleanup-recovery", "report-recovery", "notification-recovery" }.Where(value => value != phase))
        {
            fixture.Control.Release(other);
        }
        await fixture.StartAsync();
        await fixture.Control.EnteredAsync(phase);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await fixture.Services.GetRequiredService<ApplicationStartupService>().StopAsync(cancellation.Token);
        Assert.IsFalse(await fixture.State.WaitAsync(default));
        Assert.AreEqual("cancelled", fixture.State.Snapshot.Status);
        await PublicAsync(fixture);
        await BlockedAsync(fixture);
        Assert.AreEqual(0, fixture.Sender.Calls);
        Assert.AreEqual(0, fixture.Plex.Unmonitors);
    }

    private static async Task PublicAsync(StartupApplicationFixture fixture)
    {
        using var health = await fixture.Client.GetAsync("/health");
        Assert.AreEqual(HttpStatusCode.OK, health.StatusCode, await health.Content.ReadAsStringAsync());
        using var status = await fixture.Client.GetAsync("/api/v1/startup");
        Assert.AreEqual(HttpStatusCode.OK, status.StatusCode, await status.Content.ReadAsStringAsync());
        Assert.IsTrue(status.Headers.CacheControl!.NoStore);
        using var ready = await fixture.Client.GetAsync("/ready");
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.IsNotNull(ready.Headers.RetryAfter);
        var html = await fixture.Client.GetStringAsync("/");
        var asset = Regex.Match(html, @"/dist/app\.[a-f0-9]{12}\.js").Value;
        Assert.IsFalse(string.IsNullOrEmpty(asset));
        using var script = await fixture.Client.GetAsync(asset);
        Assert.AreEqual(HttpStatusCode.OK, script.StatusCode);
    }

    private static async Task BlockedAsync(StartupApplicationFixture fixture)
    {
        var reads = fixture.Store.Reads;
        var writes = fixture.Store.Writes;
        foreach (var (method, path) in new (HttpMethod, string)[]
        {
            (HttpMethod.Get, "/dashboard"), (HttpMethod.Get, "/status"), (HttpMethod.Get, "/tv/browse?view=episodes"),
            (HttpMethod.Post, "/tv/browse/preview"), (HttpMethod.Post, "/cleanup/preview"),
            (HttpMethod.Post, "/cleanup/batches/example/review"), (HttpMethod.Post, "/cleanup/batches/example/execute"),
            (HttpMethod.Post, "/cleanup/batches/example/cancel"), (HttpMethod.Post, "/cleanup/batches/example/ready-email/retry"),
            (HttpMethod.Post, "/reports/example/send"), (HttpMethod.Post, "/reports/deliveries/example/retry"),
            (HttpMethod.Put, "/settings"), (HttpMethod.Post, "/settings/smtp/test"),
            (HttpMethod.Put, "/connections/example"), (HttpMethod.Post, "/connections/example/probe"),
            (HttpMethod.Post, "/connections/plex/setup"), (HttpMethod.Post, "/sync"),
            (HttpMethod.Get, "/artwork/" + new string('a', 64)), (HttpMethod.Head, "/artwork/" + new string('a', 64))
        })
        {
            using var request = new HttpRequestMessage(method, "/api/v1" + path);
            using var response = await fixture.Client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode, method + " " + path);
            Assert.IsNotNull(response.Headers.RetryAfter);
        }
        Assert.AreEqual(reads, fixture.Store.Reads, "Rejected requests must not activate reporting consumers.");
        Assert.AreEqual(writes, fixture.Store.Writes, "Rejected requests must not consume review or queue authorization.");
    }
}
