# Correlation ID and Execution ID Improvements

## Overview

This document describes the improvements made to add missing **Correlation IDs** and **Execution IDs** throughout the Argus codebase to improve observability and traceability.

### ID Purposes

- **Correlation ID**: Tracks a **request/operation** through the system (e.g., `poll-cd1f4fc2`, `batch-a1b2c3d4`)
- **Execution ID**: Tracks an **alert instance** through its entire lifecycle (e.g., `exec-2be457f7`)

---

## Changes Made

### 1. Hazelcast Client Operations (Priority 1 - HIGH)

#### Problem
Hazelcast connection operations had no correlation ID, making it impossible to trace which operation triggered a connection attempt.

#### Solution
Added `correlationId` parameter to all Hazelcast client operations.

**Files Modified:**
- `argus/src/Argus/Configuration/HazelcastConfiguration.cs`
  - Updated `IHazelcastClientManager.GetClientAsync(string correlationId)`
  - Updated `IHazelcastClientManager.RecreateClientAsync(string correlationId)`
  - Updated `HazelcastClientManager.CreateClientAsync(string correlationId)`
  - Added correlation ID to all connection logs

**Example Logs (Before):**
```
Hazelcast connection timed out after 10000ms
```

**Example Logs (After):**
```
Hazelcast connection timed out after 10000ms. CorrelationId=batch-a1b2c3d4
```

---

### 2. L2 Persistence Operations (Priority 1 - HIGH)

#### Problem
L2 (Hazelcast) read/write operations had no correlation ID, making it difficult to trace which operation triggered L2 access.

#### Solution
Added `correlationId` parameter to all persistence methods.

**Files Modified:**
- `argus/src/Argus/Services/AlertsVector/IAlertsPersistenceService.cs`
  - Updated `LoadAllAsync(string correlationId)`
  - Updated `SaveBatchAsync(Dictionary<string, AlertDto> alerts, string correlationId)`
  - Updated `RemoveBatchAsync(IEnumerable<string> fingerprints, string correlationId)`
  - Updated `IsHealthyAsync(string correlationId)`
  - Updated `TryReconnectAsync(string correlationId)`

- `argus/src/Argus/Services/AlertsVector/AlertsPersistenceService.cs`
  - Implemented all interface changes
  - Added correlation ID to all L2 operation logs

**Example Logs (Before):**
```
Saved 5 alerts to Hazelcast (L2)
```

**Example Logs (After):**
```
Saved 5 alerts to Hazelcast (L2). CorrelationId=batch-a1b2c3d4
```

---

### 3. Batch Writer Operations (Priority 3 - MEDIUM)

#### Problem
Batch writer runs every 100ms in background with no correlation ID, making it hard to trace which alerts are being synced.

#### Solution
Generate unique correlation ID for each batch sync cycle.

**Files Modified:**
- `argus/src/Argus/Services/AlertsVector/AlertsVectorBatchWriter.cs`
  - Added `GenerateBatchCorrelationId()` method (format: `batch-{8-char-guid}`)
  - Updated `SyncToL2Async(string correlationId)` to accept and propagate correlation ID
  - Added correlation ID to all batch writer logs

**Example Logs (Before):**
```
Suppressing L2 writes: Hazelcast is unhealthy (dirty=5, removed=2)
Resuming L2 writes: Hazelcast is healthy
```

**Example Logs (After):**
```
Suppressing L2 writes: Hazelcast is unhealthy (dirty=5, removed=2). CorrelationId=batch-a1b2c3d4
Resuming L2 writes: Hazelcast is healthy. CorrelationId=batch-e5f6g7h8
```

---

### 4. Alerts Vector Service (Priority 2 - MEDIUM)

#### Problem
Alert lifecycle events (update, remove, expire) didn't include execution ID in logs, breaking traceability.

#### Solution
Added execution ID to all alert lifecycle logs.

**Files Modified:**
- `argus/src/Argus/Services/AlertsVector/AlertsVectorService.cs`
  - Added `ExecutionId={ExecutionId}` to `UpdateAlert()` log
  - Added `ExecutionId={ExecutionId}` to `RemoveAlert()` log
  - Added `ExecutionId={ExecutionId}` to `CleanupExpiredAlerts()` log
  - Added correlation ID generation for `InitializeFromL2Async()` (format: `startup-{8-char-guid}`)

