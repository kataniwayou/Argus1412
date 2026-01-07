# Does the CREATE Alert Send to NOC?

## Quick Answer

**It depends on whether the grace period has expired.**

| Scenario | CREATE Alert Sent to NOC? | Evidence |
|----------|--------------------------|----------|
| **During Grace Period** | ❌ **NO** | Test 1: Alert created at 14:49:19, grace expired at 14:51:34, no CREATE sent |
| **After Grace Period** | ✅ **YES** | Test 2: Alert created at 15:02:49, sent to NOC at 15:03:04 |

---

## Test 1: During Grace Period (14:49-14:51)

### What Happened
```
14:48:34 | Grace period starts (180 seconds)
14:49:19 | CREATE HazelcastDown added to vector
14:50:34 | CANCEL HazelcastDown added to vector
14:51:34 | Grace period expires
14:51:34 | NOC Snapshot: 1 alerts (0 CREATE, 1 CANCEL) ← Only CANCEL!
14:51:34 | HTTP POST CANCEL sent to NOC
```

### Evidence from Logs
```
2026-01-02T14:51:34.476277823Z  NOC Snapshot: 1 alerts (0 CREATE, 1 CANCEL), Queue depth: 0
                                                        ^^^^^^^^
                                                        0 CREATE alerts!
```

### Why?
The grace period suppressed NOC snapshots entirely. By the time the grace period expired, the alert had already changed from CREATE to CANCEL, so only the CANCEL was sent.

---

## Test 2: After Grace Period (15:02-15:04)

### What Happened
```
15:02:49 | CREATE HazelcastDown added to vector
15:03:04 | NOC Snapshot: 1 alerts (1 CREATE, 0 CANCEL) ← CREATE detected!
15:03:04 | Enqueued CREATE alert: HazelcastDown
15:03:04 | HTTP POST CREATE sent to NOC ✅
15:04:19 | CANCEL HazelcastDown added to vector
15:04:34 | HTTP POST CANCEL sent to NOC ✅
```

### Evidence from Logs
```
2026-01-02T15:03:04.408056794Z  NOC Snapshot: 1 alerts (1 CREATE, 0 CANCEL), Queue depth: 0
                                                        ^^^^^^^^
                                                        1 CREATE alert!

2026-01-02T15:03:04.410374061Z  Enqueued CREATE alert: HazelcastDown (Priority=-6)

2026-01-02T15:03:04.475094797Z  NOC Decision: Sending HTTP POST for CREATE alert HazelcastDown

2026-01-02T15:03:04.572271362Z  NOC Decision: HTTP POST completed for CREATE alert HazelcastDown
```

### Why?
The grace period had already expired, so NOC snapshots were active. The CREATE alert was detected and sent to NOC within 15 seconds.

---

## Grace Period Behavior

### Purpose
The grace period (180 seconds / 3 minutes) prevents false alarms during:
- Pod initialization
- Service startup
- Transient connection issues
- System stabilization

### How It Works
```
┌─────────────────────────────────────────────────────────────┐
│ Argus Starts                                                │
│   ↓                                                         │
│ Grace Period Begins (180s)                                  │
│   ↓                                                         │
│ Alerts CAN be created and added to vector                  │
│   ↓                                                         │
│ NOC Snapshots are SUPPRESSED (not taken)                   │
│   ↓                                                         │
│ Grace Period Expires                                        │
│   ↓                                                         │
│ NOC Snapshots become ACTIVE                                │
│   ↓                                                         │
│ First snapshot sends whatever alerts are in vector         │
│                                                             │
└─────────────────────────────────────────────────────────────┘
```

### Log Evidence
```
2026-01-02T14:48:34.485861023Z  Normal startup: Grace period active (180s). 
                                NOC snapshots will start after grace period ends

2026-01-02T14:51:34.469592617Z  Grace period expired. Watchdog monitoring 
                                and NOC snapshots now active
```

---

## Suppression Window (Different from Grace Period!)

### After Grace Period Expires

Even after the grace period, there's a **suppression window** to prevent duplicate alerts:

```
15:03:04 | CREATE alert sent to NOC
15:03:04 | Suppression window applied: 120 seconds
15:03:34 | CREATE alert suppressed (30s < 120s window)
15:04:04 | CREATE alert suppressed (60s < 120s window)
```

### Evidence from Logs
```
2026-01-02T15:03:04.410355058Z  Marked alert HazelcastDown (CREATE) as processed 
                                with 120s suppression window

2026-01-02T15:03:34.407539658Z  Alert HazelcastDown (CREATE) was recently processed. 
                                Last processed 30.0s ago, window=120s

2026-01-02T15:03:34.407544958Z  Skipped CREATE alert HazelcastDown - suppressed
```

---

## Summary Table

| Time | Event | Grace Period Active? | NOC Snapshot Taken? | Alert Sent to NOC? |
|------|-------|---------------------|--------------------|--------------------|
| **Test 1** |
| 14:48:34 | Argus starts | ✅ Yes (starts) | ❌ No | N/A |
| 14:49:19 | CREATE alert | ✅ Yes | ❌ No | ❌ No |
| 14:50:34 | CANCEL alert | ✅ Yes | ❌ No | ❌ No |
| 14:51:34 | Grace expires | ❌ No (just expired) | ✅ Yes | ✅ CANCEL only |
| **Test 2** |
| 15:02:49 | CREATE alert | ❌ No | ✅ Yes (next cycle) | ✅ Yes (15:03:04) |
| 15:04:19 | CANCEL alert | ❌ No | ✅ Yes (next cycle) | ✅ Yes (15:04:34) |

---

## Final Answer

### Does the CREATE alert send to NOC?

**YES**, but only if:
1. ✅ The grace period has expired
2. ✅ The alert is not within the suppression window (120s for CREATE)

**NO**, if:
1. ❌ The grace period is still active
2. ❌ The alert was recently sent (within 120s suppression window)

### In Production

In a production environment where Argus has been running for a while:
- ✅ Grace period will have long expired
- ✅ CREATE alerts WILL be sent to NOC
- ✅ Suppression windows will prevent duplicate alerts during flapping

### During Startup/Restart

If Argus is restarted:
- ❌ CREATE alerts during the first 3 minutes will NOT be sent to NOC
- ✅ This is intentional to prevent false alarms during initialization
- ✅ If the issue persists beyond 3 minutes, the alert WILL be sent

---

## Recommendation

**This behavior is correct and should not be changed.**

The grace period is a critical feature that:
- Prevents alert spam during pod restarts
- Allows transient issues to self-heal
- Reduces noise in the NOC system
- Improves overall system reliability

If you need to test alert delivery, make sure to:
1. Wait for the grace period to expire (3 minutes after Argus starts)
2. Then trigger the failure condition
3. The CREATE alert will be sent to NOC within 15-30 seconds

