using System.Linq.Expressions;
using Nexus.Application.Common.Models;

namespace Nexus.Application.Common.Interfaces;

/// <summary>
/// Tenant-aware repository. All queries run through the EF Core global query
/// filters of NexusDbContext, so a handler can never accidentally read another
/// organization's rows with a normal query. <see cref="QueryUnfiltered"/> exists
/// only for explicitly reviewed, audited admin paths and tests — it must never
/// be used by a normal handler (ADR-002 rule 4).
/// </summary>
public interface IRepository<T> where T : class
{
    /// <summary>Filtered query (global query filters apply).</summary>
    IQueryable<T> Query();

    /// <summary>Unfiltered query (IgnoreQueryFilters). Reviewed use only.</summary>
    IQueryable<T> QueryUnfiltered();

    Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>By-id lookup ignoring global query filters (reviewed use only, e.g. idempotency replay before any tenant exists).</summary>
    Task<T?> GetByIdUnfilteredAsync(Guid id, CancellationToken cancellationToken = default);

    Task<T?> FirstOrDefaultAsync(
        Expression<Func<T, bool>> predicate,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Unfiltered first-or-default (IgnoreQueryFilters). Reviewed use only:
    /// callers MUST include an explicit OrganizationId (and UserId) predicate
    /// so the query is scoped by construction. Used by OrgAccessService for
    /// tenant resolution during login, when no tenant exists yet (ADR-002
    /// rule 4 — narrow, named bypass, covered by tests).
    /// </summary>
    Task<T?> FirstOrDefaultUnfilteredAsync(
        Expression<Func<T, bool>> predicate,
        CancellationToken cancellationToken = default);

    Task<bool> AnyAsync(
        Expression<Func<T, bool>> predicate,
        CancellationToken cancellationToken = default);

    /// <summary>Unfiltered Any (IgnoreQueryFilters). Same reviewed-use rule as above.</summary>
    Task<bool> AnyUnfilteredAsync(
        Expression<Func<T, bool>> predicate,
        CancellationToken cancellationToken = default);

    Task<int> CountAsync(
        Expression<Func<T, bool>> predicate,
        CancellationToken cancellationToken = default);

    Task<PagedResult<T>> ListAsync(
        Expression<Func<T, bool>>? predicate,
        int page,
        int pageSize,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        CancellationToken cancellationToken = default);

    /// <summary>Unfiltered list (IgnoreQueryFilters). Same reviewed-use rule as above.</summary>
    Task<PagedResult<T>> ListUnfilteredAsync(
        Expression<Func<T, bool>>? predicate,
        int page,
        int pageSize,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        CancellationToken cancellationToken = default);

    Task AddAsync(T entity, CancellationToken cancellationToken = default);

    void Update(T entity);

    void Remove(T entity);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
