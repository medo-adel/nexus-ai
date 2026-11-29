using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nexus.Application.Common.Interfaces;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Retention;

/// <summary>
/// Daily retention-purge background service (docs/database/02-entities.md
/// §4). Disabled by default (<see cref="RetentionOptions.Enabled"/>) and
/// dry-run by default (<see cref="RetentionOptions.DryRun"/>): the first
/// real purge must be a deliberate operator decision, not a surprise
/// after an upgrade. When disabled it logs once per cycle and waits —
/// enabling via configuration takes effect without a restart.
/// </summary>
public sealed class RetentionPurgeService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IOptionsMonitor<RetentionOptions> _options;
    private readonly ILogger<RetentionPurgeService> _logger;

    public RetentionPurgeService(
        IServiceProvider services,
        IOptionsMonitor<RetentionOptions> options,
        ILogger<RetentionPurgeService> logger)
    {
        _services = services;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = _options.CurrentValue;
            try
            {
                if (!options.Enabled)
                {
                    _logger.LogInformation(
                        "Retention purge is disabled (Nexus:Retention:Enabled=false). " +
                        "No rows are deleted. Set Enabled=true and DryRun=false to purge.");
                }
                else
                {
                    using var scope = _services.CreateScope();
                    var context = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                    var aiService = scope.ServiceProvider.GetRequiredService<IAiServiceClient>();
                    await RetentionPurge.RunAsync(
                        context,
                        DateTime.UtcNow,
                        options.DryRun,
                        _logger,
                        (orgId, documentId, version, ct) =>
                            aiService.DeleteVersionPointsAsync(orgId, documentId, version, ct),
                        stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Retention purge run failed — will retry on the next cycle.");
            }

            var interval = TimeSpan.FromHours(Math.Max(1, options.IntervalHours));
            await Task.Delay(interval, stoppingToken);
        }
    }
}
