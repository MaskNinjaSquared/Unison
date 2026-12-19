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

### Windows 10 Mobile (ARM, Low / 900 MB), 2026-12-16 — package 2.6.12.0

Cold start + open one 1:1 during sync (`*2975`). Package **before** `TipHeal` (`9186e3d9`), so the heal still waited on itself.

| Metric | Value | Notes |
|---|---|---|
| Chat open: SQL / seed / rendered | 124 / 888 / 2250 ms | `mobile=True`, 50 loaded / 30 visible |
| UI hold timeouts | 4: `TipSlice/offline-tip` ×3 (incl. heal), `TipSlice/timeline` ×1 | Heal self-wait still present in this build |
| Offline-tip busy at capture | no | Cleared by end of report |
| Startup: background-groups | ~85 s wall (`iq` 8.3 s + listing apply 9.7 s for 105 groups) | Ran during/after the open |
| quiet-wait | n=7, 31.9 s total | Frugal deferred-startup |
| refresh-visible | n=114, incomplete=109; total max 3165 ms | Cascade during groups listing apply |
| ui-watchdog | stall n=7 max 2941 ms; slow-work n=37 max 3166 ms | Almost all `ScheduleRefreshVisibleChatsContinue` |
| Memory | 216 / 900 MB, level Low | Healthy |

Freeze the user felt: after `rendered`, `background-groups` listing apply + tip/author work drove a `ScheduleRefreshVisibleChatsContinue` storm (1.3–3.1 s per hop) for ~50 s. Not SQLite.

## Findings

- **Quiet chat-open SQL is cheap; contended SQL is not.** Desktop and the 2026-12-16 Mobile row stay at tens to ~124 ms. W10M dump `4ffe5ffc` (2026-12-18, package 2.6.41.0) opened chats while catalogue full-persist and OnDemand apply were writing: `load-sql` 5768 / 6607 / 21144 / 4274 ms for 50 rows, `preferFast=True`. `unison.db` is now WAL and chat-open reads use a reader connection. Leaving a chat, switching conversation or `Detach` on the list now interrupts the remaining history-reader loads (load-more, search, info, list tip walk) so the next open does not inherit an abandoned query. Next Mobile capture should show whether `load-sql` stays quiet during persist.
- **The real stall is the offline-tip gate.** It stays busy minutes after replay, and every `TipSlice` hold behind it (list chunk, tip heal, chat open) waits the full 8 s ceiling. Root cause found: the heal inside each flush waited on the flush's own `IsBusy` (fixed with `UiWorkKind.TipHeal`). The next capture should show `TipSlice/offline-tip` timeouts near zero; if the gate still stays busy long after replay, the remaining suspects are late `IsOffline` envelopes and the post-flush quiet window.
- **List churn: no defect found.** The container handlers detach before re-attaching (no handler pile-up), and the per-chat memory-tip scan copies only the cache index (a few MB for ~272 chats). About 1300 realizations in a session with replay and tip reorders over 272 rows fits ObservableCollection moves (remove + add per move). The desktop `gcMb` jump to 228 MB is not evidence either: `GC.GetTotalMemory(false)` counts uncollected garbage, and a 125 GB limit lets the heap grow before collecting. Judge it on the phone, where the limit forces collections. Fewer self-waiting tip flushes should also mean fewer reorders.
- The background picture batch now waits for chat open (`UiWorkKind.AvatarBatch`); the next capture should show whether `AvatarBatch/timeline` timeouts appear.

## Next tasks, in order

Each task is self-contained. "Cheap" means safe on a cheaper model; "Strong" needs a stronger model or a human design pass.

1. **Done — W10M cold start + chat-open during sync** (row above, package 2.6.12.0). Optional: one more capture after `TipHeal` + a ~60 s call (for `during-call:`).
2. **Done — offline-tip gate self-wait** (`UiWorkKind.TipHeal`). Confirmed live in this dump (`offline-tip-heal` waited on `offline-tip` for 8 s). Next package should drop that.
3. **Investigated — list container churn:** no defect; Mobile `gcMb` stayed ~7–40 MB under 900 MB.
4. **Next strong (evidence from this dump):** `ScheduleRefreshVisibleChatsContinue` storm while `background-groups` listing apply runs (109/114 incomplete, stalls up to 2.9 s). That is the freeze after chat open during sync — list projection / Continues, not SQLite and not chat-open SQL.
5. **WAL reader landed** for chat-open / preview reads. **Chat-open cancel landed**: leaving a chat interrupts the timeline reader instead of waiting for `after-load`. **Session cancel landed** for the remaining history-reader loads: load-more, search / jump-to-day, sync-reload, chat-info media/links, and the list VM `list-full` / `list-chunk` walk (plus batch / hydrate stop on `Detach`). Background tip reconcile and persist stay. Still parked: LIFO picture lane, a dedicated writer thread. The same dump also has one UI stall of 8865 ms (`chat-list-dedupe` `snapshotMs=8185`) before the first tap — that hop only copies row addresses, so the 8 s is the dispatcher waiting, not the copy. Recapture after WAL before treating it as a second defect.
