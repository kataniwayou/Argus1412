# Restart Tracking Configuration Explained

## Overview

The **RestartTracking** configuration uses a **sliding window algorithm** to detect **restart storms** in Kubernetes pods. This prevents false alerts from transient restarts while catching genuine stability issues.

```json
"RestartTracking": {
  "WindowSize": 5,
  "RestartThreshold": 3
}
```

---

## Configuration Parameters

### `WindowSize: 5`
**What it means**: Track the last **5 polling cycles** (observations)

- Argus polls K8s every **15 seconds** (configurable)
- Window size of **5** = last **75 seconds** of history
- Each poll records the pod's current restart count
- Oldest observation is removed when window is full

**Why 5?**
- Large enough to detect patterns (not just a single spike)
- Small enough to react quickly to restart storms
- Balances sensitivity vs. noise

---

### `RestartThreshold: 3`
**What it means**: Pod is **UNSTABLE** if it restarted **3 or more times** within the window

- Compares **current restart count** vs. **oldest restart count** in window
- If delta ≥ 3 → **Restart Storm** detected
- If delta < 3 → **Stable**

**Why 3?**
- 1-2 restarts = transient issue (acceptable)
- 3+ restarts in 75 seconds = serious stability problem
- Prevents alert fatigue from occasional restarts

---

## How It Works: Sliding Window Algorithm

### Step 1: Build the Window (First 5 Polls)

| Poll # | Time | Restart Count | Window | Status |
|--------|------|---------------|--------|--------|
| 1 | 0s | 0 | `[0]` | Building... |
| 2 | 15s | 0 | `[0, 0]` | Building... |
| 3 | 30s | 2 | `[0, 0, 2]` | Building... |
| 4 | 45s | 2 | `[0, 0, 2, 2]` | Building... |
| 5 | 60s | 2 | `[0, 0, 2, 2, 2]` | **Window Full** ✅ |

**Calculation after Poll 5:**
```
Restarts in Window = Current - Oldest = 2 - 0 = 2
Is Stable? 2 < 3 → YES ✅ (STABLE)
```

---

### Step 2: Sliding Window (Poll 6+)

**Poll 6: Restart Storm Detected**

| Poll # | Time | Restart Count | Window | Calculation | Status |
|--------|------|---------------|--------|-------------|--------|
| 6 | 75s | 5 | `[0, 2, 2, 2, 5]` | 5 - 0 = **5** | **UNSTABLE** ❌ |

**Result**: 5 restarts in 75 seconds → **Restart Storm!**

---

**Poll 7: Still Unstable**

| Poll # | Time | Restart Count | Window | Calculation | Status |
|--------|------|---------------|--------|-------------|--------|
| 7 | 90s | 5 | `[2, 2, 2, 5, 5]` | 5 - 2 = **3** | **UNSTABLE** ❌ |

**Result**: 3 restarts in 60 seconds → **Still Unstable**

---

**Poll 8: Recovering**

| Poll # | Time | Restart Count | Window | Calculation | Status |
|--------|------|---------------|--------|-------------|--------|
| 8 | 105s | 5 | `[2, 2, 5, 5, 5]` | 5 - 2 = **3** | **UNSTABLE** ❌ |

**Result**: Still at threshold (3 restarts)

---

**Poll 9: Stable Again**

| Poll # | Time | Restart Count | Window | Calculation | Status |
|--------|------|---------------|--------|-------------|--------|
| 9 | 120s | 5 | `[2, 5, 5, 5, 5]` | 5 - 2 = **3** | **UNSTABLE** ❌ |

---

**Poll 10: Fully Recovered**

| Poll # | Time | Restart Count | Window | Calculation | Status |
|--------|------|---------------|--------|-------------|--------|
| 10 | 135s | 5 | `[5, 5, 5, 5, 5]` | 5 - 5 = **0** | **STABLE** ✅ |

**Result**: No new restarts in last 75 seconds → **Recovered!**

---

## Pod Status Determination

The restart tracker is one of **6 health checks** for each pod:

| Check # | Health Check | Pass Criteria |
|---------|--------------|---------------|
| 1 | Pod Exists | Pod found in K8s |
| 2 | Pod Phase Running | Phase = "Running" |
| 3 | Not Terminating | DeletionTimestamp is null |
| 4 | Container Ready | Container.Ready = true |
| 5 | Container Running | Container.State = "Running" |
| 6 | **Restart Stable** | **Restarts in window < 3** |

