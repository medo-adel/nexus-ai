using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Services;
using Nexus.Infrastructure.AiService;
using Nexus.Infrastructure.Approvals;
using Nexus.Infrastructure.Cache;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Messaging;
using Nexus.Infrastructure.Monitoring;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Persistence.Seed;
using Nexus.Infrastructure.Retention;
using Nexus.Infrastructure.Storage;
using StackExchange.Redis;

namespace Nexus.Infrastructure;

/// <summary>Registers all Infrastructure services (DbContext, repositories, token services, stores).</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddNexusInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddHttpContextAccessor();

        // ---- DbContext ----
        // Test seam: NEXUS_TEST_USE_INMEMORY_DB=true switches to the EF Core
        // in-memory provider so tests run without Docker/SQL Server.
        var useInMemory = string.Equals(
            configuration["NEXUS_TEST_USE_INMEMORY_DB"], "true", StringComparison.OrdinalIgnoreCase);
        var testDbName = configuration["NEXUS_TEST_DB_NAME"] ?? "NexusTestDb";
        services.AddDbContext<NexusDbContext>((sp, options) =>
        {
            if (useInMemory)
            {
                options.UseInMemoryDatabase(testDbName);
                return;
            }

            var connectionString = configuration.GetConnectionString("NexusDb")
                ?? configuration["NEXUS_SQLSERVER_CONNECTION"]
                ?? "Server=localhost,1433;Database=NexusDb;Trusted_Connection=True;TrustServerCertificate=True";
            options.UseSqlServer(connectionString);
        });

        services.AddScoped<ICurrentTenant, HttpContextCurrentTenant>();
        services.AddScoped(typeof(IRepository<>), typeof(EfRepository<>));
        services.AddScoped<IOrgAccessService, OrgAccessService>();
        services.AddScoped<IAgentConfigSnapshotBuilder, AgentConfigSnapshotBuilder>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IRefreshTokenService, RefreshTokenService>();
        services.AddScoped<IPasswordHasherService, PasswordHasherService>();
        services.AddScoped<IAuditLogWriter, AuditLogWriter>();

        // ---- Phase 4: agent engine ----
        services.AddScoped<IAgentSeeder, AgentSeeder>();
        services.AddScoped<IExecutionCommandPublisher, OutboxPublisher>();
        services.AddScoped<IAiServiceClient, AiServiceClient>();
        services.AddScoped<ExecutionEventApplier>();
        services.AddScoped<DocumentEventApplier>();
        services.AddHttpClient("AiService", client =>
        {
            // Phase 6 fix (see docs/handover/phase6.md): the DI registration
            // previously read ONLY configuration["Nexus:AiServiceUrl"]
            // (appsettings, http://localhost:8000). Docker sets the flat env
            // var NEXUS_AI_SERVICE_URL, which .NET does NOT map to the
            // Nexus:AiServiceUrl section (that needs Nexus__AiServiceUrl),
            // so in Docker the env var was ignored AND localhost:8000 inside
            // the api container points at the api container itself, not the
            // ai-service container. Read the flat env var first (the
            // compose file sets it to http://ai-service:8000 for the api
            // service), then the section, then the local default.
            var aiServiceUrl = Environment.GetEnvironmentVariable("NEXUS_AI_SERVICE_URL")
                ?? configuration["Nexus:AiServiceUrl"]
                ?? "http://localhost:8000";
            client.BaseAddress = new Uri(aiServiceUrl);
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        // ---- JWT options ----
        // Secret from NEXUS_JWT_SECRET only (never appsettings.json).
        // Development convenience: when no secret is set locally, generate an
        // ephemeral one and say so loudly. Non-Development without a secret
        // fails at JwtTokenService construction (never silently insecure).
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.PostConfigure<JwtOptions>(options =>
        {
            var secret = configuration["NEXUS_JWT_SECRET"];
            if (!string.IsNullOrWhiteSpace(secret))
            {
                options.Secret = secret;
            }
            else if (environment.IsDevelopment())
            {
                options.Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
            }
        });

        // ---- Redis (rate limiting + idempotency), with labelled in-memory fallback ----
        services.AddSingleton<RedisConnectionProvider>();
        services.AddSingleton<IRateLimitStore>(sp =>
        {
            var provider = sp.GetRequiredService<RedisConnectionProvider>();
            return provider.IsAvailable
                ? new RedisRateLimitStore(provider.Multiplexer!)
                : new InMemoryRateLimitStore();
        });
        services.AddSingleton<IIdempotencyStore>(sp =>
        {
            var provider = sp.GetRequiredService<RedisConnectionProvider>();
            return provider.IsAvailable
                ? new RedisIdempotencyStore(provider.Multiplexer!)
                : new InMemoryIdempotencyStore();
        });

        // ---- Phase 8: retention purge options ----
        // Bound from Nexus:Retention; flat env vars win (same convention as
        // NEXUS_AI_SERVICE_URL): NEXUS_RETENTION_ENABLED,
        // NEXUS_RETENTION_DRY_RUN, NEXUS_RETENTION_INTERVAL_HOURS.
        // Disabled + dry-run by default: a hard-delete job must be opted
        // into deliberately, never by accident after an upgrade.
        services.Configure<RetentionOptions>(configuration.GetSection(RetentionOptions.SectionName));
        services.PostConfigure<RetentionOptions>(options =>
        {
            if (bool.TryParse(Environment.GetEnvironmentVariable("NEXUS_RETENTION_ENABLED"), out var enabled))
            {
                options.Enabled = enabled;
            }

            if (bool.TryParse(Environment.GetEnvironmentVariable("NEXUS_RETENTION_DRY_RUN"), out var dryRun))
            {
                options.DryRun = dryRun;
            }

            if (int.TryParse(Environment.GetEnvironmentVariable("NEXUS_RETENTION_INTERVAL_HOURS"), out var hours) && hours >= 1)
            {
                options.IntervalHours = hours;
            }
        });

        // ---- Phase 5: knowledge / memory ----
        services.AddScoped<IKnowledgeFileStorage, LocalFileStorage>();
        services.AddSingleton<IEventDedupStore>(sp =>
        {
            var provider = sp.GetRequiredService<RedisConnectionProvider>();
            return provider.IsAvailable
                ? new RedisEventDedupStore(provider.Multiplexer!)
                : new InMemoryEventDedupStore();
        });

        return services;
    }

    /// <summary>Seeds the permission catalog. Call once at startup (after the DB is reachable).</summary>
    public static async Task SeedPermissionsAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        await PermissionSeed.SeedAsync(context, ct);
    }

    /// <summary>Seeds the global tool catalog (Phase 4). Call once at startup, after SeedPermissionsAsync.</summary>
    public static async Task SeedToolsAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        await ToolSeed.SeedAsync(context, ct);
    }
}

