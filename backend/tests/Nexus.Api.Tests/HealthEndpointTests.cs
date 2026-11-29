using Nexus.Api.Health;
using Nexus.Api.Middleware;
using Xunit;

namespace Nexus.Api.Tests;

/// <summary>
/// Real tests of the pure health / error-envelope / correlation-ID logic.
/// They need NO live server, NO Docker, NO SQL Server, NO Ollama — they test
/// the same builder functions the /health, /ready and exception middleware
/// use, so a passing suite proves the response shapes, not a live stack.
/// </summary>
public sealed class HealthEndpointTests
{
    // --- /health (liveness) shape ---

    [Fact]
    public void Liveness_HasExpectedShape()
    {
        var correlationId = Guid.NewGuid().ToString();
        var report = HealthReportBuilder.BuildLiveness(correlationId);

        Assert.Equal("healthy", report.Status);
        Assert.Equal("nexus-api", report.Service);
        Assert.Equal("0.1.0", report.Version);
        Assert.Equal(correlationId, report.CorrelationId);
        Assert.True(DateTimeOffset.TryParse(report.Timestamp, out _));
    }

    [Fact]
    public void Liveness_EchoesSuppliedCorrelationId()
    {
        var correlationId = Guid.NewGuid().ToString();
        Assert.Equal(correlationId, HealthReportBuilder.BuildLiveness(correlationId).CorrelationId);
    }

    // --- /ready (readiness) overall-status rule ---

    [Fact]
    public void Readiness_AllHealthy_IsHealthy_And200()
    {
        var checks = new[]
        {
            new DependencyCheckResult("sqlserver", "healthy", 3, "ok"),
            new DependencyCheckResult("redis", "healthy", 1, "ok"),
            new DependencyCheckResult("rabbitmq", "healthy", 2, "ok"),
            new DependencyCheckResult("qdrant", "healthy", 5, "ok"),
            new DependencyCheckResult("ollama", "healthy", 4, "ok"),
            new DependencyCheckResult("ai-service", "healthy", 6, "ok"),
        };

        var report = HealthReportBuilder.BuildReadiness(checks, Guid.NewGuid().ToString());

        Assert.Equal("healthy", report.Status);
        Assert.Equal(200, HealthReportBuilder.StatusCodeFor(report.Status));
        Assert.Equal(6, report.Checks.Count);
        Assert.All(report.Checks, c => Assert.Equal("healthy", c.Status));
    }

    [Fact]
    public void Readiness_AnyUnhealthy_IsUnhealthy_And503()
    {
        var checks = new[]
        {
            new DependencyCheckResult("sqlserver", "healthy", 3, "ok"),
            new DependencyCheckResult("redis", "unhealthy", 2000, "TCP connect failed."),
            new DependencyCheckResult("qdrant", "healthy", 5, "ok"),
        };

        var report = HealthReportBuilder.BuildReadiness(checks, Guid.NewGuid().ToString());

        Assert.Equal("unhealthy", report.Status);
        Assert.Equal(503, HealthReportBuilder.StatusCodeFor(report.Status));
    }

    [Fact]
    public void Readiness_UnknownOnly_IsDegraded_And200()
    {
        var checks = new[]
        {
            new DependencyCheckResult("sqlserver", "healthy", 3, "ok"),
            new DependencyCheckResult("ollama", "unknown", 0, "No URL configured."),
        };

        var report = HealthReportBuilder.BuildReadiness(checks, Guid.NewGuid().ToString());

        Assert.Equal("degraded", report.Status);
        Assert.Equal(200, HealthReportBuilder.StatusCodeFor(report.Status));
    }

    [Fact]
    public void Readiness_NeverHardcodesHealthy_WhenACheckIsUnhealthy()
    {
        var checks = new[]
        {
            new DependencyCheckResult("ai-service", "unhealthy", 2000, "GET failed."),
        };
        Assert.NotEqual("healthy", HealthReportBuilder.OverallStatus(checks));
    }

    // --- Dependency address parsing (used by the real /ready probes) ---

    [Fact]
    public void ParseSqlServer_ExtractsHostAndPort()
    {
        var (host, port) = DependencyProbes.ParseSqlServerHostPort("Server=localhost,1433;Database=NexusDb;");
        Assert.Equal("localhost", host);
        Assert.Equal(1433, port);
    }

    [Fact]
    public void ParseSqlServer_DefaultsToLocalhost1433_WhenEmpty()
    {
        var (host, port) = DependencyProbes.ParseSqlServerHostPort(null);
        Assert.Equal("localhost", host);
        Assert.Equal(1433, port);
    }

    [Fact]
    public void ParseRedis_ExtractsHostAndPort()
    {
        var (host, port) = DependencyProbes.ParseRedisHostPort("localhost:6379");
        Assert.Equal("localhost", host);
        Assert.Equal(6379, port);
    }

    [Fact]
    public void ParseRabbitMq_DefaultsToPort5672()
    {
        var (host, port) = DependencyProbes.ParseRabbitMqHostPort("localhost");
        Assert.Equal("localhost", host);
        Assert.Equal(5672, port);
    }

    // --- Error envelope shape (docs/api/01-rest-api-contracts.md §3.5) ---

    [Fact]
    public void ErrorEnvelope_HasExpectedShape_AndLeaksNoDetails()
    {
        var envelope = ErrorEnvelopeBuilder.Build(
            code: "internal_error",
            message: "An unexpected error occurred.",
            traceId: "trace-123");

        Assert.Equal("internal_error", envelope.Error.Code);
        Assert.Equal("An unexpected error occurred.", envelope.Error.Message);
        Assert.Equal("trace-123", envelope.Error.TraceId);
        Assert.Null(envelope.Error.Details);
        Assert.True(DateTimeOffset.TryParse(envelope.Error.Timestamp, out _));
        // The generic message must not contain exception internals.
        Assert.DoesNotContain("Exception", envelope.Error.Message);
        Assert.DoesNotContain("stack", envelope.Error.Message, StringComparison.OrdinalIgnoreCase);
    }

    // --- Correlation ID rule ---

    [Fact]
    public void CorrelationId_KeepsSuppliedValidUuid()
    {
        var supplied = Guid.NewGuid().ToString();
        Assert.Equal(supplied, CorrelationIdMiddleware.ResolveCorrelationId(supplied));
    }

    [Fact]
    public void CorrelationId_GeneratesUuid_WhenAbsentOrInvalid()
    {
        Assert.True(Guid.TryParse(CorrelationIdMiddleware.ResolveCorrelationId(null), out _));
        Assert.True(Guid.TryParse(CorrelationIdMiddleware.ResolveCorrelationId(""), out _));
        Assert.True(Guid.TryParse(CorrelationIdMiddleware.ResolveCorrelationId("not-a-uuid"), out _));
    }
}
