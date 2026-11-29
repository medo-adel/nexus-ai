namespace Nexus.Api.Middleware;

/// <summary>
/// Accepts / propagates the X-Correlation-Id header on every request.
/// If the header is absent, empty, or not a valid UUID, a new UUID is
/// generated. The value is stored in HttpContext.Items["CorrelationId"],
/// echoed on the response, and available to logging / health responses.
/// </summary>
public sealed class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";
    public const string ItemsKey = "CorrelationId";

    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(
            context.Request.Headers.TryGetValue(HeaderName, out var values)
                ? values.FirstOrDefault()
                : null);

        context.Items[ItemsKey] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        // Make it available to Serilog enrichers / log scopes downstream.
        using (Serilog.Context.LogContext.PushProperty("CorrelationId", correlationId))
        {
            await _next(context);
        }
    }

    /// <summary>
    /// Pure, testable rule: keep a supplied valid UUID, otherwise generate one.
    /// </summary>
    public static string ResolveCorrelationId(string? supplied)
    {
        if (!string.IsNullOrWhiteSpace(supplied)
            && Guid.TryParse(supplied.Trim(), out var parsed))
        {
            return parsed.ToString();
        }

        return Guid.NewGuid().ToString();
    }

    /// <summary>Reads the correlation ID stored by this middleware, if any.</summary>
    public static string? GetCorrelationId(HttpContext context)
    {
        return context.Items.TryGetValue(ItemsKey, out var value) ? value as string : null;
    }
}
