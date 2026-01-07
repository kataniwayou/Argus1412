# Unified Startup Behavior - Normal and Crash Recovery

## Summary

**Unified the startup behavior** for both normal startup and crash recovery mode. Both now follow the **same flow** with the **same calculated grace period**.

## Changes Made

### 1. Removed Redundant Configuration

**Before:**
```json
{
  "Coordinator": {
    "StartupGracePeriodSeconds": 180,
    "CrashRecoveryGracePeriodSeconds": 15
  }
}
```

**After:**
```json
{
  "Coordinator": {
    "StartupGracePeriodMultiplier": 2.5
  }
}
```

### 2. Unified ArgusCoordinator Initialization

**Before:**
- `InitializeNormalStartup()` - 180s grace period
- `InitializeCrashRecovery()` - 15s grace period, immediate K8s poll

**After:**
- Single `InitializeTimers()` method
- Same grace period for both modes (188s with defaults)
- Same polling behavior for both modes

### 3. Removed Special Cases

**RestartTracker:**
- ❌ Removed: Crash recovery returns `IsGracePeriodActive = false` immediately
- ✅ Now: Same grace period calculation for both modes

**WatchdogService:**
- ❌ Removed: `EffectiveGracePeriodSeconds` property with mode-specific logic
- ✅ Now: Uses calculated `_startupGracePeriodSeconds` for both modes

### 4. Preserved Crash Recovery Snapshot Logic

The **crash recovery snapshot** behavior is still preserved:
- When grace period expires in crash recovery mode, first snapshot uses `TakeCrashRecoverySnapshot()`
- This skips CREATE alerts and enqueues CANCEL alerts
- Subsequent snapshots use regular `TakeSnapshot()`

## Why This Change?

### Problems with Old Approach

1. **Insufficient grace period for crash recovery (15s)**
   - Not enough time to fill restart tracking window (needs 75s minimum)
   - Could trigger false restart storm alerts
   - Inconsistent with normal startup behavior

2. **Redundant configuration**
   - Two separate grace period properties
   - Easy to misconfigure (e.g., crash recovery < window fill time)

3. **Complex code**
   - Separate initialization methods
   - Mode-specific logic scattered across services
   - Harder to maintain and understand

### Benefits of New Approach

✅ **Consistent behavior** - Same grace period for all startup scenarios  
✅ **Proper window filling** - 188s ensures restart tracking window is fully populated  
✅ **Simpler code** - Single initialization path, less branching  
✅ **Automatic calculation** - Grace period adjusts with window/polling changes  
✅ **No false alerts** - Sufficient time for pods to stabilize in all modes

## Startup Flow (Both Modes)

```
Time 0s:     Argus starts (normal or crash recovery)
             - Calculate grace period: WindowSize × PollingInterval × Multiplier
             - Start grace period timer (188s)
             - Start K8s polling timer (15s interval)
             - Defer NOC snapshots

Time 15s:    First K8s poll
             - Collect pod data
             - Record restart counts (window building)
             - Always report stable (grace period active)

Time 30s:    Second K8s poll
Time 45s:    Third K8s poll
...          (Window continues to fill)

Time 188s:   Grace period expires
             - Take first snapshot (crash recovery or regular)
             - Start NOC snapshot timer (30s interval)
             - Restart storm detection now active
             - Watchdog monitoring now active

Time 218s:   Second snapshot (always regular)
Time 248s:   Third snapshot (always regular)
...
```

## Configuration

### Default Calculation

With default values:
- `WindowSize: 5`
- `PollingIntervalSeconds: 15`
- `StartupGracePeriodMultiplier: 2.5`

**Grace Period = 5 × 15 × 2.5 = 187.5 → 188 seconds**

### Logging

**Normal Startup:**
```
ArgusCoordinator started. Mode=Normal startup, K8s polling: 15s, 
Snapshot interval: 30s, Watchdog timeout: 90s, Grace period: 188s

Grace period active (188s = WindowSize 5 × PollingInterval 15s × Multiplier 2.5). 
NOC snapshots will start after grace period ends
```

**Crash Recovery:**
```
ArgusCoordinator started. Mode=CRASH RECOVERY, K8s polling: 15s, 
Snapshot interval: 30s, Watchdog timeout: 90s, Grace period: 188s

Grace period active (188s = WindowSize 5 × PollingInterval 15s × Multiplier 2.5). 
NOC snapshots will start after grace period ends
```

## Migration Notes

If you have custom configuration with `CrashRecoveryGracePeriodSeconds`, remove it:

**Before:**
```json
{
  "Coordinator": {
    "StartupGracePeriodSeconds": 180,
    "CrashRecoveryGracePeriodSeconds": 30
  }
}
```

**After:**
```json
{
  "Coordinator": {
    "StartupGracePeriodMultiplier": 2.5
  }
}
```

The grace period will be automatically calculated based on your restart tracking configuration.

