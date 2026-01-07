# CANCEL Alert Suppression Verification

## Requirement
When a CANCEL alert is received and there is no CREATE alert in the vector, **ignore it and do NOT suppress it**.

## Implementation Verification

### 1. AlertsVectorService - Early Return for Orphan CANCELs

**File**: `argus/src/Argus/Services/AlertsVector/AlertsVectorService.cs`  
**Lines**: 182-188

```csharp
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
    return; // ✅ Early return - alert is NOT added to vector
}
```

**Result**: ✅ CANCEL alerts without a corresponding CREATE are **ignored** and **not added to the vector**.

---

### 2. NocSnapshotService - Only Processes Alerts in Vector

**File**: `argus/src/Argus/Services/Noc/NocSnapshotService.cs`  
**Lines**: 60, 87

```csharp
var snapshot = _alertsVector.GetSnapshot(); // Only gets alerts IN the vector
...
EnqueueDecisions(snapshot, correlationId); // Only processes alerts from snapshot
```

**Result**: ✅ Since orphan CANCELs are not in the vector, they **never reach the snapshot**.

---

### 3. SuppressionCache - Only Called for Alerts in Snapshot

**File**: `argus/src/Argus/Services/Noc/NocSnapshotService.cs`  
**Lines**: 200-203

```csharp
// Filter out suppressed CANCELs
var nonSuppressedCancels = allCancels
    .Where(a => !_suppressionCache.WasRecentlyProcessed(a))
    .ToList();
```

**Result**: ✅ Suppression cache is **only called for alerts that are in the snapshot**. Orphan CANCELs never reach this code.

---

### 4. Suppression Cache Key - Separate Tracking for CREATE and CANCEL

**File**: `argus/src/Argus/Services/Noc/SuppressionCache.cs`  
**Lines**: 137-140

```csharp
private static string GetCacheKey(AlertDto alert)
{
    return $"{alert.Fingerprint}:{alert.Status}";
}
```

**Cache Key Examples**:
- CREATE alert: `watchdog:CREATE`
- CANCEL alert: `watchdog:CANCEL`

**Result**: ✅ CREATE and CANCEL alerts are tracked **independently** in the suppression cache.

---

## Test Scenarios

### Scenario 1: CANCEL Arrives Without CREATE (Orphan CANCEL)
**Steps**:
1. Watchdog sends CANCEL alert (no CREATE exists in vector)
2. AlertsVectorService.UpdateAlert() receives the CANCEL

**Expected Behavior**:
- ✅ AlertsVectorService returns early (line 187)
- ✅ CANCEL is NOT added to vector
- ✅ CANCEL does NOT appear in snapshot
- ✅ SuppressionCache is NOT called
- ✅ No suppression entry is created

**Verification**: Check logs for:
```
Ignoring CANCEL for unknown alert: WatchdogExpired (Fingerprint=watchdog, Source=watchdog) - alert was not in vector
```

---

### Scenario 2: CREATE Then CANCEL (Normal Flow)
**Steps**:
1. Watchdog sends CREATE alert → Added to vector
2. Snapshot runs → CREATE processed, suppression entry created as `watchdog:CREATE`
3. Watchdog sends CANCEL alert → Replaces CREATE in vector
4. Snapshot runs → CANCEL processed

**Expected Behavior**:
- ✅ CREATE is processed and marked as `watchdog:CREATE` in suppression cache
- ✅ CANCEL replaces CREATE in vector
- ✅ CANCEL is checked against `watchdog:CANCEL` key (different from CREATE key)
- ✅ CANCEL is NOT suppressed (different cache key)
- ✅ CANCEL is processed and sent to NOC

**Verification**: Check logs for:
```
Enqueued CREATE alert: WatchdogExpired (Priority=-1)
...
Enqueued 1 CANCEL alerts
```

---

### Scenario 3: Repeated CANCEL Without CREATE
**Steps**:
1. Watchdog repeatedly sends CANCEL alerts (no CREATE exists)

**Expected Behavior**:
- ✅ Each CANCEL is ignored by AlertsVectorService
- ✅ No suppression entries are created
- ✅ No memory leak from accumulating suppression entries

**Verification**: Check logs for repeated:
```
Ignoring CANCEL for unknown alert: WatchdogExpired
```

---

## Conclusion

✅ **VERIFIED**: The implementation correctly handles orphan CANCEL alerts:
1. **Ignored at entry point** (AlertsVectorService)
2. **Never added to vector**
3. **Never reach suppression logic**
4. **No suppression entries created**
5. **CREATE and CANCEL tracked independently** when both exist

The requirement is fully satisfied.

