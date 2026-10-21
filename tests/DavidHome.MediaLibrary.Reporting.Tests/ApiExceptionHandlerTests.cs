using System.Diagnostics;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Diagnostics;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ApiExceptionHandlerTests
{
    [DataTestMethod]
    [DataRow("unexpected", 500)]
    [DataRow("timeout", 500)]
    [DataRow("domain", 409)]
    [DataRow("antiforgery", 400)]
    [DataRow("bad-request", 400)]
    public async Task MiddlewareLogsTheFailureOnceAndReturnsSafeJson(string kind, int expectedStatus)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { SecretCiphertext = "provider-private-value" });
        await fixture.Store.WriteAsync(new AppSettings
        {
            AiKeyCiphertext = "ai-private-value",
            Smtp = new() { PasswordCiphertext = "smtp-private-value" }
        });
        var cause = new IOException("Transport cause: provider-private-value ai-private-value smtp-private-value");
        Exception failure = kind switch
        {
            "domain" => new ReportingException("A safe conflict description.", 409, cause),
            "antiforgery" => new AntiforgeryValidationException("Internal antiforgery description.", cause),
            "bad-request" => new BadHttpRequestException("Internal binding description.", 400),
            "timeout" => new OperationCanceledException("An upstream timeout.", cause),
            _ => new InvalidOperationException("Unexpected internal description.", cause)
        };
        using var provider = new RecordingLoggerProvider();
        using var listener = new DiagnosticListener("Microsoft.AspNetCore");
        await using var services = new ServiceCollection()
            .AddSingleton(listener)
            .AddMetrics()
            .AddLogging(logging => logging.AddProvider(provider).SetMinimumLevel(LogLevel.Warning))
            .AddSingleton<IExceptionDiagnostics>(fixture.Diagnostics)
            .AddExceptionHandler<ApiExceptionHandler>()
            .AddProblemDetails()
            .BuildServiceProvider();
        var application = new ApplicationBuilder(services);
        application.UseExceptionHandler();
        application.Run(_ => throw failure);
        var context = new DefaultHttpContext { RequestServices = services, TraceIdentifier = "test-request-trace" };
        context.Request.Method = "GET";
        context.Request.Path = "/api/v1/test";
        await using var body = new MemoryStream();
        context.Response.Body = body;

        await application.Build()(context);

        Assert.AreEqual(expectedStatus, context.Response.StatusCode);
        body.Position = 0;
        using var json = await JsonDocument.ParseAsync(body);
        var error = json.RootElement.GetProperty("error").GetString()!;
        Assert.AreEqual(context.TraceIdentifier, json.RootElement.GetProperty("traceId").GetString());
        Assert.AreEqual(1, provider.Log.Exceptions.Count, "The .NET 10 middleware must not also emit the original exception.");
        var logged = provider.Log.Exceptions.Single()!;
        Assert.AreNotSame(failure, logged);
        Assert.IsNull(logged.InnerException);
        StringAssert.Contains(logged.ToString(), failure.GetType().FullName!);
        StringAssert.Contains(logged.ToString(), "Stack trace:");
        StringAssert.Contains(provider.Log.Messages.Single(), context.TraceIdentifier);
        if (kind != "bad-request")
        {
            StringAssert.Contains(logged.ToString(), "Transport cause:");
        }
        foreach (var secret in new[] { "provider-private-value", "ai-private-value", "smtp-private-value" })
        {
            Assert.IsFalse(logged.ToString().Contains(secret));
            Assert.IsFalse(json.RootElement.ToString().Contains(secret));
        }
        Assert.AreEqual(kind == "domain" ? failure.Message : kind == "antiforgery"
            ? "Security token expired. Refresh the page and try again." : kind == "bad-request"
                ? "The request has invalid or missing fields." : "The operation failed. Check configuration and connection health.", error);
    }
}
