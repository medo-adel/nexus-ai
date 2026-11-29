namespace Nexus.Application.Common.Interfaces;

/// <summary>
/// Rate-limit counter store (docs/api/02-messaging-contracts.md §4.3).
/// Key pattern: nexus:ratelimit:{scope}:{key}:{endpoint}:{window}.
/// Redis-backed in production; the in-memory implementation is an explicitly
/// labelled fallback for single-instance dev/test only.
/// </summary>
public interface IRateLimitStore
{
    /// <summary>True when the caller runs on Redis (shared across instances).</summary>
    bool IsDistributed { get; }

    /// <summary>
    /// Atomically increments the counter for the window and returns the new
    /// count. The window is a Unix-seconds-aligned bucket of windowSeconds.
    /// </summary>
    Task<long> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken = default);
}

/// <summary>
/// Idempotency store (docs/api/01-rest-api-contracts.md §3.8).
/// Keys are scoped per user + organization + endpoint path and retained 24h.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>Returns the stored body-hash + resource id, or null when unseen.</summary>
    Task<IdempotencyRecord?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Stores the record for 24 hours.</summary>
    Task SetAsync(string key, IdempotencyRecord record, CancellationToken cancellationToken = default);
}

public sealed record IdempotencyRecord(string BodyHash, Guid ResourceId);
