using System.Collections.Concurrent;
using Argus.Configuration;
using Argus.Models;
using Argus.Services.AlertsVector;
using Argus.Services.LeaderElection;
using Argus.Services.Metrics;
using Argus.Utilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Argus.Services.Noc;

/// <summary>
/// Service to manage NOC decision queue and process decisions asynchronously.
/// Prevents blocking snapshots when sending HTTP requests to NOC service.
/// Only the leader sends NOC HTTP calls; followers skip them.
/// </summary>
public interface INocQueueService
{
    /// <summary>
    /// Enqueue a NOC decision for processing
    /// </summary>
    void Enqueue(NocDecision decision);

    /// <summary>
    /// Get current queue depth
    /// </summary>
    int GetQueueDepth();
}

public class NocQueueService : BackgroundService, INocQueueService
{
    private readonly ILogger<NocQueueService> _logger;
    private readonly IAlertsVectorService _alertsVector;
    private readonly ILeaderElectionService _leaderElection;
    private readonly IArgusMetrics _metrics;
    private readonly ConcurrentQueue<NocDecision> _queue = new();

    public NocQueueService(
        ILogger<NocQueueService> logger,
        IAlertsVectorService alertsVector,
        ILeaderElectionService leaderElection,
        IArgusMetrics metrics)
    {
        _logger = logger;
        _alertsVector = alertsVector;
        _leaderElection = leaderElection;
        _metrics = metrics;
    }

    /// <inheritdoc />
    public void Enqueue(NocDecision decision)
    {
        _queue.Enqueue(decision);

        // Track NOC decision metric
        _metrics.IncrementNocDecisions(decision.Type);

        _logger.LogDebug(
            "Enqueued NOC decision: Type={Type}, QueueDepth={Depth}. CorrelationId={CorrelationId}",
            decision.Type, _queue.Count, decision.CorrelationId);
    }

    /// <inheritdoc />
    public int GetQueueDepth() => _queue.Count;
    
    /// <summary>
    /// Background worker that processes the queue
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("NOC Queue Service started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Process queue
                if (_queue.TryDequeue(out var decision))
                {
                    await ProcessDecisionAsync(decision, stoppingToken);
                }
                else
                {
                    // No work, wait a bit
                    await Task.Delay(100, stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in NOC queue worker");
                await Task.Delay(1000, stoppingToken); // Wait before retrying
            }
        }

        _logger.LogInformation("NOC Queue Service stopped");
    }
    
    private async Task ProcessDecisionAsync(NocDecision decision, CancellationToken cancellationToken)
    {
        try
        {
            switch (decision.Type)
            {
                case NocDecisionType.HandleCreate:
                    await HandleCreateAlertAsync(decision, cancellationToken);
                    break;
                case NocDecisionType.HandleCancels:
                    await HandleCancelAlertsAsync(decision, cancellationToken);
                    break;
                default:
                    _logger.LogWarning("Unknown NOC decision type: {Type}. CorrelationId={CorrelationId}",
                        decision.Type, decision.CorrelationId);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error processing NOC decision. Type={Type}, CorrelationId={CorrelationId}",
                decision.Type, decision.CorrelationId);
        }
    }

    private async Task HandleCreateAlertAsync(NocDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Alert == null)
        {
            _logger.LogWarning("HandleCreate decision has null Alert. CorrelationId={CorrelationId}",
                decision.CorrelationId);
            return;
        }

        // Re-check alert is still CREATE before handling
        var currentAlert = GetCurrentAlert(decision.Alert.Fingerprint);
        if (currentAlert?.Status != AlertStatus.CREATE)
        {
            _logger.LogDebug(
                "Skipping CREATE alert {Name} - status changed to {Status}. CorrelationId={CorrelationId}",
                decision.Alert.Name, currentAlert?.Status, decision.CorrelationId);
            return;
        }

