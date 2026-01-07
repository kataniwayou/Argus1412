using Argus.Configuration;
using Argus.Models;
using Argus.Services.Metrics;
using Argus.Utilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Argus.Services.AlertsVector;

/// <summary>
/// Service to manage the real-time alerts vector.
/// The vector is ordered by priority (lowest value = highest priority).
/// Each priority level can contain multiple alerts.
/// All alert sources (K8s layer, Prometheus, Watchdog) update this vector asynchronously.
///
/// In-memory storage only - no persistence across restarts.
/// </summary>
public interface IAlertsVectorService
{
    /// <summary>
    /// Update or add an alert to the vector
    /// </summary>
    void UpdateAlert(AlertDto alert);

    /// <summary>
    /// Remove an alert from the vector by fingerprint
    /// </summary>
    /// <returns>True if alert was removed, false if not found</returns>
    bool RemoveAlert(string fingerprint);

    /// <summary>
    /// Get a snapshot of the current alerts vector ordered by priority
    /// </summary>
    List<AlertDto> GetSnapshot();

    /// <summary>
    /// Get count of active (CREATE status) alerts
    /// </summary>
    int GetActiveAlertCount();

    /// <summary>
    /// Remove stale CREATE alerts that have exceeded the TTL.
    /// Returns the number of alerts removed.
    /// </summary>
    int CleanupExpiredAlerts();

    /// <summary>
    /// Clear all alerts (for testing)
    /// </summary>
    void Clear();
}

public class AlertsVectorService : IAlertsVectorService
{
    private readonly ILogger<AlertsVectorService> _logger;
    private readonly IArgusMetrics _metrics;
    private readonly AlertsVectorConfiguration _config;
    private readonly TimeSpan _alertTtl;

    // In-memory storage
    private readonly Dictionary<string, AlertDto> _alerts = new();
    private readonly object _lock = new();

    public AlertsVectorService(
        ILogger<AlertsVectorService> logger,
        IArgusMetrics metrics,
        IOptions<AlertsVectorConfiguration> config)
    {
        _logger = logger;
        _metrics = metrics;
        _config = config.Value;
        _alertTtl = TimeSpanParser.ParseToTimeSpan(_config.AlertTtl);

        _logger.LogInformation("AlertsVectorService initialized with TTL={Ttl}", _config.AlertTtl);
    }

    /// <inheritdoc />
    public void UpdateAlert(AlertDto alert)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(alert.Fingerprint))
            {
                _logger.LogWarning("Alert {Name} has no fingerprint, skipping", alert.Name);
                return;
            }

            // Check if this is a new alert or status change for lifecycle metrics
            var isNew = !_alerts.TryGetValue(alert.Fingerprint, out var existingAlert);
            var statusChanged = !isNew && existingAlert!.Status != alert.Status;

            // If CANCEL arrives for an alert not in the vector, ignore it silently
            // This happens when:
            // - Prometheus sends resolved notifications for alerts that fired before this Argus instance started
            // - Alerts were already processed and removed from the vector
            // - Watchdog/K8s sends CANCEL when no CREATE alert exists
            if (isNew && alert.Status == AlertStatus.CANCEL)
            {
                _logger.LogDebug(
                    "Ignoring CANCEL for unknown alert: {Name} (Fingerprint={Fingerprint}, Source={Source}) - alert was not in vector",
                    alert.Name, alert.Fingerprint, alert.Source);
                return;
            }

            // If CANCEL arrives but existing alert is also CANCEL, skip update
            // This prevents unnecessary updates when K8s/Watchdog repeatedly send CANCEL
            if (!isNew && alert.Status == AlertStatus.CANCEL && existingAlert!.Status == AlertStatus.CANCEL)
            {
                // Just update LastSeen timestamp for existing CANCEL
                existingAlert.LastSeen = DateTime.UtcNow;
                _logger.LogDebug(
                    "Skipping CANCEL update for existing CANCEL alert: {Name} (Fingerprint={Fingerprint}, Source={Source})",
                    alert.Name, alert.Fingerprint, alert.Source);
                return;
            }

            // Update LastSeen timestamp
            alert.LastSeen = DateTime.UtcNow;

            // Track lifecycle metrics for new alerts or status changes
            if (isNew || statusChanged)
            {
                switch (alert.Status)
                {
                    case AlertStatus.CREATE:
                        _metrics.IncrementAlertsCreated();
                        break;
                }
            }

            // Update or add the alert
            _alerts[alert.Fingerprint] = alert;

            _logger.LogDebug(
                "Alert vector updated: {Status} {Name} (Priority={Priority}, Fingerprint={Fingerprint}, Source={Source}, IsNew={IsNew}, ExecutionId={ExecutionId})",
                alert.Status, alert.Name, alert.Priority, alert.Fingerprint, alert.Source, isNew, alert.ExecutionId);
        }
    }

    /// <inheritdoc />
    public bool RemoveAlert(string fingerprint)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(fingerprint))
            {
                _logger.LogWarning("Cannot remove alert: fingerprint is empty");
                return false;
            }

            if (_alerts.TryGetValue(fingerprint, out var alert))
            {
                _alerts.Remove(fingerprint);

                // Track resolved metrics (alert removed = resolved)
                _metrics.IncrementAlertsResolved();

                _logger.LogDebug(
                    "Alert removed from vector: {Name} (Priority={Priority}, Fingerprint={Fingerprint}, Source={Source}, ExecutionId={ExecutionId})",
                    alert.Name, alert.Priority, alert.Fingerprint, alert.Source, alert.ExecutionId);
                return true;
            }

            return false;
        }
    }

    /// <inheritdoc />
    public List<AlertDto> GetSnapshot()
    {
        lock (_lock)
        {
            // Return alerts ordered by priority (lowest value first = highest priority)
            // Then by timestamp (oldest first)
            return _alerts.Values
                .OrderBy(a => a.Priority)
                .ThenBy(a => a.Timestamp)
                .ToList();
        }
    }

    /// <inheritdoc />
    public int GetActiveAlertCount()
    {
        lock (_lock)
        {
            return _alerts.Values.Count(a => a.Status == AlertStatus.CREATE);
        }
    }

    /// <inheritdoc />
    public int CleanupExpiredAlerts()
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            var expiredAlerts = _alerts.Values
                .Where(a => a.Status == AlertStatus.CREATE &&
                            (now - a.LastSeen) > _alertTtl)
                .ToList();

            foreach (var alert in expiredAlerts)
            {
                _alerts.Remove(alert.Fingerprint);

                _logger.LogWarning(
                    "Alert expired (TTL): {Name} (Priority={Priority}, Fingerprint={Fingerprint}, Source={Source}, LastSeen={LastSeen}, Age={Age}, ExecutionId={ExecutionId})",
                    alert.Name, alert.Priority, alert.Fingerprint, alert.Source,
                    alert.LastSeen, now - alert.LastSeen, alert.ExecutionId);
            }

            if (expiredAlerts.Count > 0)
            {
                _logger.LogInformation(
                    "TTL cleanup completed: {Count} stale CREATE alert(s) removed",
                    expiredAlerts.Count);
            }

            return expiredAlerts.Count;
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_lock)
        {
            _alerts.Clear();
            _logger.LogDebug("Alerts vector cleared");
        }
    }
}
