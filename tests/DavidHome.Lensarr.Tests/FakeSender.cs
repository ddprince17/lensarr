using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

internal sealed class FakeSender : IReportSender
{
    public int Calls { get; private set; }
    public ReportDelivery? Delivery { get; private set; }
    public SmtpSettings? Settings { get; private set; }
    public bool Fail { get; set; }
    public Func<CancellationToken, Task>? Send { get; set; }
    public Task SendAsync(ReportDelivery delivery, SmtpSettings settings, CancellationToken ct)
    {
        Calls++;
        Delivery = delivery;
        Settings = settings;
        if (Send is not null)
        {
            return Send(ct);
        }
        return Fail ? Task.FromException(new IOException("Simulated network loss after send")) : Task.CompletedTask;
    }
}
