using System.Collections.Concurrent;
using Argus.Configuration;
using Argus.Models;
using Argus.Utilities;
using Microsoft.Extensions.Options;

namespace Argus.Services.Noc;

/// <summary>
/// Cache for suppressing duplicate alert processing based on fingerprint, status, and time window.
/// Prevents processing the same alert multiple times within a configured suppression window.
/// Suppression is checked BEFORE enqueueing to NOC queue.
/// </summary>
public interface ISuppressionCache
{
    /// <summary>
    /// Check if an alert was recently processed (within suppression window)
    /// </summary>
    /// <param name="alert">Alert to check</param>
    /// <returns>True if alert was recently processed (should be suppressed)</returns>
    bool WasRecentlyProcessed(AlertDto alert);

    /// <summary>
    /// Mark an alert as processed with its suppression window
    /// </summary>
    /// <param name="alert">Alert that was processed</param>
    void MarkAsProcessed(AlertDto alert);

    /// <summary>
    /// Clean up old entries that are outside their suppression windows
    /// </summary>
    void Cleanup();
}

public class SuppressionCache : ISuppressionCache
{
    private readonly ILogger<SuppressionCache> _logger;
    private readonly DefaultNocConfiguration _config;
    private readonly ConcurrentDictionary<string, SuppressionEntry> _entries = new();

    public SuppressionCache(
        ILogger<SuppressionCache> logger,
        IOptions<DefaultNocConfiguration> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    /// <inheritdoc />
    public bool WasRecentlyProcessed(AlertDto alert)
    {
        // Build cache key: fingerprint:status (separate CREATE and CANCEL)
        var cacheKey = GetCacheKey(alert);

        // Check if suppression window is 0 (empty string means no suppression)
        var windowSeconds = GetSuppressionWindow(alert);
        if (windowSeconds == 0)
        {
            return false; // No suppression requested
        }

        if (!_entries.TryGetValue(cacheKey, out var entry))
        {
            return false; // Never processed, don't suppress
        }

        var age = DateTime.UtcNow - entry.ProcessedAt;
        var wasRecentlyProcessed = age.TotalSeconds < entry.WindowSeconds;

        if (wasRecentlyProcessed)
        {
            _logger.LogDebug(
                "Alert {Name} ({Status}) was recently processed. Last processed {Age:F1}s ago, window={Window}s. Fingerprint={Fingerprint}",
                alert.Name, alert.Status, age.TotalSeconds, entry.WindowSeconds, alert.Fingerprint);
        }

        return wasRecentlyProcessed;
    }

    /// <inheritdoc />
    public void MarkAsProcessed(AlertDto alert)
    {
        // Build cache key: fingerprint:status (separate CREATE and CANCEL)
        var cacheKey = GetCacheKey(alert);
        var windowSeconds = GetSuppressionWindow(alert);

        // Only track if suppression is enabled (windowSeconds > 0)
        if (windowSeconds > 0)
        {
            _entries[cacheKey] = new SuppressionEntry
            {
                ProcessedAt = DateTime.UtcNow,
                WindowSeconds = windowSeconds
            };

            _logger.LogDebug(
                "Marked alert {Name} ({Status}) as processed with {Window}s suppression window. Fingerprint={Fingerprint}",
                alert.Name, alert.Status, windowSeconds, alert.Fingerprint);
        }
        else
        {
            _logger.LogDebug(
                "Alert {Name} ({Status}) processed with no suppression (suppress_window is empty). Fingerprint={Fingerprint}",
                alert.Name, alert.Status, alert.Fingerprint);
        }
    }

    /// <inheritdoc />
    public void Cleanup()
    {
        var now = DateTime.UtcNow;
        var removed = 0;

        foreach (var kvp in _entries)
        {
            var age = (now - kvp.Value.ProcessedAt).TotalSeconds;
            if (age > kvp.Value.WindowSeconds)
            {
                _entries.TryRemove(kvp.Key, out _);
                removed++;
            }
        }

        if (removed > 0)
        {
            _logger.LogDebug(
                "Suppression cache cleanup: removed {Removed} expired entries, {Remaining} remaining",
                removed, _entries.Count);
        }
    }

    /// <summary>
    /// Build cache key from alert fingerprint and status.
    /// Format: "fingerprint:status" (e.g., "prometheus:CREATE", "prometheus:CANCEL")
    /// This allows CREATE and CANCEL alerts to be suppressed independently.
    /// </summary>
    private static string GetCacheKey(AlertDto alert)
    {
        return $"{alert.Fingerprint}:{alert.Status}";
    }

    /// <summary>
    /// Get suppression window for an alert based on SuppressWindow property, annotations, or default.
    /// Returns 0 for empty string (no suppression), or DefaultNoc based on status for missing/invalid.
    /// </summary>
    private int GetSuppressionWindow(AlertDto alert)
    {
        // 1. Try to get from SuppressWindow property (preferred - set by K8sLayer, Watchdog, or API)
        if (alert.SuppressWindow.HasValue)
        {
            var seconds = (int)alert.SuppressWindow.Value.TotalSeconds;
            _logger.LogDebug(
                "Using SuppressWindow property for {Name} ({Status}): {Seconds}s",
                alert.Name, alert.Status, seconds);
            return seconds;
        }

        // 2. Try to get from annotations (supports formats like "120s", "4m", "8h", "3d")
        if (alert.Annotations.TryGetValue("suppress_window", out var windowStr))
        {
            // Empty string means no suppression (explicit opt-out)
            if (string.IsNullOrWhiteSpace(windowStr))
            {
                _logger.LogDebug(
                    "No suppression for {Name} ({Status}): suppress_window is empty",
                    alert.Name, alert.Status);
                return 0;
            }

            // Try to parse the value
            if (TimeSpanParser.TryParseToSeconds(windowStr, out var seconds))
            {
                _logger.LogDebug(
                    "Using suppress_window from annotation for {Name} ({Status}): {Window} ({Seconds}s)",
                    alert.Name, alert.Status, windowStr, seconds);
                return seconds;
            }
            else
            {
                // Invalid format - fall through to default
                _logger.LogWarning(
                    "Invalid suppress_window annotation for {Name} ({Status}): '{Window}'. Using DefaultNoc",
                    alert.Name, alert.Status, windowStr);
            }
        }

        // 3. Use DefaultNoc for all other cases (invalid/missing suppress_window)
        // Use status-aware defaults: CREATE vs CANCEL
        var defaultConfig = alert.Status == AlertStatus.CREATE
            ? _config.CreateNocBehavior
            : _config.CancelNocBehavior;

        var defaultSeconds = TimeSpanParser.ParseToSeconds(defaultConfig.SuppressWindow);
        _logger.LogDebug(
            "Using DefaultNoc suppression window for {Name} ({Status}): {Window} ({Seconds}s)",
            alert.Name, alert.Status, defaultConfig.SuppressWindow, defaultSeconds);
        return defaultSeconds;
    }
}

/// <summary>
/// Entry in the suppression cache
/// </summary>
internal class SuppressionEntry
{
    public DateTime ProcessedAt { get; set; }
    public int WindowSeconds { get; set; }
}

