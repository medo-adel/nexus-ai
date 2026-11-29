using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;

namespace Nexus.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of IRepository&lt;T&gt;. All queries run through the
/// DbContext's global query filters unless the *Unfiltered method is used —
/// and those are reserved for the named tenant-resolution bypass
/// (OrgAccessService) and tests (ADR-002 rule 4).
/// </summary>
public sealed class EfRepository<T> : IRepository<T> where T : class
{
    private readonly NexusDbContext _context;

    public EfRepository(NexusDbContext context)
    {
        _context = context;
    }

    public IQueryable<T> Query() => _context.Set<T>();

    public IQueryable<T> QueryUnfiltered() => _context.Set<T>().IgnoreQueryFilters();

    public async Task<T?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _context.Set<T>().FindAsync(new object[] { id }, ct);
    }

    public async Task<T?> GetByIdUnfilteredAsync(Guid id, CancellationToken ct = default)
    {
        return await _context.Set<T>().IgnoreQueryFilters().FirstOrDefaultAsync(e => EF.Property<Guid>(e, "Id") == id, ct);
    }

    public async Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
    {
        return await _context.Set<T>().FirstOrDefaultAsync(predicate, ct);
    }

    public async Task<T?> FirstOrDefaultUnfilteredAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
    {
        return await _context.Set<T>().IgnoreQueryFilters().FirstOrDefaultAsync(predicate, ct);
    }

    public async Task<bool> AnyAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
    {
        return await _context.Set<T>().AnyAsync(predicate, ct);
    }

    public async Task<bool> AnyUnfilteredAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
    {
        return await _context.Set<T>().IgnoreQueryFilters().AnyAsync(predicate, ct);
    }

    public async Task<int> CountAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default)
    {
        return await _context.Set<T>().CountAsync(predicate, ct);
    }

    public async Task<PagedResult<T>> ListAsync(
        Expression<Func<T, bool>>? predicate,
        int page,
        int pageSize,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        CancellationToken ct = default)
    {
        return await ListInternalAsync(_context.Set<T>(), predicate, page, pageSize, orderBy, ct);
    }

    public async Task<PagedResult<T>> ListUnfilteredAsync(
        Expression<Func<T, bool>>? predicate,
        int page,
        int pageSize,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        CancellationToken ct = default)
    {
        return await ListInternalAsync(_context.Set<T>().IgnoreQueryFilters(), predicate, page, pageSize, orderBy, ct);
    }

    private static async Task<PagedResult<T>> ListInternalAsync(
        IQueryable<T> source,
        Expression<Func<T, bool>>? predicate,
        int page,
        int pageSize,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy,
        CancellationToken ct)
    {
        var safePage = page < 1 ? 1 : page;
        var safePageSize = pageSize < 1 ? 20 : Math.Min(pageSize, 1000);
        if (predicate is not null)
        {
            source = source.Where(predicate);
        }

        var total = await source.CountAsync(ct);
        var ordered = orderBy is not null ? orderBy(source) : source;
        var items = await ordered.Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync(ct);
        return new PagedResult<T>
        {
            Items = items,
            Page = safePage,
            PageSize = safePageSize,
            TotalItems = total,
        };
    }

    public async Task AddAsync(T entity, CancellationToken ct = default)
    {
        await _context.Set<T>().AddAsync(entity, ct);
    }

    public void Update(T entity)
    {
        _context.Set<T>().Update(entity);
    }

    public void Remove(T entity)
    {
        _context.Set<T>().Remove(entity);
    }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        return _context.SaveChangesAsync(ct);
    }
}
