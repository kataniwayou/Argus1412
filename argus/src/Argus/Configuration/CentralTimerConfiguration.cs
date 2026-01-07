namespace Argus.Configuration;

/// <summary>
/// Configuration for the Central Timer Service - the system heartbeat
/// </summary>
public class CentralTimerConfiguration
{
    /// <summary>
    /// Tick interval in seconds. Default: 5 seconds
    /// Each tick updates the heartbeat timestamp and executes registered callbacks.
    /// </summary>
    public int TickIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// External monitor configuration
    /// </summary>
    public ExternalMonitorConfiguration ExternalMonitor { get; set; } = new();
}

/// <summary>
/// Configuration for heartbeat file writing and status filesystem monitoring.
/// </summary>
public class ExternalMonitorConfiguration
{
    /// <summary>
    /// How often to write the heartbeat file (in seconds).
    /// Default: 30 seconds
    /// </summary>
    public int HeartbeatIntervalSeconds { get; set; } = 30;

    /// <summary>
    /// Destination path for the heartbeat status file.
    /// Only the leader writes to this path.
    /// </summary>
    public string DestinationPath { get; set; } = "/var/argus/heartbeat_status.json";

    /// <summary>
    /// StatusFileSystem monitoring configuration.
    /// Checks write accessibility to DestinationPath.
    /// </summary>
    public StatusFileSystemConfiguration StatusFileSystem { get; set; } = new();
}

/// <summary>
/// Configuration for StatusFileSystem monitoring.
/// Checks folder existence and write permissions to the DestinationPath.
/// </summary>
public class StatusFileSystemConfiguration
{
    /// <summary>
    /// How often to check the destination path accessibility.
    /// Default: 30 seconds
    /// </summary>
    public int PollingIntervalSeconds { get; set; } = 30;

    /// <summary>NOC behavior when destination path is inaccessible (AlertStatus.CREATE)</summary>
    public NocBehaviorConfiguration CreateNocBehavior { get; set; } = new()
    {
        SendToNoc = true,
        Payload = "component=status-filesystem,type=infrastructure,severity=critical",
        SuppressWindow = "1m"
    };

    /// <summary>NOC behavior when destination path is accessible (AlertStatus.CANCEL)</summary>
    public NocBehaviorConfiguration CancelNocBehavior { get; set; } = new()
    {
        SendToNoc = true,
        Payload = "component=status-filesystem,type=infrastructure,severity=info",
        SuppressWindow = "5m"
    };
}

