# Performance reports in 0.5.8

Use matching versions on the server and both clients. With `PerformanceSamples = true`
and `Level = Info` or `Debug` in the Diagnostics section, sampling starts in a
world. It resets at multiplayer negotiation and world exit. No previous world's
history is uploaded. Set `Centralized = false` for local-only records. Tell
players when centralized collection is enabled.

The [structured log limits](diagnostics.md) apply to all new records. The default
is 14 UTC dates and 256 MiB total per installation (configurable up to 4,096 MiB),
including uploaded player reports. Each stream rolls at one quarter of the budget.
Storage pressure removes the oldest UTC dates first while protecting active
streams. The writer runs off the game thread with a 4,096-entry queue. Unity,
BepInEx and other mods manage their own logs separately.

## Read a session

Use PowerShell from the repository root. Replace the date with the UTC date of
the play session. On the server, download the date directory first.

```powershell
$day = 'C:\Logs\ValheimQoL\2026-12-30'
.\tools\PerformanceReport.ps1 -Directory $day -Stream server |
    Select-Object Utc, P99FixedMs, ManagedMiB, Collections, Instances, Zones

.\tools\PerformanceReport.ps1 -Directory $day -Stream player-01 |
    Export-Csv -NoTypeInformation -Path .\player-01.csv
```

Use `-Stream local` for the PC's own logs. Use `-Session` with the process session
ID to isolate a restart. The reader streams the rotated segments before the
active file. It emits one row per observed reporting window. Missing measurements
are blank. Server timestamps on player uploads reflect arrival time. A window
split across UTC dates or lost packets may be incomplete.

Compare several similar sessions at the same base and player count. Exclude
world generation, menus, loading and the final partial window when estimating a
steady baseline. Compare client FPS and frame p99 with server fixed-step p99,
collections and world population. A rise in reserved memory alone is insufficient
evidence of a leak. Check whether used memory stays elevated after collections
and comparable travel. Inspect nearby spike and save records in the JSONL file
before attributing a slowdown to a particular feature.

## Fields

Each row has four numeric fields, a through d. A 60-second window contains
fixed-size histograms and the last of twelve five-second snapshots. Session
shutdown also reports partial timing windows. The sampler uses no per-frame
disk writes, stack traces or world-wide object searches.

| Event | Fields in order |
| --- | --- |
| FrameWindow | Mean, estimated p99, maximum in microseconds, number of LateUpdate intervals |
| ClientFps | Mean FPS and 1% low FPS, both in tenths. Absent on dedicated servers |
| UpdateWindow | Same timing fields as FrameWindow for MonoUpdaters.Update |
| LateUpdateWindow | Same timing fields as FrameWindow for MonoUpdaters.LateUpdate |
| FixedWindow | Same timing fields as FrameWindow, from Valheim's MonoUpdaters.FixedUpdate entry through the post-physics coroutine |
| ScriptWindow | Same timing fields for MonoUpdaters.FixedUpdate alone |
| FixedTailWindow | Same timing fields for the interval after MonoUpdaters up to the coroutine. Includes physics and other callbacks |
| PhysicsWindow | Same timing fields for positive native Physics.Simulate marker samples per frame, when exposed by Unity |
| RuntimeMemory | Mono used KiB, Unity allocated KiB, Unity reserved KiB, generation-zero collections since the previous snapshot report |
| RuntimeGc | Generation-zero, generation-one and generation-two collection deltas since the previous report, and total Mono heap KiB. Unsupported generations on Boehm GC report -1 |
| RuntimeWorld | Registered characters including players, instantiated network objects, known ZDOs, loaded zones. Unavailable counts use -1 |
| RuntimeNetQuality | Game-reported local and remote connection quality in tenths of percent (0 to 1000, or -1 when no peers are connected or the transport does not expose quality stats) |
| RuntimeNetwork | Game-reported ping in ms, outgoing and incoming bytes/s, peers. Host rates are totals and host ping is averaged over ready peers. Zero can mean unavailable |
| WorldSave | Combined preparation and worker ms, preparation ms, worker ms. Completion is not a success signal |
| ZoneSpawnTiming | Mean, peak and >5 ms counts for completed ZoneSystem.SpawnZone calls that generated a new zone |
| RuntimeSpike | Frame and longest observed fixed interval in microseconds, change in Mono KiB and instance count since the oldest available snapshot |
| SpikeContext | Actual lookback in ms, collection delta, ping ms, current character count |
| SpikePhase | Worst MonoUpdaters.Update, MonoUpdaters.LateUpdate and MonoUpdaters.FixedUpdate durations in microseconds on the spike frame, plus loaded or newly generated zone delta over the lookback |
| SamplerFailure | Stage 1 for recorder setup, 2 for release, 3 for a LateUpdate sampler fault, 4 for a physics marker read failure, 5 for a post-physics coroutine fault, 6 for a FixedUpdate timing fault, or 7 for isolated zone reflection failure. Stages 4 and 7 disable only the affected metric for that session. |

FPS uses the reciprocal of mean frame duration. The 1% low uses the reciprocal
of the mean duration of the slowest 1% of intervals, rounded up to a whole
sample. The percentile and tail estimates use 250 µs buckets, with the mean
of the overflow bucket for samples at or above 250 ms. Peak duration is stored
separately. Do not add percentiles. Unity allocator totals describe engine
allocations and may overlap other counters. They do not measure total OS memory
or GPU memory.

A 100 ms frame or 20 ms fixed interval records three spike events
(`RuntimeSpike`, `SpikeContext` and `SpikePhase`) at most once per 15 seconds. The history contains numeric values only. The existing
feature timers remain available in the same files, including map, chest, slot,
camera, combat, planting, crafting and boat recovery work.

## Isolated server check

A private Windows dedicated server recorded 3,000 fixed intervals in a minute.
The test world generated locations during the run. A save measured 15 ms of
preparation and 38 ms on the worker, including the game's 36 ms write phase.
This build supplied no native physics marker, so the fixed-tail interval was
available and PhysicsWindow was absent.

A synthetic minute of 3,600 frame observations and 3,000 fixed samples on that
server took 0.84 ms of main-thread sampling work. This microbenchmark excludes
background I/O, network transport, native recorder cost and engine scheduling.
The target of less than 0.5% additional process CPU still needs matched gameplay
runs with sampling enabled and disabled. Client frame distributions and peer
routing were exercised in automated fixtures. Two-player gameplay and long
memory trends remain unmeasured.