### Status Logic

```
IF checks 1-5 fail → PodStatus.Down
ELSE IF check 6 fails → PodStatus.Unstable (Restart Storm)
ELSE → PodStatus.Healthy
```

---

## Grace Period Behavior

During the **startup grace period** (180 seconds), restart tracking is **disabled**:

```
Grace Period Active:
  - Always report as STABLE (even if restarts detected)
  - Prevents false alerts during Argus startup
  - Allows pods to stabilize after cluster restart

Grace Period Ended:
  - Restart storm detection ACTIVE
  - Full window required before marking UNSTABLE
```

**Log Example:**
```
dbug: RestartTracker[0]
      Pod prometheus: restart count=2, window size=3, restarts in window=2 
      (grace period active, reporting stable)
```

---

## Real-World Examples

### Example 1: Transient Restart (Acceptable)

```
Poll 1: Restart=0 → Window=[0]
Poll 2: Restart=0 → Window=[0,0]
Poll 3: Restart=1 → Window=[0,0,1]  ← Pod restarted once
Poll 4: Restart=1 → Window=[0,0,1,1]
Poll 5: Restart=1 → Window=[0,0,1,1,1]

Calculation: 1 - 0 = 1 restart
Status: STABLE ✅ (1 < 3)
```

**Result**: Single restart is tolerated, no alert

---

### Example 2: Restart Storm (Critical)

```
Poll 1: Restart=0 → Window=[0]
Poll 2: Restart=1 → Window=[0,1]
Poll 3: Restart=2 → Window=[0,1,2]
Poll 4: Restart=3 → Window=[0,1,2,3]
Poll 5: Restart=4 → Window=[0,1,2,3,4]

Calculation: 4 - 0 = 4 restarts
Status: UNSTABLE ❌ (4 >= 3)
```

**Result**: Restart storm detected, alert triggered

---

### Example 3: Recovery After Storm

```
Poll 5: Restart=4 → Window=[0,1,2,3,4] → UNSTABLE (4-0=4)
Poll 6: Restart=4 → Window=[1,2,3,4,4] → UNSTABLE (4-1=3)
Poll 7: Restart=4 → Window=[2,3,4,4,4] → STABLE ✅ (4-2=2)
```

**Result**: Pod stabilized, alert cancelled

---

## Configuration Tuning

### More Sensitive (Faster Detection)

```json
"RestartTracking": {
  "WindowSize": 3,      // Smaller window = faster detection
  "RestartThreshold": 2  // Lower threshold = more sensitive
}
```

**Effect**: Detects restart storms in 45 seconds (3 polls × 15s)

---

### Less Sensitive (Fewer False Positives)

```json
"RestartTracking": {
  "WindowSize": 10,     // Larger window = more history
  "RestartThreshold": 5  // Higher threshold = less sensitive
}
```

**Effect**: Requires 5 restarts in 150 seconds to trigger alert

---

## Log Examples

### Building Window (Grace Period)
```
dbug: RestartTracker[0]
      Pod prometheus: restart count=0, window size=1, restarts in window=0 
      (grace period active, reporting stable)
```

### Full Window (Stable)
```
dbug: RestartTracker[0]
      Pod prometheus: restart count=2, restarts in window=2, threshold=3, stable=True
```

### Restart Storm Detected
```
dbug: RestartTracker[0]
      Pod prometheus: restart count=5, restarts in window=5, threshold=3, stable=False

dbug: PodHealthChecker[0]
      prometheus health check complete: Status=Unstable, 
      Reason=Restart storm: 5 restarts in window
```

---

## Summary

| Parameter | Value | Meaning |
|-----------|-------|---------|
| **WindowSize** | 5 | Track last 5 polling cycles (75 seconds) |
| **RestartThreshold** | 3 | Alert if ≥3 restarts in window |
| **Polling Interval** | 15s | Check pods every 15 seconds |
| **Detection Time** | 75s | Minimum time to detect restart storm |
| **Recovery Time** | 75s | Time for pod to be marked stable again |

**Key Benefits:**
- ✅ Detects genuine restart storms (3+ restarts in 75s)
- ✅ Ignores transient restarts (1-2 restarts)
- ✅ Fast recovery detection (pod stable again in 75s)
- ✅ Grace period prevents false alerts during startup

**Algorithm**: Sliding window with delta calculation (current - oldest)

