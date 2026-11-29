using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Nexus.Api.Authorization;
using Nexus.Api.Health;
using Nexus.Api.Hubs;
using Nexus.Api.Middleware;
using Nexus.Api.Services;
using Nexus.Application.Common.Behaviours;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Domain.Authorization;
using Nexus.Infrastructure;
using Nexus.Infrastructure.Approvals;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Messaging;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Retention;
using OpenTelemetry.Trace;
using Serilog;

// Serilog: structured console logging (Phase 2). Configuration is read from
// appsettings.json / appsettings.{Environment}.json; no secrets are logged.
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json", optional: true)
        .AddJsonFile($"appsettings.{Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production"}.json", optional: true)
        .AddEnvironmentVariables()
        .Build())
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .CreateLogger();

try
{
    Log.Information("Starting NEXUS API (Phase 5: Memory / RAG)");

    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog();

    // Port 5000 (locked). ASPNETCORE_URLS wins when set (e.g. by the
    // Dockerfile / Docker Compose); otherwise listen on http://+:5000.
    // Expected container entrypoint: `dotnet Nexus.Api.dll`.
    var urls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
    builder.WebHost.UseUrls(string.IsNullOrWhiteSpace(urls) ? "http://+:5000" : urls);

    // Development-only JWT convenience: when NEXUS_JWT_SECRET is not set
    // locally, generate an ephemeral signing key so `dotnet run` works out
    // of the box. Tokens do NOT survive a restart with this key, and the
    // startup log says so loudly. Non-Development without a secret fails
    // at JwtTokenService construction (never silently insecure).
    if (builder.Environment.IsDevelopment()
        && string.IsNullOrWhiteSpace(builder.Configuration["NEXUS_JWT_SECRET"]))
    {
        var devSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        builder.Configuration.AddInMemoryCollection(new[]
        {
            new KeyValuePair<string, string?>("NEXUS_JWT_SECRET", devSecret),
        });
        Log.Warning("NEXUS_JWT_SECRET is not set — using an EPHEMERAL development-only signing key. " +
            "Tokens will not survive a restart. Set NEXUS_JWT_SECRET in .env for real use.");
    }

    // JSON: camelCase property names, matching the API contracts in docs/.
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });
    builder.Services.AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        });

    // ---- Swagger / OpenAPI (Development only) ----
    // UI at http://localhost:5000/swagger once the API is running.
    // The Authorize button sends the JWT as `Authorization: Bearer <token>`
    // (same scheme as JwtBearer); get a token by registering an org or
    // logging in (runbook: Phase 3) and paste `auth.accessToken`.
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(options =>
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "NEXUS AI API",
            Version = "v1",
            Description = "Autonomous Multi-Agent Business Operating System — REST API.",
        });
        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Description = "JWT Authorization header using the Bearer scheme. Example: \"Bearer {token}\"",
            Name = "Authorization",
            In = ParameterLocation.Header,
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
        });
        // Microsoft.OpenApi 2.x: the requirement dictionary is keyed by
        // OpenApiSecuritySchemeReference (constructed with the scheme id),
        // not by an OpenApiSecurityScheme with a Reference property —
        // OpenApiReference and the Reference property were removed in v2.
        options.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecuritySchemeReference("Bearer"),
                new List<string>()
            },
        });
    });

    // Infrastructure: DbContext, repositories, token services, Redis-or-memory stores.
    builder.Services.AddNexusInfrastructure(builder.Configuration, builder.Environment);

    // MediatR + pipeline behaviours (ADR-001 order: logging -> validation -> handler).
    builder.Services.AddMediatR(cfg =>
    {
        cfg.RegisterServicesFromAssembly(typeof(Result<>).Assembly);
        cfg.AddOpenBehavior(typeof(LoggingBehaviour<,>));
        cfg.AddOpenBehavior(typeof(ValidationBehaviour<,>));
    });
    builder.Services.AddValidatorsFromAssembly(typeof(Result<>).Assembly);

    // Language resolution: Accept-Language -> user preference -> org default -> "ar".
    builder.Services.AddScoped<ILanguageResolver, LanguageResolver>();

    // ---- JWT authentication ----
    var jwtSecret = builder.Configuration["NEXUS_JWT_SECRET"] ?? string.Empty;
    var jwtIssuer = builder.Configuration["Nexus:Jwt:Issuer"] ?? "nexus-ai";
    var jwtAudience = builder.Configuration["Nexus:Jwt:Audience"] ?? "nexus-ai";
    builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = jwtIssuer,
                ValidateAudience = true,
                ValidAudience = jwtAudience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                RoleClaimType = JwtClaimNames.Role,
                NameClaimType = JwtClaimNames.Email,
                ClockSkew = TimeSpan.FromMinutes(2),
            };
            // Return the §3.5 error envelope (not an empty 401/403) on auth failures.
            options.Events = new JwtBearerEvents
            {
                OnChallenge = context =>
                {
                    context.HandleResponse();
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.ContentType = "application/json; charset=utf-8";
                    return context.Response.WriteAsJsonAsync(ErrorEnvelopeBuilder.Build(
                        "unauthorized", "Authentication required.",
                        System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier));
                },
                OnForbidden = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    context.Response.ContentType = "application/json; charset=utf-8";
                    return context.Response.WriteAsJsonAsync(ErrorEnvelopeBuilder.Build(
                        "forbidden", "You do not have permission to perform this action.",
                        System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier));
                },
            };
        });

    // ---- Permission authorization: one policy per permission code (§3.3) ----
    builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
    builder.Services.AddAuthorization(options =>
    {
        foreach (var (code, _, _) in PermissionCatalog.AllPermissions)
        {
            options.AddPolicy(code, policy => policy.Requirements.Add(new PermissionRequirement(code)));
        }
    });

    // OpenTelemetry tracing — console exporter ONLY in Phase 2/3.
    // No OTLP collector / Jaeger / vendor exporter is configured yet.
    builder.Services.AddOpenTelemetry()
        .WithTracing(tracing => tracing
            .AddAspNetCoreInstrumentation()
            .AddConsoleExporter());

    // ---- Phase 4: SignalR hubs + background services ----
    // Single-instance local deployment: NO Redis backplane in Phase 4
    // (messaging contracts §4.2 backplane is deferred — see handover).
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IRealtimeNotifier, RealtimeNotifier>();
    builder.Services.AddHostedService<OutboxRelayService>();
    builder.Services.AddHostedService<ExecutionEventConsumer>();
    builder.Services.AddHostedService<DocumentEventConsumer>(); // Phase 5: document.ingestion.* + knowledge.asked
    builder.Services.AddHostedService<ApprovalExpiryService>();
    builder.Services.AddHostedService<RetentionPurgeService>(); // Phase 8: retention purge (disabled + dry-run by default)

    var app = builder.Build();

    // Swagger UI (Development only): http://localhost:5000/swagger.
    // Registered before the security-headers middleware so the UI's
    // scripts/styles are not blocked by the CSP.
    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    // Order matters: security headers first (so even errors carry them),
    // then correlation ID (so logs + health + errors carry it),
    // then the global exception middleware (so it catches everything below it),
    // then rate limiting, then authentication, tenant check, authorization.
    app.UseMiddleware<SecurityHeadersMiddleware>(); // Phase 8: CSP + hardening headers
    app.UseMiddleware<CorrelationIdMiddleware>();
    app.UseMiddleware<ExceptionMiddleware>();
    app.UseMiddleware<RateLimitMiddleware>();
    app.UseAuthentication();
    app.UseMiddleware<TenantMiddleware>();
    app.UseAuthorization();

    app.MapControllers();

    // SignalR hubs (messaging contracts §5.1).
    app.MapHub<ExecutionHub>("/hubs/executions");
    app.MapHub<ApprovalHub>("/hubs/approvals");
    app.MapHub<NotificationHub>("/hubs/notifications");

    // Liveness + readiness (minimal API). /ready vocabulary already matches
    // ADR-009 §1 (healthy/degraded/unhealthy; healthy->200, degraded->200,
    // unhealthy->503); the Python side is unchanged in Phase 3, so its
    // wording alignment is still open — see docs/handover/phase3.md.
    app.MapHealthEndpoints();

    // Apply any pending EF Core migrations at startup (creates the NexusDb
    // database when it does not exist yet, then applies the Phase 3-6
    // migrations). Previously a bare `dotnet run` failed with SqlException
    // 4060 ("Cannot open database NexusDb") until the operator ran
    // `dotnet ef database update` by hand; the API now does it itself.
    // A failure here (e.g. SQL Server still starting, or insufficient
    // permission to CREATE DATABASE) is logged, not fatal, like seeding
    // below: /ready reports the dependency and the API stays up.
    try
    {
        using var migrateScope = app.Services.CreateScope();
        var db = migrateScope.ServiceProvider.GetRequiredService<NexusDbContext>();
        await db.Database.MigrateAsync();
        Log.Information("Database migrations applied (or already up to date).");
    }
    catch (Exception ex)
    {
        Log.Warning(ex, "Database migration failed — the API is up but org creation will fail until SQL Server is reachable and migrations can apply. Run `dotnet ef database update` by hand for the full error.");
    }

    // Seed the global permission catalog (idempotent). A failure here (e.g.
    // SQL Server still starting) is logged, not fatal: /ready reports the
    // dependency, and the first org creation retries nothing — the operator
    // must have the DB up (see runbook). In practice Compose gates api on
    // healthy sqlserver, so this succeeds on a normal start.
    try
    {
        await DependencyInjection.SeedPermissionsAsync(app.Services);
        Log.Information("Permission catalog seeded (or already present).");
        await DependencyInjection.SeedToolsAsync(app.Services);
        Log.Information("Tool catalog seeded (or already present).");
    }
    catch (Exception ex)
    {
        Log.Warning(ex, "Permission catalog seeding failed — the API is up but org creation will fail until SQL Server is reachable.");
    }

    Log.Information("NEXUS API listening on {Urls}", urls ?? "http://+:5000");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "NEXUS API terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Exposes Program to WebApplicationFactory for API tests (Nexus.Security.Tests).</summary>
public partial class Program
{
}
