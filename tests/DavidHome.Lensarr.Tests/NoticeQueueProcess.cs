using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

internal sealed class NoticeQueueProcess : IAsyncDisposable
{
    private readonly ServiceProvider provider;
    private readonly AsyncServiceScope scope;
    internal ReportService Reports => scope.ServiceProvider.GetRequiredService<ReportService>();
    internal IReportingStore Store => provider.GetRequiredService<IReportingStore>();
    internal OperationGate Gate => provider.GetRequiredService<OperationGate>();

    internal NoticeQueueProcess(TestFixture fixture, FakeReportRenderer renderer)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSqliteReportingStorage(fixture.DatabasePath);
        services.AddLensarrCore();
        services.AddSingleton(fixture.Clock);
        services.AddSingleton(new ReportingRuntime(false, 30, "https://local.test", 10) { SmtpDelivery = new() { MinimumIntervalSeconds = 0 } });
        services.AddSingleton<ISecretProtector, PlainSecrets>();
        services.AddSingleton<INoticeProtection>(fixture.NoticeProtection);
        services.AddSingleton<IReportSender>(fixture.Sender);
        services.AddSingleton<IReportRenderer>(renderer);
        provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        scope = provider.CreateAsyncScope();
    }

    public async ValueTask DisposeAsync()
    {
        await scope.DisposeAsync();
        await provider.DisposeAsync();
    }
}
