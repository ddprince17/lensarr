namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>One page of results with the total count and one-based pagination information.</summary>
/// <param name="Items">The normalized catalog documents or result elements.</param>
/// <param name="Total">The total matching result count before pagination.</param>
/// <param name="Page">The one-based result page number.</param>
/// <param name="PageSize">The number of result elements requested per page.</param>
/// <typeparam name="T">The result element type.</typeparam>
public record PagedResult<T>(
    T[] Items,
    int Total,
    int Page,
    int PageSize);
