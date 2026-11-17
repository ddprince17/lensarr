using System.Globalization;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace DavidHome.Lensarr.Rendering;

/// <summary>Uses the MVC Razor engine to render notices in HTTP and background operation scopes.</summary>
/// <param name="views">The MVC engine discovering the compiled report and partial views.</param>
/// <param name="tempData">MVC temporary-data support required by the view context.</param>
/// <param name="metadata">The MVC model metadata provider used for strongly typed view data.</param>
/// <param name="services">The current request or operation service scope used by view helpers.</param>
public sealed class RazorReportRenderer(
    IRazorViewEngine views,
    ITempDataProvider tempData,
    IModelMetadataProvider metadata,
    IServiceProvider services) : IReportRenderer
{
    private readonly IRazorViewEngine _views = views ?? throw new ArgumentNullException(nameof(views));
    private readonly ITempDataProvider _tempData = tempData ?? throw new ArgumentNullException(nameof(tempData));
    private readonly IModelMetadataProvider _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
    private readonly IServiceProvider _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <inheritdoc />
    public Task<string> RenderAsync(RecipientReport report, string applicationUrl, CancellationToken cancellationToken) =>
        RenderViewAsync(report, applicationUrl, null, cancellationToken);

    /// <inheritdoc />
    public Task<string> RenderEmailAsync(EmailNotice email, string applicationUrl, CancellationToken cancellationToken) =>
        RenderViewAsync(email.Report, applicationUrl, email, cancellationToken);

    private async Task<string> RenderViewAsync(RecipientReport report, string applicationUrl, EmailNotice? email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();
        var viewPath = email is null ? "/Views/Reports/RemovalNotice.cshtml" : "/Views/Reports/RemovalNoticeEmail.cshtml";
        var result = _views.GetView(executingFilePath: null, viewPath, isMainPage: true);
        if (!result.Success)
        {
            throw new InvalidOperationException("The compiled removal-notice Razor view was not found.");
        }
        var keepUrl = Uri.TryCreate(applicationUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? applicationUrl.TrimEnd('/') + "/#reports?batch=" + Uri.EscapeDataString(report.BatchId) : null;
        var model = new RemovalNoticeViewModel(report, keepUrl, email);
        var httpContext = new DefaultHttpContext { RequestServices = _services, RequestAborted = cancellationToken };
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        var data = new ViewDataDictionary<RemovalNoticeViewModel>(_metadata, new ModelStateDictionary()) { Model = model };
        await using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var context = new ViewContext(actionContext, result.View, data,
            new TempDataDictionary(httpContext, _tempData), writer, new HtmlHelperOptions());
        await result.View.RenderAsync(context).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return writer.ToString();
    }
}
