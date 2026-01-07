using System.Text.Json;
using Argus.Configuration;
using Argus.Services.LeaderElection;
using Argus.Services.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Argus.Services.CentralTimer;

/// <summary>
/// Heartbeat File Service - writes heartbeat status file via CentralTimer callback.
/// Simplified approach: if the callback runs, the timer is alive.
/// No freshness check needed - the act of writing IS the proof of health.
/// Only the leader writes to the destination path.
/// </summary>
public interface IHeartbeatFileService
{
    /// <summary>
    /// Count of heartbeat files written.
    /// </summary>
    long WriteCount { get; }

    /// <summary>
    /// Start the service by registering the callback with CentralTimer.
    /// </summary>
    void Start();
}

/// <summary>
/// Heartbeat File Service implementation.
/// Registers a callback with CentralTimer to write heartbeat files.
/// </summary>
public class HeartbeatFileService : IHeartbeatFileService
{
    private readonly ILogger<HeartbeatFileService> _logger;
    private readonly ICentralTimerService _centralTimer;
    private readonly ILeaderElectionService _leaderElection;
    private readonly IArgusMetrics _metrics;
    private readonly ExternalMonitorConfiguration _config;

    private long _writeCount;

    public long WriteCount => Interlocked.Read(ref _writeCount);

    public HeartbeatFileService(
        ILogger<HeartbeatFileService> logger,
        ICentralTimerService centralTimer,
        ILeaderElectionService leaderElection,
        IArgusMetrics metrics,
        IOptions<ArgusConfiguration> config)
    {
        _logger = logger;
        _centralTimer = centralTimer;
        _leaderElection = leaderElection;
        _metrics = metrics;
        _config = config.Value.CentralTimer.ExternalMonitor;

        _logger.LogInformation(
            "HeartbeatFileService initialized. DestinationPath={DestinationPath}",
            _config.DestinationPath);
    }

    public void Start()
    {
        // Register callback with central timer (every 30s = 6 ticks at 5s per tick)
        var intervalTicks = _config.HeartbeatIntervalSeconds / _centralTimer.TickIntervalSeconds;
        if (intervalTicks < 1) intervalTicks = 1;

        var callback = new CentralTimerCallback(
            Name: "HeartbeatFile",
            IntervalTicks: intervalTicks,
            Callback: OnHeartbeatTickAsync,
            IsGracePeriodAware: false); // Always write heartbeat, even during grace period

        _centralTimer.RegisterCallback(callback);

        _logger.LogInformation(
            "HeartbeatFileService registered with CentralTimer. IntervalTicks={IntervalTicks} ({IntervalSeconds}s)",
            intervalTicks, _config.HeartbeatIntervalSeconds);
    }

    /// <summary>
    /// CentralTimer callback for heartbeat file writing.
    /// correlationId received from CentralTimer (single source of truth for tick correlation).
    /// </summary>
    private async Task OnHeartbeatTickAsync(long tick, string correlationId, CancellationToken stoppingToken)
    {
        // Only leader writes heartbeat file
        if (!_leaderElection.IsLeader)
        {
            _logger.LogTrace("Skipping heartbeat file write - not leader");
            return;
        }

        var writeCount = Interlocked.Increment(ref _writeCount);
        var timestamp = DateTime.UtcNow;

        // Update metrics - heartbeat age is always 0 since we just wrote it
        _metrics.SetExternalMonitorStatus(true);
        _metrics.SetExternalMonitorHeartbeatAge(0);

        await WriteHeartbeatFileAsync(timestamp, tick, correlationId, stoppingToken);

        _logger.LogDebug(
            "Heartbeat file written #{WriteCount}: Tick={Tick}, CorrelationId={CorrelationId}",
            writeCount, tick, correlationId);
    }

    private async Task WriteHeartbeatFileAsync(
        DateTime timestamp,
        long tickCount,
        string correlationId,
        CancellationToken stoppingToken)
    {
        var content = new
        {
            status = "OK",
            timestamp = timestamp.ToString("O"),
            tickCount,
            correlationId,
            gracePeriodActive = _centralTimer.IsGracePeriodActive,
            podIdentity = _leaderElection.PodIdentity
        };

        var json = JsonSerializer.Serialize(content, new JsonSerializerOptions { WriteIndented = true });

        try
        {
            // Ensure directory exists
            var directory = Path.GetDirectoryName(_config.DestinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Atomic write: temp file + rename
            var tempPath = _config.DestinationPath + ".tmp";
            await File.WriteAllTextAsync(tempPath, json, stoppingToken);
            File.Move(tempPath, _config.DestinationPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to write heartbeat file to {Path}. CorrelationId={CorrelationId}",
                _config.DestinationPath, correlationId);
        }
    }
}

