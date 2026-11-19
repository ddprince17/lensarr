using System.Reflection;
using DavidHome.Lensarr.Contracts;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

public class ReviewRenewalProxy : DispatchProxy
{
    internal ICleanupReviewStore Inner { get; set; } = null!;
    internal int BusyRenewals { get; set; }
    internal bool LoseOwnership { get; set; }
    internal bool UnexpectedFailure { get; set; }
    internal TaskCompletionSource<bool>? PendingRenewal { get; set; }
    internal int Renewals { get; private set; }
    internal TaskCompletionSource Attempted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(ICleanupReviewStore.RenewAsync))
        {
            Renewals++;
            if (PendingRenewal is not null)
            {
                Attempted.TrySetResult();
                return PendingRenewal.Task;
            }
            if (UnexpectedFailure)
            {
                return Task.FromException<bool>(new InvalidOperationException("Controlled renewal failure"));
            }
            if (LoseOwnership)
            {
                return Task.FromResult(false);
            }
        }
        if (targetMethod.Name == nameof(ICleanupReviewStore.RenewAsync) && BusyRenewals-- > 0)
        {
            Attempted.TrySetResult();
            return Task.FromException<bool>(new SqliteException("Controlled database busy", 5));
        }
        return targetMethod.Invoke(Inner, args);
    }
}
