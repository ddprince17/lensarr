using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class FakeSender : IReportSender
{
    public int Calls { get; private set; }
    public bool Fail { get; set; }
    public Func<CancellationToken, Task>? Send { get; set; }
    public Task SendAsync(ReportDelivery delivery, SmtpSettings settings, CancellationToken ct)
    {
        Calls++;
        if (Send is not null)
        {
            return Send(ct);
        }
        return Fail ? Task.FromException(new IOException("Simulated network loss after send")) : Task.CompletedTask;
    }
}
