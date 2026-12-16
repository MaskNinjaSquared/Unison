# Lifecycle baseline

Numbers for app lifecycle work (startup, chat open, list refresh, background enrichment, calls). Big changes to scheduling, the chat list or SQLite wait for evidence here, not for feel.

## How to capture

The diagnostics report (save or export from the app's diagnostics settings) prints a **Lifecycle baseline (ms)** section. `LifecycleBaseline` (`Unison.Core/Helpers/Diagnostics`) rolls these journal events up as they are written:

| Line | Source events | Meaning |
|---|---|---|
| `startup:` | `startup-phase` `<phase>:end` `elapsedMs` | Last wall time per startup phase (groups, names, photos…) |
| `quiet-wait:` | `startup-phase` `quiet-wait` `waitedMs` | How often and how long startup waited for a quiet socket |
| `chat-open:` | `chat-open` `load-begin` → `load-sql` / `load-seed` → `rendered` | SQL read, timeline seed, and `load-begin` to first paint |
| `mark-read receipts:` | any `chat-open` line with `receiptMs` | Network half of mark-read (off the UI path) |
| `refresh-visible:` | `chat-list-lifecycle` `refresh-visible-exit` | List projection build / total, and how many passes ended `incomplete` |
| `list:` | `chat-list-ui` `container-changing`, `gcMb` on list lines | Row containers realized so far, visible rows, managed heap peak (`GC.GetTotalMemory(false)`) |
| `ui-watchdog:` | `ui-watchdog` `ui-stall` / `ui-slow-work` | UI thread stalls and slow dispatcher work |
| `ui-hold timeouts:` | `ui-hold` `ui-hold-timeout` | Per `kind/gate`: which holds ran into their ceiling |
| `during-call:` | same hold / watchdog events while a call is live | Counts of holds, stalls and slow UI work during Ringing / Dialing / Connecting / Active |

Counts and maxima cover the whole process; medians cover the last 64 samples. Call-active is synced from the attached `CallRuntimeDiagnostics` source (same Phase as the health dump) before each journal line is rolled up.

Capture run, same every time:

1. Kill the app. Cold start, wait for "synced" (the "Updating…" header clears).
2. Open three chats: one big group with unread, one small group, one 1:1. Go back to the list after each one.
3. Scroll the list top to bottom once.
4. One call of about 60 s (when measuring calls).
5. Save the report. Paste the **Lifecycle baseline** section and the **Memory** block.

Record device, tier and build with each row.

## Baseline

### Desktop dev machine, 2026-12-16 (debug, `mobile=False`)

Read by hand from a runtime dump (before the summary section existed).

| Metric | Value | Target |
|---|---|---|
| Chat open: SQL / seed / rendered | big group (50 rows): 44 / 48 / ~59 ms; small group: 14 / 29 / ~42 ms | `rendered` steady; no tip storm after open |
| Mark-read receipts (232 unread) | 1577 ms, off the UI path | — |
| UI hold timeouts | 42, mostly `TipSlice/offline-tip` (`list-chunk`, `offline-tip-heal`, `chat-open`), 8 s each | Near zero once the socket is synced |
| Offline-tip busy after the last history sync | still busy about 5.5 min later | Clears shortly after replay |
| Background groups listing IQ | 1951 ms, still running during chat open | Does not compete with chat open |
| List container churn | `container-changing` past n=1300 with 272 rows visible; GC 62 → 228 MB | No container storm under a quiet sync |
| `refresh-visible` / `ui-slow-work` | not in this trace | No `ui-slow-work` > 300 ms bursts with a chat open |

### Windows 10 Mobile

Not captured yet. Same run as above.

## Findings

- **SQL is not the bottleneck.** Chat-open SQL is 14–44 ms and seed 29–48 ms. SQLite writer / WAL work has no evidence behind it and stays parked.
- **The real stall is the offline-tip gate.** It stays busy minutes after replay, and every `TipSlice` hold behind it (list chunk, tip heal, chat open) waits the full 8 s ceiling. Root cause found: the heal inside each flush waited on the flush's own `IsBusy` (fixed with `UiWorkKind.TipHeal`). The next capture should show `TipSlice/offline-tip` timeouts near zero; if the gate still stays busy long after replay, the remaining suspects are late `IsOffline` envelopes and the post-flush quiet window.
- **List churn: no defect found.** The container handlers detach before re-attaching (no handler pile-up), and the per-chat memory-tip scan copies only the cache index (a few MB for ~272 chats). About 1300 realizations in a session with replay and tip reorders over 272 rows fits ObservableCollection moves (remove + add per move). The desktop `gcMb` jump to 228 MB is not evidence either: `GC.GetTotalMemory(false)` counts uncollected garbage, and a 125 GB limit lets the heap grow before collecting. Judge it on the phone, where the limit forces collections. Fewer self-waiting tip flushes should also mean fewer reorders.
- The background picture batch now waits for chat open (`UiWorkKind.AvatarBatch`); the next capture should show whether `AvatarBatch/timeline` timeouts appear.

## Next tasks, in order

Each task is self-contained. "Cheap" means safe on a cheaper model; "Strong" needs a stronger model or a human design pass.

1. **Human — Windows 10 Mobile capture:** run the capture above on the phone (include one ~60 s call), then paste the **Lifecycle baseline** section into the Mobile row. The `during-call:` line is already instrumented.
2. **Done — offline-tip gate self-wait** (`UiWorkKind.TipHeal`). Re-check with the next capture; only reopen if `TipSlice/offline-tip` timeouts stay high.
3. **Investigated — list container churn:** no defect in code; the `list:` line now carries containers and `gcMbMax`. Reopen only if the Mobile capture shows `gcMbMax` near the app memory limit or `ui-slow-work` bursts during reorders.
4. **Parked until the Mobile capture has numbers:** chat-open job cancel, LIFO picture lane, SQLite writer.
