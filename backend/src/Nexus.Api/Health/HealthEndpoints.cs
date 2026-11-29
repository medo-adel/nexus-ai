using Nexus.Api.Middleware;

namespace Nexus.Api.Health;

/// <summary>
/// /health (liveness) and /ready (readiness) minimal-API endpoints.
///
/// /health: always 200 while the process is up. It probes NOTHING — it only
/// proves the process can answer HTTP.
///
/// /ready: probes every Phase 2 dependency for real (TCP connect for
/// SQL Server / Redis / RabbitMQ; HTTP GET for Qdrant / Ollama / AI service),
/// each with a 2-second timeout, all probed in parallel. Nothing is
/// hardcoded healthy: a dependency that was not probed is "unknown", never
/// "healthy".
///
/// Overall-status / HTTP rule (consistent with HealthReportBuilder):
///   - healthy  (all checks healthy)              -> 200
///   - degraded (some check unknown, none unhealthy) -> 200
///   - unhealthy (any check unhealthy)             -> 503
/// </summary>
public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this WebApplication app)
    {
        app.MapGet("/health", (HttpContext context) =>
        {
            var correlationId = CorrelationIdMiddleware.GetCorrelationId(context)
                ?? CorrelationIdMiddleware.ResolveCorrelationId(null);
            return Results.Json(HealthReportBuilder.BuildLiveness(correlationId));
        });

        app.MapGet("/ready", async (HttpContext context, IConfiguration configuration) =>
        {
            var correlationId = CorrelationIdMiddleware.GetCorrelationId(context)
                ?? CorrelationIdMiddleware.ResolveCorrelationId(null);

            var checks = await ProbeAllAsync(configuration);
            var report = HealthReportBuilder.BuildReadiness(checks, correlationId);
            return Results.Json(report, statusCode: HealthReportBuilder.StatusCodeFor(report.Status));
        });
    }

    /// <summary>Probes all six dependencies in parallel. Order is stable for readability.</summary>
    public static async Task<IReadOnlyList<DependencyCheckResult>> ProbeAllAsync(IConfiguration configuration)
    {
        // SQL Server: prefer the ASP.NET convention ConnectionStrings__NexusDb
        // (set by Docker Compose); fall back to NEXUS_SQLSERVER_CONNECTION
        // (local non-Docker form). The TCP probe never sends credentials.
        var sqlConnection = configuration.GetConnectionString("NexusDb")
            ?? configuration["NEXUS_SQLSERVER_CONNECTION"];
        var (sqlHost, sqlPort) = DependencyProbes.ParseSqlServerHostPort(sqlConnection);

        var (redisHost, redisPort) = DependencyProbes.ParseRedisHostPort(
            configuration["NEXUS_REDIS_CONNECTION"] ?? "localhost:6379");

        var (rabbitHost, rabbitPort) = DependencyProbes.ParseRabbitMqHostPort(
            configuration["NEXUS_RABBITMQ_HOST"] ?? "localhost");

        var qdrantUrl = (configuration["NEXUS_QDRANT_URL"] ?? "http://localhost:6333").TrimEnd('/');
        var ollamaUrl = (configuration["NEXUS_OLLAMA_URL"] ?? "http://localhost:11434").TrimEnd('/');
        var aiServiceUrl = (configuration["NEXUS_AI_SERVICE_URL"] ?? "http://localhost:8000").TrimEnd('/');

        var tasks = new[]
        {
            DependencyProbes.TcpProbeAsync("sqlserver", sqlHost, sqlPort),
            DependencyProbes.TcpProbeAsync("redis", redisHost, redisPort),
            DependencyProbes.TcpProbeAsync("rabbitmq", rabbitHost, rabbitPort),
            DependencyProbes.HttpProbeAsync("qdrant", $"{qdrantUrl}/healthz"),
            DependencyProbes.HttpProbeAsync("ollama", $"{ollamaUrl}/api/tags"),
            DependencyProbes.HttpProbeAsync("ai-service", $"{aiServiceUrl}/health"),
        };

        return await Task.WhenAll(tasks);
    }
}
