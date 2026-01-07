# Startup Grace Period Calculation

## Overview

The startup grace period is now **automatically calculated** based on the restart tracking configuration, eliminating redundant configuration properties.

**Unified behavior:** The same grace period is used for both **normal startup** and **crash recovery mode**. This ensures consistent behavior and allows the restart tracking window to fill properly in all scenarios.

## Formula

```
StartupGracePeriodSeconds = WindowSize × PollingIntervalSeconds × StartupGracePeriodMultiplier
```

**Result is rounded up** using `Math.Ceiling()`.

**Minimum multiplier enforced: 1.0** (ensures restart tracking window can fill).

## Configuration

### appsettings.json

```json
{
  "Argus": {
    "Coordinator": {
      "StartupGracePeriodMultiplier": 2.5
    },
    "K8sLayer": {
      "RestartTracking": {
        "WindowSize": 5,
        "RestartThreshold": 3
      },
      "PollingIntervalSeconds": 15
    }
  }
}
```

### Default Calculation

With default values:
- `WindowSize: 5`
- `PollingIntervalSeconds: 15`
- `StartupGracePeriodMultiplier: 2.5`

**Result: 5 × 15 × 2.5 = 187.5 → 188 seconds**

## Why This Works

### Minimum Required Grace Period

The **minimum** grace period must be:
```
MinimumGracePeriod = WindowSize × PollingIntervalSeconds
```

This ensures the restart tracking window is **fully populated** before restart storm detection activates.

**Example:** With `WindowSize=5` and `PollingInterval=15s`:
- Minimum required = 5 × 15 = **75 seconds**

### Multiplier Provides Buffer

The `StartupGracePeriodMultiplier` provides:

| Multiplier | Purpose | Use Case |
|------------|---------|----------|
| **1.0** | Minimum - exactly fills window | Testing only, no buffer |
| **2.0-3.0** | Recommended - provides buffer | Production environments |
| **2.5** (default) | Balanced - good buffer | Most deployments |

**Example:** With multiplier 2.5:
- Total grace period = 75 × 2.5 = **187.5 seconds**
- Minimum required = 75 seconds (window fill time)
- Buffer = 187.5 - 75 = **112.5 seconds** for pod stabilization

**Why buffer is important:**
1. **Pod startup time** - Containers may take time to become ready
2. **Initial restart spikes** - Pods might restart once during initialization
3. **Clock skew** - Small timing variations between systems
4. **Network delays** - K8s API polling may have delays

## Benefits

### 1. No Redundancy
- Single source of truth for grace period calculation
- No risk of misconfiguration (e.g., grace period < window fill time)

### 2. Automatic Adjustment
If you change `WindowSize` or `PollingIntervalSeconds`, the grace period **automatically adjusts**:

| WindowSize | PollingInterval | Multiplier | Grace Period |
|------------|----------------|------------|--------------|
| 5          | 15s            | 2.5        | 188s         |
| 10         | 15s            | 2.5        | 375s         |
| 5          | 30s            | 2.5        | 375s         |
| 5          | 15s            | 3.0        | 225s         |

### 3. Clear Relationship
The formula makes the relationship between restart tracking and grace period **explicit and transparent**.

## Implementation

### CoordinatorConfiguration.cs

```csharp
public class CoordinatorConfiguration
{
    /// <summary>
    /// Minimum: 1.0 (exactly fills restart tracking window, no buffer)
    /// Recommended: 2.0-3.0 (provides buffer for pod stabilization)
    /// Default: 2.5
    /// Used for both normal startup and crash recovery.
    /// </summary>
    public double StartupGracePeriodMultiplier { get; set; } = 2.5;

    public int CalculateStartupGracePeriodSeconds(int windowSize, int pollingIntervalSeconds)
    {
        // Enforce minimum multiplier of 1.0 to ensure window can fill
        var effectiveMultiplier = Math.Max(1.0, StartupGracePeriodMultiplier);

        var calculatedSeconds = windowSize * pollingIntervalSeconds * effectiveMultiplier;
        return (int)Math.Ceiling(calculatedSeconds);
    }
}
```

### Usage in Services

Services that need the grace period call the calculation method:

```csharp
// RestartTracker
_startupGracePeriodSeconds = _coordinatorConfig.CalculateStartupGracePeriodSeconds(
    _options.WindowSize,
    _k8sConfig.PollingIntervalSeconds);

// WatchdogService
_startupGracePeriodSeconds = _coordinatorConfig.CalculateStartupGracePeriodSeconds(
    _k8sConfig.RestartTracking.WindowSize,
    _k8sConfig.PollingIntervalSeconds);

// ArgusCoordinator
var gracePeriodSeconds = _coordinatorConfig.CalculateStartupGracePeriodSeconds(
    _k8sConfig.RestartTracking.WindowSize,
    _k8sConfig.PollingIntervalSeconds);
```

## Logging

The calculated grace period is logged with the formula components for transparency:

**Startup:**
```
ArgusCoordinator started. Mode=Normal, K8s polling: 15s, Snapshot interval: 30s,
Watchdog timeout: 90s, Grace period: 188s

Grace period active (188s = WindowSize 5 × PollingInterval 15s × Multiplier 2.5).
NOC snapshots will start after grace period ends
```

**Crash Recovery:**
```
ArgusCoordinator started. Mode=CRASH RECOVERY, K8s polling: 15s, Snapshot interval: 30s,
Watchdog timeout: 90s, Grace period: 188s

Grace period active (188s = WindowSize 5 × PollingInterval 15s × Multiplier 2.5).
NOC snapshots will start after grace period ends
```

**Grace Period End:**
```
Restart tracking grace period ended. Restart storm detection active.
Mode=Normal, GracePeriod=188s (WindowSize=5 × PollingInterval=15s × Multiplier=2.5)
```

## Crash Recovery Mode

**Unified behavior:** Crash recovery mode now uses the **same grace period** as normal startup.

### Why This Change?

Previously, crash recovery had a shorter grace period (15s) to "quickly resume monitoring". However, this created problems:

1. **Inconsistent behavior** - Different grace periods for different startup modes
2. **Insufficient window fill time** - 15s is not enough to fill the restart tracking window (needs 75s minimum)
3. **False alerts possible** - Restart storm detection could trigger before window is populated
4. **Redundant configuration** - Extra property to maintain

### New Behavior

Both normal startup and crash recovery:
- ✅ Use the **same calculated grace period** (188s with defaults)
- ✅ Allow restart tracking window to **fully populate**
- ✅ Provide **consistent, predictable behavior**
- ✅ Prevent false alerts during startup

### Crash Recovery Snapshot

The **crash recovery snapshot** logic is still preserved:
- When grace period expires in crash recovery mode, the first snapshot uses `TakeCrashRecoverySnapshot()`
- This skips CREATE alerts and enqueues CANCEL alerts
- Subsequent snapshots use regular `TakeSnapshot()`

This ensures proper alert cleanup after a crash while maintaining the same grace period timing.

