namespace Nexus.Api.Middleware;

/// <summary>
/// Phase 8: security headers on every API response (including errors —
/// this middleware runs first in the pipeline).
///
/// The API returns JSON only, so the policy is strict by design:
/// <list type="bullet">
/// <item><c>Content-Security-Policy: default-src 'none'; frame-ancestors 'none'</c>
/// — the API serves no HTML/JS of its own, so nothing legitimate is blocked.
/// (The SPA's own CSP lives in the production nginx config — see
/// infrastructure/docker/nginx.conf — because the API cannot speak for
/// the frontend's origins.)</item>
/// <item><c>X-Content-Type-Options: nosniff</c>, <c>X-Frame-Options: DENY</c>,
/// <c>Referrer-Policy: no-referrer</c> — standard hardening.</item>
/// </list>
/// These headers are a compensating control for the accepted risk that
/// tokens live in localStorage (see docs/security/phase8-security-review.md):
/// they do not make localStorage safe, but they shrink the XSS surface
/// (no framing, no MIME sniffing) alongside Angular's default output
/// escaping (no innerHTML / bypassSecurityTrust anywhere in the apps).
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    public const string ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";

    private readonly RequestDelegate _next;

    public SecurityHeadersMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["Content-Security-Policy"] = ContentSecurityPolicy;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            return Task.CompletedTask;
        });

        return _next(context);
    }
}