        // Check if alert should be sent to NOC
        if (!currentAlert.SendToNoc)
        {
            _logger.LogDebug(
                "NOC Decision: Skipping HTTP POST for CREATE alert {Name} (send_to_noc=false). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                currentAlert.Name, decision.CorrelationId, currentAlert.ExecutionId);
            return;
        }

        // Check leader status before sending NOC HTTP call
        if (!_leaderElection.IsLeader)
        {
            _logger.LogDebug(
                "FOLLOWER: Skipping NOC HTTP POST for CREATE alert {Name} (not leader, current leader={Leader}). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                currentAlert.Name, _leaderElection.CurrentLeaderIdentity ?? "unknown", decision.CorrelationId, currentAlert.ExecutionId);
            return;
        }

        _logger.LogInformation(
            "LEADER: Sending first NOC HTTP POST for CREATE alert {Name} (Priority={Priority}, level=3). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
            currentAlert.Name, currentAlert.Priority, decision.CorrelationId, currentAlert.ExecutionId);

        // First HTTP POST: Create alert in NOC (level=3)
        var firstPostStatusCode = await SimulateFirstHttpPostAsync(currentAlert, cancellationToken);

        if (firstPostStatusCode != 200)
        {
            _logger.LogWarning(
                "LEADER: First NOC HTTP POST failed for CREATE alert {Name} (StatusCode={StatusCode}). Skipping verification. CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                currentAlert.Name, firstPostStatusCode, decision.CorrelationId, currentAlert.ExecutionId);
            return;
        }

        _logger.LogDebug(
            "LEADER: First NOC HTTP POST succeeded for CREATE alert {Name}. Sending verification POST. CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
            currentAlert.Name, decision.CorrelationId, currentAlert.ExecutionId);

        // Second HTTP POST: Verify acceptance
        var (verifyStatusCode, comparisonSuccess) = await SimulateVerificationHttpPostAsync(currentAlert, cancellationToken);

        if (verifyStatusCode != 200 || !comparisonSuccess)
        {
            _logger.LogWarning(
                "LEADER: Verification HTTP POST failed for CREATE alert {Name} (StatusCode={StatusCode}, ComparisonSuccess={ComparisonSuccess}). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                currentAlert.Name, verifyStatusCode, comparisonSuccess, decision.CorrelationId, currentAlert.ExecutionId);
            return;
        }

        _metrics.IncrementNocSent();

        _logger.LogInformation(
            "LEADER: NOC HTTP POST completed for CREATE alert {Name} (both phases successful). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
            currentAlert.Name, decision.CorrelationId, currentAlert.ExecutionId);
    }

    private async Task HandleCancelAlertsAsync(NocDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Alerts == null || !decision.Alerts.Any())
        {
            _logger.LogWarning("HandleCancels decision has no alerts. CorrelationId={CorrelationId}",
                decision.CorrelationId);
            return;
        }

        // Re-check which alerts are still CANCEL
        var stillCancels = decision.Alerts
            .Select(a => GetCurrentAlert(a.Fingerprint))
            .Where(a => a?.Status == AlertStatus.CANCEL)
            .ToList();

        if (!stillCancels.Any())
        {
            _logger.LogDebug(
                "Skipping CANCEL alerts - all status changed. CorrelationId={CorrelationId}",
                decision.CorrelationId);
            return;
        }

        // Separate by send_to_noc flag
        var alertsToSend = stillCancels.Where(a => a!.SendToNoc).ToList();
        var alertsToSkipSend = stillCancels.Where(a => !a!.SendToNoc).ToList();

        // Process alerts that need NOC POST (send_to_noc=true)
        foreach (var alert in alertsToSend)
        {
            await ProcessCancelAlertWithNocAsync(alert!, decision.CorrelationId, cancellationToken);
        }

        // Remove alerts with send_to_noc=false from vector (no NOC send needed)
        foreach (var alert in alertsToSkipSend)
        {
            _logger.LogDebug(
                "NOC Decision: Skipping HTTP POST for CANCEL alert {Name} (send_to_noc=false). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                alert!.Name, decision.CorrelationId, alert.ExecutionId);

            var removed = _alertsVector.RemoveAlert(alert.Fingerprint);
            if (removed)
            {
                _logger.LogDebug(
                    "Removed CANCEL alert from vector (send_to_noc=false): {Name} (Priority={Priority}, Fingerprint={Fingerprint}). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                    alert.Name, alert.Priority, alert.Fingerprint, decision.CorrelationId, alert.ExecutionId);
            }
        }
    }

    private async Task ProcessCancelAlertWithNocAsync(AlertDto alert, string correlationId, CancellationToken cancellationToken)
    {
        var isLeader = _leaderElection.IsLeader;
        var rolePrefix = isLeader ? "LEADER" : "FOLLOWER";

        // First HTTP POST: Resolve alert in NOC (level=1) - only leader sends
        int firstPostStatusCode;
        if (isLeader)
        {
            _logger.LogInformation(
                "{Role}: Sending first NOC HTTP POST for CANCEL alert {Name} (Priority={Priority}, level=1). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                rolePrefix, alert.Name, alert.Priority, correlationId, alert.ExecutionId);

            firstPostStatusCode = await SimulateFirstHttpPostAsync(alert, cancellationToken);

            if (firstPostStatusCode != 200)
            {
                _logger.LogWarning(
                    "{Role}: First NOC HTTP POST failed for CANCEL alert {Name} (StatusCode={StatusCode}). Skipping verification, alert NOT removed. CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                    rolePrefix, alert.Name, firstPostStatusCode, correlationId, alert.ExecutionId);
                return;
            }

            _logger.LogDebug(
                "{Role}: First NOC HTTP POST succeeded for CANCEL alert {Name}. CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                rolePrefix, alert.Name, correlationId, alert.ExecutionId);
        }
        else
        {
            _logger.LogDebug(
                "{Role}: Skipping first NOC HTTP POST for CANCEL alert {Name} (not leader, current leader={Leader}). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                rolePrefix, alert.Name, _leaderElection.CurrentLeaderIdentity ?? "unknown", correlationId, alert.ExecutionId);

            // Follower assumes first POST succeeded (leader handles it)
            firstPostStatusCode = 200;
        }

        // Second HTTP POST: Verify acceptance - both leader and follower send
        _logger.LogDebug(
            "{Role}: Sending verification HTTP POST for CANCEL alert {Name}. CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
            rolePrefix, alert.Name, correlationId, alert.ExecutionId);

        var (verifyStatusCode, comparisonSuccess) = await SimulateVerificationHttpPostAsync(alert, cancellationToken);

        if (verifyStatusCode != 200)
        {
            _logger.LogWarning(
                "{Role}: Verification HTTP POST failed for CANCEL alert {Name} (StatusCode={StatusCode}). Alert NOT removed from vector. CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                rolePrefix, alert.Name, verifyStatusCode, correlationId, alert.ExecutionId);
            return;
        }

        if (!comparisonSuccess)
        {
            _logger.LogWarning(
                "{Role}: Verification comparison failed for CANCEL alert {Name}. Alert NOT removed from vector. CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                rolePrefix, alert.Name, correlationId, alert.ExecutionId);
            return;
        }

        // Both phases successful - remove alert from vector
        _metrics.IncrementNocSent();
        var removed = _alertsVector.RemoveAlert(alert.Fingerprint);
        if (removed)
        {
            _logger.LogInformation(
                "{Role}: CANCEL alert removed from vector after successful verification: {Name} (Priority={Priority}, Fingerprint={Fingerprint}). CorrelationId={CorrelationId} ExecutionId={ExecutionId}",
                rolePrefix, alert.Name, alert.Priority, alert.Fingerprint, correlationId, alert.ExecutionId);
        }
    }

    /// <summary>
    /// Simulate first HTTP POST to NOC (create alert level=3, resolve level=1)
    /// </summary>
    private async Task<int> SimulateFirstHttpPostAsync(AlertDto alert, CancellationToken cancellationToken)
    {
        _logger.LogDebug(
            "Simulating first HTTP POST to NOC: {Name} (Payload={Payload})",
            alert.Name, alert.Payload);

        // Simulate 100ms network latency
        await Task.Delay(100, cancellationToken);

        // Simulate successful response (200 OK)
        return 200;
    }

    /// <summary>
    /// Simulate verification HTTP POST to NOC (verify acceptance and compare payload)
    /// </summary>
    private async Task<(int StatusCode, bool ComparisonSuccess)> SimulateVerificationHttpPostAsync(AlertDto alert, CancellationToken cancellationToken)
    {
        _logger.LogDebug(
            "Simulating verification HTTP POST to NOC: {Name} (Fingerprint={Fingerprint})",
            alert.Name, alert.Fingerprint);

        // Simulate 100ms network latency
        await Task.Delay(100, cancellationToken);

        // Simulate successful response (200 OK) and successful payload comparison
        return (200, true);
    }

    private AlertDto? GetCurrentAlert(string fingerprint)
    {
        var snapshot = _alertsVector.GetSnapshot();
        return snapshot.FirstOrDefault(a => a.Fingerprint == fingerprint);
    }
}

