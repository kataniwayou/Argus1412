using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Argus.Services.Noc;

/// <summary>
/// Background service that periodically cleans up old suppression cache entries.
/// Runs every 15 minutes to remove entries that are outside their suppression windows.
/// </summary>
public class SuppressionCacheCleanupService : BackgroundService
{
    private readonly ILogger<SuppressionCacheCleanupService> _logger;
    private readonly ISuppressionCache _suppressionCache;
    private readonly TimeSpan _cleanupInterval = TimeSpan.FromMinutes(15);

    public SuppressionCacheCleanupService(
        ILogger<SuppressionCacheCleanupService> logger,
        ISuppressionCache suppressionCache)
    {
        _logger = logger;
        _suppressionCache = suppressionCache;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Suppression Cache Cleanup Service started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_cleanupInterval, stoppingToken);
                _suppressionCache.Cleanup();
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in suppression cache cleanup service");
            }
        }

        _logger.LogInformation("Suppression Cache Cleanup Service stopped");
    }
}

