using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Nexus.Api.Middleware;
using Nexus.Application.Common.Models;

namespace Nexus.Api.Controllers.V1;

/// <summary>Base controller: maps Result/Result&lt;T&gt; failures to the error envelope + HTTP status (§3.5/§3.6).</summary>
[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    protected IActionResult FromResult<T>(Result<T> result, Func<T, IActionResult>? onSuccess = null)
    {
        if (result.IsSuccess)
        {
            return onSuccess is not null ? onSuccess(result.Value!) : Ok(result.Value);
        }

        return ErrorResult(result.ErrorCode ?? "internal_error", result.ErrorMessage ?? "An unexpected error occurred.");
    }

    protected IActionResult FromResult(Result result, Func<IActionResult>? onSuccess = null)
    {
        if (result.IsSuccess)
        {
            return onSuccess is not null ? onSuccess() : NoContent();
        }

        return ErrorResult(result.ErrorCode ?? "internal_error", result.ErrorMessage ?? "An unexpected error occurred.");
    }

    protected IActionResult ErrorResult(string code, string message)
    {
        var status = code switch
        {
            "not_found" => StatusCodes.Status404NotFound,
            "forbidden" => StatusCodes.Status403Forbidden,
            "conflict" => StatusCodes.Status409Conflict,
            "idempotency_conflict" => StatusCodes.Status409Conflict,
            "approval_expired" => StatusCodes.Status410Gone,
            "unprocessable" => StatusCodes.Status422UnprocessableEntity,
            "file_too_large" => StatusCodes.Status413PayloadTooLarge,
            "unsupported_media_type" => StatusCodes.Status415UnsupportedMediaType,
            "service_unavailable" => StatusCodes.Status503ServiceUnavailable,
            "unauthorized" => StatusCodes.Status401Unauthorized,
            "refresh_token_invalid" => StatusCodes.Status401Unauthorized,
            "validation_failed" => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status400BadRequest,
        };
        var traceId = Activity.Current?.TraceId.ToString() ?? HttpContext.TraceIdentifier;
        return StatusCode(status, ErrorEnvelopeBuilder.Build(code, message, traceId));
    }

    protected string? IdempotencyKey() =>
        Request.Headers.TryGetValue("Idempotency-Key", out var values) ? values.FirstOrDefault() : null;

    protected string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();

    protected PaginationRequest PaginationFromQuery()
    {
        var query = Request.Query;
        int.TryParse(query["page"], out var page);
        int.TryParse(query["pageSize"], out var pageSize);
        return new PaginationRequest(
            Page: page == 0 ? 1 : page,
            PageSize: pageSize == 0 ? 20 : pageSize,
            Sort: query["sort"].FirstOrDefault(),
            Search: query["search"].FirstOrDefault(),
            Filter: query["filter"].FirstOrDefault());
    }

    /// <summary>Parses "role:Member" out of the §3.7 filter string (comma-separated field:value pairs).</summary>
    protected static string? FilterValue(string? filter, string field)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return null;
        }

        foreach (var pair in filter.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split(':', 2);
            if (parts.Length == 2 && parts[0].Trim().Equals(field, StringComparison.OrdinalIgnoreCase))
            {
                return parts[1].Trim();
            }
        }

        return null;
    }
}
