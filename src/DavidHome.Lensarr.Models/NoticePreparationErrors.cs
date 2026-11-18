namespace DavidHome.Lensarr.Models;

/// <summary>Adds whitelisted routing to the existing domain exception without changing its type or HTTP status.</summary>
public static class NoticePreparationErrors
{
    /// <summary>Retains the safe error contract and original cause; only explicit typed preparation metadata is projected by HTTP.</summary>
    public static ReportingException Create(string message, NoticePreparationProblem preparation, Exception? innerException = null, int statusCode = 409) =>
        new(message, statusCode, innerException) { NoticePreparation = preparation };
}
