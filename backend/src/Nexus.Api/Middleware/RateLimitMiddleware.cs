using System.Diagnostics;
using Nexus.Application.Common.Interfaces;

namespace Nexus.Api.Middleware;

/// <summary>
/// Rate-limit middleware (docs/api/01-rest-api-contracts.md §3.4,
/// docs/api/02-messaging-contracts.md §4.3). Fixed-window counters, per user
/// and per organization, via IRateLimitStore (Redis when available, labelled
/// in-memory fallback otherwise). Exceeded limits return 429 "rate_limited"
/// with a Retry-After header (seconds).
///
/// Limits (configuration Nexus:RateLimits, per minute):
///   LoginPerMinute (default 5, per IP — no user exists yet),
///   DefaultPerUserPerMinute (default 120), DefaultPerOrgPerMinute (default 1000).
/// /health and /ready are never rate-limited (orchestrator probes).
/// </summary>
public sealed class RateLimitMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IRateLimitStore _store;
    private readonly IConfiguration _configuration;
    private readonly ILogger<RateLimitMiddleware> _logger;

    public RateLimitMiddleware(
        RequestDelegate next,
        IRateLimitStore store,
        IConfiguration configuration,
        ILogger<RateLimitMiddleware> logger)
    {
        _next = next;
        _store = store;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, ICurrentTenant tenant)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (path.Equals("/health", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/ready", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var window = TimeSpan.FromMinutes(1);
        var windowStart = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60 * 60;
        var endpoint = EndpointKey(path);

        if (IsLoginEndpoint(path))
        {
            var limit = _configuration.GetValue("Nexus:RateLimits:LoginPerMinute", 5);
            var key = $"nexus:ratelimit:ip:{ClientIp(context)}:{endpoint}:{windowStart}";
            if (!await CheckAsync(key, limit, window, context))
            {
                return;
            }
        }
        else if (tenant.IsAuthenticated && tenant.UserId.HasValue)
        {
            var userLimit = _configuration.GetValue("Nexus:RateLimits:DefaultPerUserPerMinute", 120);
            var userKey = $"nexus:ratelimit:user:{tenant.UserId}:{endpoint}:{windowStart}";
            if (!await CheckAsync(userKey, userLimit, window, context))
            {
                return;
            }

            if (tenant.OrganizationId.HasValue)
            {
                var orgLimit = _configuration.GetValue("Nexus:RateLimits:DefaultPerOrgPerMinute", 1000);
                var orgKey = $"nexus:ratelimit:org:{tenant.OrganizationId}:{endpoint}:{windowStart}";
                if (!await CheckAsync(orgKey, orgLimit, window, context))
                {
                    return;
                }
            }
        }

        await _next(context);
    }

    private async Task<bool> CheckAsync(string key, int limit, TimeSpan window, HttpContext context)
    {
        var count = await _store.IncrementAsync(key, window);
        if (count <= limit)
        {
            return true;
        }

        _logger.LogWarning("Rate limit exceeded for key {Key} (count {Count} > limit {Limit})", key, count, limit);
        var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
        var envelope = ErrorEnvelopeBuilder.Build(
            code: "rate_limited",
            message: "Too many requests. Please try again shortly.",
            traceId: traceId);

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.RetryAfter = "60";
        await context.Response.WriteAsJsonAsync(envelope);
        return false;
    }

    private static bool IsLoginEndpoint(string path) =>
        path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/v1/auth/refresh", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/v1/auth/forgot-password", StringComparison.OrdinalIgnoreCase);

    /// <summary>Endpoint key for the rate-limit counter: the path with GUIDs normalised.</summary>
    public static string EndpointKey(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => Guid.TryParse(s, out _) ? "{id}" : s);
        return string.Join("-", segments);
    }

    private static string ClientIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