/// <summary>
/// Lazily connects to Redis once. When Redis is unreachable the provider
/// reports unavailable and the in-memory stores are used instead — the
/// fallback is logged loudly at startup so nobody mistakes it for Redis.
/// </summary>
public sealed class RedisConnectionProvider
{
    private readonly ILogger<RedisConnectionProvider> _logger;

    public RedisConnectionProvider(IConfiguration configuration, ILogger<RedisConnectionProvider> logger)
    {
        _logger = logger;
        var connection = configuration["NEXUS_REDIS_CONNECTION"] ?? "localhost:6379";
        try
        {
            var options = ConfigurationOptions.Parse(connection);
            options.ConnectTimeout = 2000;
            options.AbortOnConnectFail = true;
            var multiplexer = ConnectionMultiplexer.Connect(options);
            Multiplexer = multiplexer.IsConnected ? multiplexer : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Redis unavailable at '{Connection}' — using IN-MEMORY rate-limit/idempotency stores. " +
                "This is a single-instance fallback only; limits and idempotency do not hold across restarts or instances.",
                connection);
            Multiplexer = null;
        }

        if (Multiplexer is null)
        {
            _logger.LogWarning(
                "Rate limiting and idempotency are running on IN-MEMORY stores (Redis unavailable). " +
                "Start Redis (docker compose up) for the distributed behaviour.");
        }
    }

    public IConnectionMultiplexer? Multiplexer { get; }

    public bool IsAvailable => Multiplexer is { IsConnected: true };
}
