using System.Diagnostics;
using System.Text.Json.Serialization;
using FluentValidation;

namespace Nexus.Api.Middleware;

/// <summary>
/// Error envelope (docs/api/01-rest-api-contracts.md §3.5):
/// every error is {"error":{"code":...,"message":...,"details":...,
/// "traceId":...,"timestamp":...}}. Success responses are NOT wrapped.
/// </summary>
public sealed record ErrorDetail(
    string Code,
    string Message,
    object? Details,
    string? TraceId,
    string Timestamp);

public sealed record ErrorResponse(ErrorDetail Error);

/// <summary>Pure builder for the error envelope — unit-testable without HTTP.</summary>
public static class ErrorEnvelopeBuilder
{
    public static ErrorResponse Build(
        string code,
        string message,
        string? traceId,
        object? details = null,
        DateTimeOffset? timestamp = null)
    {
        return new ErrorResponse(new ErrorDetail(
            Code: code,
            Message: message,
            Details: details,
            TraceId: traceId,
            Timestamp: (timestamp ?? DateTimeOffset.UtcNow).ToString("o")));
    }
}

/// <summary>
/// Global exception middleware. Any unhandled exception becomes HTTP 500
/// with code "internal_error" and a generic message. Internal details
/// (exception type, message, stack trace) are NEVER leaked to the client;
/// they are logged server-side only.
/// </summary>
public sealed class ExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (ValidationException ex)
        {
            // FluentValidation failure from the MediatR validation behaviour:
            // 400 "validation_failed" with one details entry per failing field
            // (docs/api/01-rest-api-contracts.md §3.6). Field names use the
            // JSON property name.
            _logger.LogWarning(ex, "Validation failed. CorrelationId: {CorrelationId}",
                CorrelationIdMiddleware.GetCorrelationId(context) ?? context.TraceIdentifier);

            var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            var details = ex.Errors.Select(f => new
            {
                field = ToCamelCase(f.PropertyName),
                message = f.ErrorMessage,
                code = f.ErrorCode,
            }).ToList();
            var envelope = ErrorEnvelopeBuilder.Build(
                code: "validation_failed",
                message: "The request failed validation.",
                traceId: traceId,
                details: details);

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsJsonAsync(envelope);
        }
        catch (Exception ex)
        {
            // Log the full exception server-side; the client gets nothing of it.
            _logger.LogError(ex, "Unhandled exception. CorrelationId: {CorrelationId}",
                CorrelationIdMiddleware.GetCorrelationId(context) ?? context.TraceIdentifier);

            var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            var envelope = ErrorEnvelopeBuilder.Build(
                code: "internal_error",
                message: "An unexpected error occurred.",
                traceId: traceId);

            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsJsonAsync(envelope);
        }
    }

    private static string ToCamelCase(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return char.ToLowerInvariant(value[0]) + value[1..];
    }
}
