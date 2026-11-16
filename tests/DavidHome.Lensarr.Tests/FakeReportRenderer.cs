using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class FakeReportRenderer : IReportRenderer
{
    public int Calls { get; private set; }
    public bool Fail { get; set; }
    public int? FailureCall { get; set; }
    public string? ApplicationUrl { get; private set; }
    public Func<Task>? BeforeRender { get; set; }

    public Task<string> RenderEmailAsync(EmailNotice email, string applicationUrl, CancellationToken cancellationToken) =>
        RenderAsync(email.Report, applicationUrl, cancellationToken);

    public async Task<string> RenderAsync(RecipientReport report, string applicationUrl, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        ApplicationUrl = applicationUrl;
        if (BeforeRender is not null)
        {
            await BeforeRender();
        }
        if (Fail || FailureCall == Calls)
        {
            throw new InvalidOperationException("Test rendering failure.");
        }
        return "Rendered notice for " + report.PersonId;
    }
}
