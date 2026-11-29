using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application.Common.Interfaces;

namespace Nexus.Infrastructure.AiService;

/// <summary>
/// Internal AI service client (FastAPI on http://localhost:8000).
/// Internal contract (docs/handover/phase4.md):
/// - POST /executions {execution_id, organization_id, user_id, task, input, language, agent_configs} -> 202
/// - GET /executions/{id} -> status + steps + token usage
/// - POST /executions/{id}/cancel -> 200
/// - POST /executions/{id}/resume-approval {approvalId, decision, comment} -> 200
/// No service-to-service auth in v1 (internal localhost only) — open
/// issue, see handover. Failures return false/null and are logged; the
/// caller never throws for an AI-service outage (the RabbitMQ command
/// path is the primary one; this REST surface is the synchronous
/// control plane).
/// </summary>
public sealed class AiServiceClient : IAiServiceClient
{
    private readonly HttpClient _http;
    private readonly ILogger<AiServiceClient> _logger;

    public AiServiceClient(IHttpClientFactory httpFactory, ILogger<AiServiceClient> logger)
    {
        _http = httpFactory.CreateClient("AiService");
        _logger = logger;
    }

    /// <summary>
    /// Deletes one document version's Qdrant points (Phase 5 internal
    /// route DELETE /knowledge/documents/{id}/versions/{version}/points).
    /// Returns false (logged) when the AI service is unreachable — the
    /// caller must not fail the SQL versioning on a vector-store hiccup,
    /// but the failure is audit-logged as an open cleanup item.
    /// </summary>
    public async Task<bool> DeleteVersionPointsAsync(
        Guid organizationId, Guid documentId, int version, CancellationToken ct = default)
    {
        try
        {
            var uri = $"/knowledge/documents/{documentId}/versions/{version}/points" +
                $"?organizationId={Uri.EscapeDataString(organizationId.ToString())}";
            using var response = await _http.DeleteAsync(uri, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "AiService delete-version-points failed for document {DocumentId} v{Version}.",
                documentId, version);
            return false;
        }
    }

    public async Task<bool> CancelExecutionAsync(Guid executionId, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsync($"/executions/{executionId}/cancel", null, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiService cancel failed for execution {ExecutionId}.", executionId);
            return false;
        }
    }

    public async Task<bool> StartExecutionAsync(
        Guid executionId,
        Guid organizationId,
        Guid userId,
        string task,
        string language = "ar",
        string? inputJson = null,
        CancellationToken ct = default)
    {
        try
        {
            object? input = null;
            if (!string.IsNullOrWhiteSpace(inputJson))
            {
                input = JsonSerializer.Deserialize<Dictionary<string, object?>>(inputJson);
            }

            using var response = await _http.PostAsJsonAsync("/executions", new
            {
                execution_id = executionId.ToString(),
                organization_id = organizationId.ToString(),
                user_id = userId.ToString(),
                task,
                input = input ?? new Dictionary<string, object?> { ["task"] = task },
                language,
            }, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiService start failed for execution {ExecutionId}.", executionId);
            return false;
        }
    }

    public async Task<bool> ResumeApprovalAsync(
        Guid executionId, Guid approvalId, string decision, string? comment,
        Guid? approverUserId = null,
        int? approvalsReceivedCount = null,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"/executions/{executionId}/resume-approval",
                new
                {
                    approvalId = approvalId.ToString(),
                    decision,
                    comment,
                    approverUserId = approverUserId?.ToString(),
                    approvalsReceivedCount,
                },
                ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "AiService resume-approval failed for execution {ExecutionId}, approval {ApprovalId}.",
                executionId, approvalId);
            return false;
        }
    }

    public async Task<bool> RetryFromCheckpointAsync(Guid executionId, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsync($"/executions/{executionId}/retry", null, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "AiService checkpoint retry failed for execution {ExecutionId}.", executionId);
            return false;
        }
    }

    public async Task<bool> ExpireApprovalAsync(Guid executionId, string outcome, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(
                $"/executions/{executionId}/expire-approval",
                new { outcome },
                ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "AiService expire-approval failed for execution {ExecutionId}.", executionId);
            return false;
        }
    }

    public async Task<AiServiceExecutionStatus?> GetExecutionStatusAsync(Guid executionId, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync($"/executions/{executionId}", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var steps = new List<AiServiceStepStatus>();
            if (root.TryGetProperty("steps", out var stepsElement) && stepsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var step in stepsElement.EnumerateArray())
                {
                    steps.Add(new AiServiceStepStatus(
                        step.GetProperty("agentType").GetString() ?? string.Empty,
                        step.GetProperty("status").GetString() ?? string.Empty,
                        step.TryGetProperty("errorCode", out var ec) ? ec.GetString() : null,
                        step.TryGetProperty("errorMessage", out var em) ? em.GetString() : null,
                        step.TryGetProperty("promptTokens", out var pt) ? pt.GetInt32() : 0,
                        step.TryGetProperty("completionTokens", out var ct2) ? ct2.GetInt32() : 0));
                }
            }

            return new AiServiceExecutionStatus(
                root.GetProperty("status").GetString() ?? string.Empty,
                root.TryGetProperty("currentAgent", out var ca) ? ca.GetString() : null,
                root.TryGetProperty("error", out var err) ? err.GetString() : null,
                steps);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AiService status read failed for execution {ExecutionId}.", executionId);
            return null;
        }
    }
}