**Example Logs (Before):**
```
Alert vector updated: CREATE HazelcastDown (Priority=-6, Fingerprint=k8s-layer-hazelcast, Source=K8sLayer, IsNew=False)
Alert removed from vector: HazelcastDown (Priority=-6, Fingerprint=k8s-layer-hazelcast, Source=K8sLayer)
```

**Example Logs (After):**
```
Alert vector updated: CREATE HazelcastDown (Priority=-6, Fingerprint=k8s-layer-hazelcast, Source=K8sLayer, IsNew=False, ExecutionId=exec-2be457f7)
Alert removed from vector: HazelcastDown (Priority=-6, Fingerprint=k8s-layer-hazelcast, Source=K8sLayer, ExecutionId=exec-2be457f7)
```

---

### 5. Watchdog Service (Priority 2 - LOW)

#### Problem
Watchdog heartbeat logs didn't include execution ID, making it hard to correlate heartbeat events with alert updates.

#### Solution
Added execution ID to heartbeat logs.

**Files Modified:**
- `argus/src/Argus/Services/Watchdog/WatchdogService.cs`
  - Moved execution ID generation earlier in `RecordHeartbeat()`
  - Added `ExecutionId={ExecutionId}` to heartbeat logs

**Example Logs (Before):**
```
Watchdog heartbeat recorded. Timer reset to 60s
```

**Example Logs (After):**
```
Watchdog heartbeat recorded. Timer reset to 60s. ExecutionId=exec-3cf8a9b1
```

---

## Correlation ID Formats

| Source | Format | Example | Generated At |
|--------|--------|---------|--------------|
| K8s Polling | `poll-{guid}` | `poll-cd1f4fc2` | `ArgusCoordinator.OnPollingTimerFired()` |
| NOC Snapshot | `snapshot-{guid}` | `snapshot-65e3389a` | `ArgusCoordinator.OnSnapshotTimerFired()` |
| Batch Writer | `batch-{guid}` | `batch-a1b2c3d4` | `AlertsVectorBatchWriter.SyncToL2Async()` |
| Startup Load | `startup-{guid}` | `startup-f1e2d3c4` | `AlertsVectorService.InitializeFromL2Async()` |
| Prometheus Push | `push-{guid}` | `push-a1b2c3d4` | `/api/v2/alerts` endpoint |

---

## Benefits

### 1. Complete Request Tracing
Now you can trace a complete operation from start to finish:

```
15:02:49 | CorrelationId=poll-cd1f4fc2 | K8s polling started
15:02:49 | CorrelationId=poll-cd1f4fc2 | Alert vector updated: CREATE HazelcastDown ExecutionId=exec-2be457f7
15:02:50 | CorrelationId=batch-a1b2c3d4 | Synced 1 alerts to L2
15:02:50 | CorrelationId=batch-a1b2c3d4 | Hazelcast connection timed out after 10000ms
```

### 2. Alert Lifecycle Tracking
Track an alert from creation to removal:

```
15:02:49 | ExecutionId=exec-2be457f7 | Alert vector updated: CREATE HazelcastDown
15:03:04 | ExecutionId=exec-2be457f7 | Enqueued CREATE alert: HazelcastDown
15:03:04 | ExecutionId=exec-2be457f7 | Sending HTTP POST for CREATE alert
15:04:07 | ExecutionId=exec-2be457f7 | Alert vector updated: CANCEL HazelcastDown
15:04:07 | ExecutionId=exec-2be457f7 | Removed CANCEL alert from vector
```

### 3. Debugging Hazelcast Issues
Identify which operation triggered Hazelcast connection failures:

```
15:02:50 | CorrelationId=batch-a1b2c3d4 | Hazelcast connection timed out
```
→ Clear! This was triggered by batch writer, NOT K8s polling

---

## Testing

Build succeeded with no errors:
```bash
dotnet build argus/src/Argus/Argus.csproj --no-incremental
# Build succeeded in 8.2s
```

---

## Summary

✅ **Correlation ID** added to all Hazelcast operations  
✅ **Correlation ID** added to all L2 persistence operations  
✅ **Correlation ID** added to batch writer operations  
✅ **Execution ID** added to all alert lifecycle logs  
✅ **Execution ID** added to watchdog heartbeat logs  
✅ **Build successful** with no compilation errors  

The codebase now has **complete observability** for both operations (correlation ID) and alert lifecycles (execution ID).

