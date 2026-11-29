using System.Diagnostics;
using Nexus.Application.Common.Interfaces;

namespace Nexus.Api.Middleware;

/// <summary>
/// Tenant middleware (docs/api/01-rest-api-contracts.md §3.2, ADR-002).
/// For organization-scoped routes the {organizationId} in the path MUST equal
/// the organizationId in the JWT. A mismatch returns 403 "forbidden" (never
/// 404, to avoid leaking existence). Runs after authentication, before
/// authorization, so policies see an already-validated tenant.
/// The client must not send X-Organization-Id; if sent it is ignored.
/// </summary>
public sealed class TenantMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TenantMiddleware> _logger;

    public TenantMiddleware(RequestDelegate next, ILogger<TenantMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, ICurrentTenant tenant)
    {
        var pathOrgId = ResolvePathOrganizationId(context);
        if (pathOrgId.HasValue && tenant.IsAuthenticated)
        {
            if (tenant.OrganizationId != pathOrgId.Value)
            {
                _logger.LogWarning(
                    "Cross-tenant access denied: user {UserId} (org {TokenOrgId}) requested org {PathOrgId}. CorrelationId: {CorrelationId}",
                    tenant.UserId, tenant.OrganizationId, pathOrgId.Value,
                    CorrelationIdMiddleware.GetCorrelationId(context) ?? context.TraceIdentifier);

                var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
                var envelope = ErrorEnvelopeBuilder.Build(
                    code: "forbidden",
                    message: "You do not have access to this organization.",
                    traceId: traceId);

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsJsonAsync(envelope);
                return;
            }
        }

        await _next(context);
    }

    /// <summary>
    /// Pure, testable rule: the route value "organizationId" (when present and
    /// a valid GUID) is the path tenant. Organization creation
    /// (POST /api/v1/organizations) has no such value and is skipped.
    /// </summary>
    public static Guid? ResolvePathOrganizationId(HttpContext context)
    {
        if (context.Request.RouteValues.TryGetValue("organizationId", out var value)
            && value is not null
            && Guid.TryParse(value.ToString(), out var orgId))
        {
            return orgId;
        }

        return null;
    }
}
