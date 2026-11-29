namespace Nexus.Application.Common.Models;

/// <summary>
/// List envelope (docs/api/01-rest-api-contracts.md §3.7).
/// No list endpoint returns an unbounded array.
/// </summary>
public sealed class PagedResult<T>
{
    public required IReadOnlyList<T> Items { get; init; }
    public required int Page { get; init; }
    public required int PageSize { get; init; }
    public required int TotalItems { get; init; }
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalItems / (double)PageSize);
    public bool HasNextPage => Page < TotalPages;
    public bool HasPreviousPage => Page > 1;

    public static PagedResult<T> Empty(int page, int pageSize) => new()
    {
        Items = Array.Empty<T>(),
        Page = page,
        PageSize = pageSize,
        TotalItems = 0,
    };
}

/// <summary>Validated pagination query parameters (page >= 1, pageSize 1–100).</summary>
public sealed record PaginationRequest(int Page = 1, int PageSize = 20, string? Sort = null, string? Search = null, string? Filter = null)
{
    public int SafePage => Page < 1 ? 1 : Page;

    /// <summary>Above 100 is clamped to 100, not an error (§3.7).</summary>
    public int SafePageSize => PageSize < 1 ? 20 : Math.Min(PageSize, 100);
}
