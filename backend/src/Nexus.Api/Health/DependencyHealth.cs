using System.Diagnostics;
using System.Net.Sockets;

namespace Nexus.Api.Health;

/// <summary>One dependency probe result. Status is one of "healthy" | "unhealthy" | "unknown".</summary>
public sealed record DependencyCheckResult(
    string Name,
    string Status,
    long LatencyMs,
    string Details);

/// <summary>Liveness response body: {"status":"healthy","service":"nexus-api","version":"0.1.0","timestamp":"...","correlationId":"..."}</summary>
public sealed record LivenessReport(
    string Status,
    string Service,
    string Version,
    string Timestamp,
    string CorrelationId);

/// <summary>Readiness response body: overall status plus one entry per dependency.</summary>
public sealed record ReadinessReport(
    string Status,
    string Service,
    string Version,
    string Timestamp,
    string CorrelationId,
    IReadOnlyList<DependencyCheckResult> Checks);

/// <summary>
/// Pure report builders (unit-testable without any live dependency) plus
/// the real probes used by /ready. A dependency is NEVER reported healthy
/// without actually being probed — see DependencyProbes below.
/// </summary>
public static class HealthReportBuilder
{
    public const string ServiceName = "nexus-api";
    public const string ServiceVersion = "0.1.0";

    public static LivenessReport BuildLiveness(string correlationId, DateTimeOffset? timestamp = null)
    {
        return new LivenessReport(
            Status: "healthy",
            Service: ServiceName,
            Version: ServiceVersion,
            Timestamp: (timestamp ?? DateTimeOffset.UtcNow).ToString("o"),
            CorrelationId: correlationId);
    }

    /// <summary>
    /// Overall-status rule (documented, consistent — see HealthEndpoints.cs):
    /// healthy only if ALL checks are healthy; unhealthy if ANY check is
    /// unhealthy; otherwise degraded (some check is unknown, none unhealthy).
    /// HTTP mapping: healthy/degraded -&gt; 200, unhealthy -&gt; 503.
    /// </summary>
    public static string OverallStatus(IReadOnlyList<DependencyCheckResult> checks)
    {
        if (checks.Count == 0)
        {
            return "unknown";
        }

        if (checks.All(c => c.Status == "healthy"))
        {
            return "healthy";
        }

        if (checks.Any(c => c.Status == "unhealthy"))
        {
            return "unhealthy";
        }

        return "degraded";
    }

    /// <summary>HTTP status for /ready: 503 only when overall status is unhealthy, else 200.</summary>
    public static int StatusCodeFor(string overallStatus)
    {
        return overallStatus == "unhealthy" ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK;
    }

    public static ReadinessReport BuildReadiness(
        IReadOnlyList<DependencyCheckResult> checks,
        string correlationId,
        DateTimeOffset? timestamp = null)
    {
        return new ReadinessReport(
            Status: OverallStatus(checks),
            Service: ServiceName,
            Version: ServiceVersion,
            Timestamp: (timestamp ?? DateTimeOffset.UtcNow).ToString("o"),
            CorrelationId: correlationId,
            Checks: checks);
    }
}

/// <summary>
/// Real probes for /ready. Each probe has a short 2-second timeout and
/// reports "unhealthy" (with a short, non-sensitive reason) on any failure
/// and "unknown" only when the target cannot even be addressed (e.g. no
/// URL / connection string configured at all).
/// </summary>
public static class DependencyProbes
{
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    public static async Task<DependencyCheckResult> TcpProbeAsync(
        string name, string host, int port, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var timeout = new CancellationTokenSource(ProbeTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, linked.Token);
            stopwatch.Stop();
            return new DependencyCheckResult(name, "healthy", stopwatch.ElapsedMilliseconds,
                $"TCP connect to {host}:{port} succeeded.");
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return new DependencyCheckResult(name, "unhealthy", stopwatch.ElapsedMilliseconds,
                $"TCP connect to {host}:{port} timed out after 2s.");
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new DependencyCheckResult(name, "unhealthy", stopwatch.ElapsedMilliseconds,
                $"TCP connect to {host}:{port} failed: {ex.GetType().Name}.");
        }
    }

    public static async Task<DependencyCheckResult> HttpProbeAsync(
        string name, string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return new DependencyCheckResult(name, "unknown", 0, "No URL configured.");
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = new HttpClient { Timeout = ProbeTimeout };
            using var response = await client.GetAsync(url, cancellationToken);
            stopwatch.Stop();
            return response.IsSuccessStatusCode
                ? new DependencyCheckResult(name, "healthy", stopwatch.ElapsedMilliseconds,
                    $"GET {url} returned {(int)response.StatusCode}.")
                : new DependencyCheckResult(name, "unhealthy", stopwatch.ElapsedMilliseconds,
                    $"GET {url} returned {(int)response.StatusCode}.");
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return new DependencyCheckResult(name, "unhealthy", stopwatch.ElapsedMilliseconds,
                $"GET {url} timed out after 2s.");
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new DependencyCheckResult(name, "unhealthy", stopwatch.ElapsedMilliseconds,
                $"GET {url} failed: {ex.GetType().Name}.");
        }
    }

    /// <summary>Parses a SQL Server connection string for host/port. Default port 1433.</summary>
    public static (string Host, int Port) ParseSqlServerHostPort(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return ("localhost", 1433);
        }

        string? server = null;
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2)
            {
                continue;
            }

            var key = kv[0].Trim().ToLowerInvariant();
            if (key is "server" or "data source" or "address" or "addr" or "network address")
            {
                server = kv[1].Trim();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(server))
        {
            return ("localhost", 1433);
        }

        // Forms: host, host,port, host\instance, host\instance,port
        var hostPart = server.Split(',')[0].Trim();
        var host = hostPart.Split('\\')[0].Trim();
        var port = 1433;
        var commaParts = server.Split(',');
        if (commaParts.Length > 1 && int.TryParse(commaParts[1].Trim(), out var parsedPort))
        {
            port = parsedPort;
        }

        return (string.IsNullOrWhiteSpace(host) ? "localhost" : host, port);
    }

    /// <summary>Parses a Redis connection string "host:port" (default port 6379).</summary>
    public static (string Host, int Port) ParseRedisHostPort(string? connection)
    {
        if (string.IsNullOrWhiteSpace(connection))
        {
            return ("localhost", 6379);
        }

        var first = connection.Split(',')[0].Trim();
        var parts = first.Split(':');
        var host = parts[0].Trim();
        var port = 6379;
        if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out var parsedPort))
        {
            port = parsedPort;
        }

        return (string.IsNullOrWhiteSpace(host) ? "localhost" : host, port);
    }

    /// <summary>Parses a RabbitMQ host value ("host" or "host:port", default port 5672).</summary>
    public static (string Host, int Port) ParseRabbitMqHostPort(string? hostValue)
    {
        if (string.IsNullOrWhiteSpace(hostValue))
        {
            return ("localhost", 5672);
        }

        var parts = hostValue.Trim().Split(':');
        var port = 5672;
        if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out var parsedPort))
        {
            port = parsedPort;
        }

        return (parts[0].Trim(), port);
    }
}
