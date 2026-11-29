using Nexus.Application.Common.Interfaces;
using StackExchange.Redis;

namespace Nexus.Infrastructure.Cache;

/// <summary>
/// Redis-backed rate-limit store (docs/api/02-messaging-contracts.md §4.3).
/// Fixed-window counter: INCR on nexus:ratelimit:{scope}:{key}:{endpoint}:{window},
/// with expiry = window length. The window is a Unix-seconds-aligned bucket.
/// </summary>
public sealed class RedisRateLimitStore : IRateLimitStore
{
    private readonly IDatabase _database;

    public RedisRateLimitStore(IConnectionMultiplexer connection)
    {
        _database = connection.GetDatabase();
    }

    public bool IsDistributed => true;

    public async Task<long> IncrementAsync(string key, TimeSpan window, CancellationToken ct = default)
    {
        var count = await _database.StringIncrementAsync(key);
        if (count == 1)
        {
            await _database.KeyExpireAsync(key, window);
        }

        return count;
    }
}

/// <summary>
/// In-memory rate-limit store.
/// FALLBACK ONLY — clearly labelled: counters live in this process only, so
/// limits do not hold across instances or restarts. Used when Redis is
/// unavailable (tests, local runs without Redis) and the startup log says so.
/// </summary>
public sealed class InMemoryRateLimitStore : IRateLimitStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (long Count, DateTimeOffset ExpiresAt)> _counters = new();

    public bool IsDistributed => false;

    public Task<long> IncrementAsync(string key, TimeSpan window, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;
            if (!_counters.TryGetValue(key, out var entry) || entry.ExpiresAt <= now)
            {
                entry = (0, now.Add(window));
            }

            entry = (entry.Count + 1, entry.ExpiresAt);
            _counters[key] = entry;
            return Task.FromResult(entry.Count);
        }
    }
}

/// <summary>
/// Redis-backed idempotency store (docs/api/01-rest-api-contracts.md §3.8,
/// docs/api/02-messaging-contracts.md §4.4). Value is JSON {bodyHash, resourceId}, TTL 24h.
/// </summary>
public sealed class RedisIdempotencyStore : IIdempotencyStore
{
    private readonly IDatabase _database;

    public RedisIdempotencyStore(IConnectionMultiplexer connection)
    {
        _database = connection.GetDatabase();
    }

    public async Task<IdempotencyRecord?> GetAsync(string key, CancellationToken ct = default)
    {
        var value = await _database.StringGetAsync(key);
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        var parts = value.ToString().Split('|', 2);
        return parts.Length == 2 && Guid.TryParse(parts[1], out var resourceId)
            ? new IdempotencyRecord(parts[0], resourceId)
            : null;
    }

    public async Task SetAsync(string key, IdempotencyRecord record, CancellationToken ct = default)
    {
        await _database.StringSetAsync(key, $"{record.BodyHash}|{record.ResourceId}", TimeSpan.FromHours(24));
    }
}

/// <summary>
/// In-memory idempotency store. FALLBACK ONLY (same caveat as
/// InMemoryRateLimitStore): replays do not survive a restart or a second
/// instance. Used when Redis is unavailable; the startup log says so.
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (IdempotencyRecord Record, DateTimeOffset ExpiresAt)> _records = new();

    public Task<IdempotencyRecord?> GetAsync(string key, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_records.TryGetValue(key, out var entry) && entry.ExpiresAt > DateTimeOffset.UtcNow)
            {
                return Task.FromResult<IdempotencyRecord?>(entry.Record);
            }

            return Task.FromResult<IdempotencyRecord?>(null);
        }
    }

    public Task SetAsync(string key, IdempotencyRecord record, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _records[key] = (record, DateTimeOffset.UtcNow.AddHours(24));
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Redis-backed event dedup (messaging contracts §7.2:
/// <c>nexus:dedup:event:{eventId}</c>, TTL 24h). Phase 5: used by the
/// document-event consumer; the execution-event consumer still uses
/// its in-memory dedup (open issue, carried forward).
/// </summary>
public sealed class RedisEventDedupStore : Nexus.Application.Common.Interfaces.IEventDedupStore
{
    private readonly IDatabase _database;

    public RedisEventDedupStore(IConnectionMultiplexer connection)
    {
        _database = connection.GetDatabase();
    }

    public async Task<bool> TryMarkSeenAsync(string eventId, CancellationToken ct = default)
    {
        // SET NX with expiry: true when the key was newly created.
        var key = $"nexus:dedup:event:{eventId}";
        return await _database.StringSetAsync(key, "1", TimeSpan.FromHours(24), When.NotExists);
    }
}

/// <summary>
/// In-memory event dedup fallback (single instance only). The startup
/// log says when this fallback is active, exactly like the other
/// in-memory stores in this file.
/// </summary>
public sealed class InMemoryEventDedupStore : Nexus.Application.Common.Interfaces.IEventDedupStore
{
    private readonly object _lock = new();
    private readonly HashSet<string> _seen = new();
    private readonly Dictionary<string, DateTimeOffset> _expires = new();

    public Task<bool> TryMarkSeenAsync(string eventId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;
            if (_seen.Contains(eventId) && _expires.GetValueOrDefault(eventId) > now)
            {
                return Task.FromResult(false);
            }

            _seen.Add(eventId);
            _expires[eventId] = now.AddHours(24);
            return Task.FromResult(true);
        }
    }
}
