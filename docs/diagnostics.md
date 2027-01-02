# Valheim QoL diagnostics

The same DLL runs on the dedicated server and each client. The host receives
numeric events from this plugin over the existing game connection. This also
applies to compatible open player-hosted worlds. Tell players before they join.
There is no external collector, FTP client or password in the mod.

## Controls

Edit `BepInEx/config/avidianity.ValheimQoL.cfg` and restart that process.
These options are independent of the gameplay compatibility settings.

| Diagnostics setting | Default | Effect |
| --- | --- | --- |
| Level | Info | Off, Error, Warning, Info or Debug. Both sender and receiver apply their own threshold. |
| Centralized | true | Set false on either side to keep that client's events local. On the host this stops collection from everyone. |
| UploadSeconds | 30 | Normal batch interval, 2 to 300 seconds. Errors and full batches request earlier delivery. |
| SummarySeconds | 60 | Aggregate mod counters, feature timings and session health every 10 to 600 seconds. |
| PerformanceSamples | true | [Runtime performance](performance.md) summaries every 60 seconds at Info or Debug. Independent of SummarySeconds. |
| RetentionDays | 14 | Keep 1 to 365 UTC dates, including today. |
| MaxStorageMB | 256 | Per installation budget in MiB, 1 to 4096. Oldest UTC dates and rotated segments go first while protecting active streams. |
| CameraSamples | true | First-person frame samples every ten seconds and on exit, including the separate BepInEx log. |

Level Off disables structured logging. Normal BepInEx and game messages have
separate controls. A successful matching feature handshake and server offer
are required for uploads. With all eleven shared features disabled the server
still exchanges compatibility info with matching plugin peers while allowing
vanilla and mismatched clients to join; set `Centralized = false` to disable
uploads. The client never backfills local history. No chat, player names,
Steam IDs, map coordinates, labels, raw packets, paths or exception text are
fields in this diagnostic protocol. Regular game logs and save data can contain
personal information. Treat client reports as untrusted and restrict log access.

## Read the files

On the server browse to `BepInEx/logs/ValheimQoL/YYYY-MM-DD/` using your
host's file manager or file transfer access. Use the UTC date.

* `summary.json` covers the latest process on that date, and
  `summary.<session>.json` preserves each process's immutable per-session totals
  across same-day restarts. Severity totals count rows. Event totals sum the
  count field in its original units. `dropped` counts local writer losses and
  `evicted` counts non-expired files deleted under storage pressure. Rotating a
  file does not reset totals.
* `server.jsonl` contains dedicated host events. `player-01.jsonl` and subsequent
  files contain client reports. Numbers identify connections within a process.
  Reconnecting gets a new number. After restart filter by the random session
  field because files append and numbers can repeat. Before the first append to
  an existing stream, the writer checks for a missing trailing newline so
  crash-truncated lines cannot corrupt the next row.
* `local.jsonl` on each gaming PC contains its own events, including solo play.
  A player-hosted game also uses this name for its host stream.

Each row is one JSON object. `utc` on the server is receipt time for uploads;
`age` records milliseconds elapsed between client event creation and upload
send (`0` for local/server rows), and `seq` is a 1-based monotonic upload
sequence per connection (`0` for local/server rows) for gap detection. Peer 0 is
the dedicated server, -1 the local game. The event determines the meaning of a
through d. Unused fields are zero. Count defaults to one. Timings report sample
count, mean microseconds in a, maximum in b and samples over 5 ms in c. Tally
events flush four outcome buckets in a through d every summary interval. Pin
turnaround includes batching and server saves.

| Event | Values in order |
| --- | --- |
| Startup | Configured feature bits added together for slots 1, planting 2, map 4, chest building 8, first person 16, build camera 32, chest crafting 64, vertical melee 128, quick deposit 256, cart handling 512, boat handling 1024, action speed 2048, chest planting 4096, recoverable arrows 8192, expanded bow aim 16384, responsive block 32768, inventory deposit 65536, mass harvest 131072, neck drop boost 262144 and sleep progress 524288 |
| SessionStart, SessionEnd | Role (solo 0, host 1, client 2), feature bits |
| SessionHealth | Managed heap MiB, cumulative generation-zero collections |
| PeerJoined, PeerLeft | Connection number |
| UploadReceived | Connection number, accepted records written, records filtered by server level or rejected by writer (remote writer rejections also increment `summary.dropped` and `DiagnosticsDropped`) |
| UploadSent, UploadDropped, DiagnosticsDropped | Records sent, discarded on transport or suppressed locally, respectively |
| PacketRejected | Connection number, reason (malformed 1, rate limit 2) |
| DiagnosticConnectionFailure | Local failure during registration 1, server offer 2 or client acceptance 3 |
| SlotSave, SlotRestore | Backpack stacks, extra stacks, backpack units, extra units |
| SlotRejected | Stage (decode 1, load 2, validate 3), expected stacks, loaded stacks |
| SlotBackup, SlotLayoutFallback | Recovered stacks or fallback type (resize 1, navigation 2) |
| InventoryTake | Source units before and after, backpack units before and after |
| InventoryDeath | Player stacks before and after, units before and after |
| InventoryIntegrity | Phase (save 1, restore 2, transfer 3, death 4), flags (invalid stack 1, bounds 2, overlap 4, quantities 8), units before and after |
| InventoryFailure | Phase as above |
| GraveFit | Result (no space 0, fits 1, overweight 2), bag stacks, grave stacks, slots enabled |
| FirstPerson | Enabled 1 or disabled 0, exit reason (0 toggle, 1 build camera, 2 unavailable or missing eye, 3 camera path bypassed, 4 missing visual, 5 camera destroy, 6 feature disabled), 0, hidden renderer count |
| BuildCamera | Enabled 1 or disabled 0, automatic exit 1, exit reason (0 toggle, 1–5 automatic exit cause), peak travel distance in cm |
| CameraFrames | Frames, mean and peak frame microseconds, frames over 50 ms |
| CameraClip | Near plane in millimetres, changes, hidden renderer count (Debug) |
| PlantRecipes | Registered recipes |
| PatchUprooted, UprootDenied | Mushroom patches removed and removal attempts denied by owner checks |
| BerryPlanted, BerryRestored | Newly planted berry bushes tagged for 150-minute regrowth and restored on load |
| PlantPaid | Cultivator placements charged to nearby storage |
| BuildFailure, ChestMismatch | Failure stage (planning 1, placement 2) or requested and observed debit |
| CraftPaid, CraftMissing, CraftWaiting | Crafts charged to storage, attempts missing materials, attempts waiting for ownership |
| CraftFailure, CraftTiming | Exceptions during crafting and duration of station completion attempts |
| RepairAll | Items repaired, worn items considered, skipped items, status (0 ok, 1 unusable station, 2 none worn, 3 partial) |
| RepairFailure | Button setup or display 1, repair action 2 |
| QuickDeposit | Target (stationary storage 0, machine 1, cart or sled 2, boat hold 3), number of items moved, remaining eligible stacks, reason (0 ok, 1 no match, 2 full, 3 protected, 4 incompatible provenance) |
| ChestStored, FuelLoaded, InputLoaded | Total units deposited into chests, machine fuel and machine inputs respectively |
| ChestRefuel, RefuelRejected | Chest fuel accepted by fires and lights, and rejected units returned to storage |
| DepositBlocked, DepositWaiting, DepositCancelled | Access unavailable, ownership or inventory refresh pending, pending cancelled (reason 1 hover lost, 2 timeout, 3 target changed, 4 target destroyed, 5 inventory cancel) |
| DepositTiming, DepositTimeout | Transfer execution timing excluding waits, count of access timeouts |
| DepositFailure | Unified failure stage (1 deposit exception, 2 machine refund failure, 3 refuel exception), targetKind (stages 1/3; 4 = Tab nearby deposit batch) or requested count (stage 2), accepted count (stage 2) |
| MeleeTiming | Eligible melee direction calculations, including pitch selection |
| MeleeRaised, MeleeLowered, MeleeFallback | Upward and downward corrections, fallback to look direction when camera is missing or raycast buffer fills. These counts do not establish hits. |
| ArrowRecovered, ArrowBroken, ArrowRecoveryFailure | Fired arrows and bolts recovered as world drops, lost on impact, and exceptions during recovery |
| BowAimTiming, BowAimRestored, BowAimSteep, BowAimFailure | Active bow spine-pitch timing, pose restores preventing double-rotation, steep (>45°) facing-locked projectile aims, and exceptions disabling bow pitch on one character |
| BlockRecoveryCancel, BlockUnfreeze, BlockQueueCleared | Attacks cancelled into an immediate block (once per cancelled attack), hitstop freeze frames ended by blocking, and buffered attacks or stale hold-chains cleared when blocking engages |
| CartPopulation, BoatPopulation | Previous and new tracked counts for carts and boats respectively, plus source (0 server, 1 client) |
| CartScanTiming | Time per incremental server discovery step |
| CartStabilized, CartUnsupported | Stock cart setups and skipped setups with incompatible wheel or chassis components |
| CartHitch, CartHandoff | Owner hitch adjustments and transfers from remote simulation to local control |
| CartCoopAssist | Previous hauler count, new hauler count, base cart mass and effective scaled mass when co-op proximity mass scaling changes (rate-limited per cart, settled count flushed after cooldown) |
| CartWheelCorrection | Remote simulation steps that corrected wheel displacement of 10 cm or more |
| CartRecovered | Owner recoveries following a native terrain lift |
| BoatStabilized | Physics steps applying tilt correction beyond 35° |
| BoatCapsized, BoatObstructed, BoatRecovered | Start of inversion (re-armed past upright hysteresis), obstruction reason changes (`1..5`) and unattended 60 s yield (`6`), and successful owner recovery |
| BoatDestroyed | Owner ship destruction: kind (Raft 1, Karve 2, Longship 3, Drakkar 4, other 0), state flags (onboard 1, inverted 2, propulsion active 4, Ashlands boiling effect active 8, blocked 16, failed 32), depth below water in cm and hull speed in cm/s |
| BoatPhysicsFailure | Exception during a physics update. The affected ship falls back to vanilla until reloaded. |
| BoatRecoveryTiming | Duration of each recovery attempt, including deferred attempts. Excludes the initial wait and normal sailing. |
| BoatQueryFull | Attempts deferred because all 128 collision query slots filled. Repeated counts can indicate a crowded dock. |
| ZoneSpawnTiming | Duration of completed ZoneSystem.SpawnZone calls that generated a new zone |
| ActionSpeedMaintained | Local slowdown checks bypassed during eligible actions. A single animation can produce multiple checks. |
| CartSent, CartReceived, CartRendered | Combined cart and boat snapshots submitted per recipient, valid snapshots received, client marker list updates |
| CartExpired, CartInvalid, CartSendFailed | Expired nonempty marker sets, invalid positions or snapshots, failed sends per peer |
| CartFailure | Cart and boat tracking stopped for the session |
| MapOpened, MapBackup | Pixels |
| MapConnected | Subscriber count on host, zero on client |
| MapStopped, MapJournalFailed | Open/load 1 or tick/save 2 respectively |
| MapSaved, MapSaveFailed | Queued pin receipts |
| PinImport | Selected personal pins |
| MapBytesSent, MapBytesReceived | Count in bytes for area, pin and vehicle payloads, excluding RPC framing and control messages |
| RuntimeError | Unity runtime error/assert/exception captured safely via `logMessageReceivedThreaded`: kind (1 Error, 2 Assert, 3 Exception), deterministic FNV-1a message hash, first stack-frame hash, deduplicated repeat count |
| ConfigSnapshot | Effective numeric settings: `ParryWindow * 100`, `BuildRadius * 10`, `UploadSeconds`, packed flags (level bits 0–3, Centralized 16, PerformanceSamples 32, CameraSamples 64) |
| WriterEviction, WriterDrainTimeout | Non-expired log files evicted under storage budget pressure; shutdown drain timeout recorded via marker file and emitted at next startup |
| PlantResult | Cultivator placement outcome: prefab hash, `PlacementStatus`, flags (succeeded 1, mod recipe 2, exception 4), biome |
| MassHarvest | Target prefab hash, harvestable plants requested (capped at 64 per press), radius in tenths of a meter, nearby plants skipped for tar or wards |
| InventoryDeposit | Items moved, chests updated, chests skipped (including timed-out or cancelled), chests that waited for ownership or sync |
| NeckDropBoost | Neck level (1 for zero stars), total tails dropped after scaling, effective boost chance %, effective maximum base roll before scaling |
| SleepProgress | One completed sleep: configured progress credit in seconds (`min(skipped * scale, max)`; when `max < skipped`, world timers still get the vanilla skip with 0 extra rewind), loaded objects actually advanced by this installation, unloaded objects actually advanced (server only, 0 on clients), flags (wild pickables included 1, limited by `SleepProgressMaxSeconds` 2, Forsaken Power cooldown shortened 4, recorded by the server 8) |
| CropHarvest, CropRegrown | Pickable harvest (prefab hash, bonus, minutes since picked, crop tag 0 wild / 1 mushroom / 2 berry / 3 other) and regrowth (prefab hash, elapsed minutes, configured respawn minutes, crop tag) |
| CropStunted | Plant health transition to non-healthy status: prefab hash, `Plant.Status`, age seconds, grow time seconds |
| UprootResult, CropTagFailed | Planted crop uproot outcome (prefab hash, reason 0 ok / 1 not owner / 2 not allowed / 3 remote not cultivator / 4 tag mismatch / 5 missing item or scene, remote flag, refund amount) and failed crop tagging (prefab hash, reason 1 not owner / 2 missing Pickable) |
| ResourceHit | 60-second 4-bucket tally of owner resource hits: rock (a), tree/log (b), other destructible (c), tool too hard (d) |
| ResourceDestroyed | Resource node/area destroyed on owner: prefab hash, hit tool tier, required tier, hit area index (-1 if single-piece) |
| ToolTooWeak, ToolBroken | Owner hit blocked by tool tier (target prefab hash, tool tier, required tier, local attacker flag) and local melee tool reaching 0 durability (item hash, quality, max durability, skill type) |
| PickupBlocked, EncumberedChanged | Manual pickup failed on local player (item hash, stack, empty slots, weight %) and encumbrance transitions (on/off, total weight, max carry weight, empty slots) |
| BlockOutcome | Local `BlockAttack` outcome (1 block, 2 vanilla parry, 3 extended parry, 4 sub-tick parry, 5 guard-break/stagger, 6 failed), block timer ms (-1 sub-tick), incoming damage, flags (`statei` \| afterCancel 256 \| unlockCounter 512) |
| BlockCancelDetail, BlockCancelRejected | Block-cancel execution (kind 1 windup / 2 post-hit / 3 orphaned, cooldown ms, `statei` + fallback/hitstop flags, normalized time permille) and denied cancel edge / cooldown-blocked start (reason 1–6, subflags, `statei`, remaining cooldown ms) |
| CombatStagger, PlayerDeath | Local stagger / parry stagger requests deduplicated per frame (1 local player / 2 parried enemy, flags, HP %, stamina %) and local player deaths (`HitType`, total damage, state flags, biome) |
| BowClothHook, BowShot, BowAimAnomaly | MagicaCloth2 pre-simulation hook status (1 attached, 2 reattached, 3 field missing, 4 missing bones), steep bow shot pitch telemetry (raw deg×10, clamped deg×10, launch deg×10, flags), and unexpected Animator bone-restore anomaly count |
| ArrowSurfaceSummary, MeleeAimSummary | Summary-interval (default 60 s) 4-bucket tallies: arrow outcomes (ground/wood/stone recovered, creature recovered, water recovered, broken) and melee slope swings (bucket A = all eligible swings; overlapping buckets B–D = clamped at 75°, raycast overflow, missing-camera fallback) |
| ActionSpeedMaintained, ActionSlowdownUnknown, CartDetach | Per-invocation slowdown bypass count during eligible actions, deduplicated unknown minor-action animator hashes (`shortNameHash`, `tagHash`, inTransition, next hash), and cart detach incidents (reason, base mass, haulers, speed cm/s) |
| AccessDenied, AccessTimeout | Shared storage/machine/fire/planting access denials (scope 1 build / 2 craft / 3 deposit / 4 fuel / 5 plant, unified reason 1 invalid/unowned / 2 inUse/vehicle / 3 busy/loading/reserved / 4 outOfRange / 5 ward/private / 6 ineligible/notPlaced, target prefab hash, owner state 0 none / 1 local / 2 remote) and pending timeouts (scope 1–5, target prefab hash, waited ms, last state) |
| BuildResult, CraftResult | Chest-assisted hammer placement outcomes (piece hash, outcome 1–6, chests used; cultivator planting reports via `PlantResult`) and crafting outcomes (item hash, quality, batches, result 1–7) |
| ChestSaveFailed, SlotDeferred | Deferred chest save retry failure (chest item count) and dedicated-slot restore skipped on incompatible world or non-standard inventory (reason, stored count) |

Other events count occurrences. MapBacklog counts proposals deferred at the
receipt limit. PinApplied counts accepted edits before disk confirmation.
PinConflict includes stale retries. PinPrivate counts detachments from sharing.
PinRestored counts matching removal retries. ChestDebit counts removal operations.
Inventory checks compare units by category and upgrade level. They can miss
substitutions within a category and level. Frame timings cannot detect visual flashes.

## Check a session

1. Confirm matching versions and look for Handshake, PeerJoined and UploadReceived.
2. With Info enabled, toggle first person twice and save the character. Look for
   FirstPerson and SlotSave in the player file. Add and remove a shared test pin.
   Allow one summary interval plus an upload interval for PinAckTiming and PinApplied.
3. Check warnings, errors and dropped records. Compare the local file if the last
   batch is missing. A disconnect or crash can prevent delivery. Check ordinary
   BepInEx logs for details of a failed patch or an unwritable log directory.
   If a summary update fails, the BepInEx warning is separate from lost rows.
   Check the JSONL streams directly for the latest session.
4. After a deposit, compare QuickDeposit with the unit counters in that player's
   stream after a summary interval. A zero transfer can indicate full storage or
   no matching items. CartSent includes heartbeats, and CartRendered changes
   only when the client updates markers. Host and player totals can overlap.

## Daily log download and bug triage

Download daily UTC log folders from your server (using environment variables or
a local gitignored config file — never store credentials in the mod) and build a
streaming bug-triage report:

```powershell
# Download today's UTC logs via FTP/FTPS (uses VALHEIM_FTP_HOST / USER / PASS)
# and automatically build daily-report.html + daily-report.json
.\tools\DownloadDailyLogs.ps1 -Destination .\logs-archive -UseSsl -GenerateReport

# Or run the streaming report directly on any downloaded UTC day folder
.\tools\DailyLogReport.ps1 -Directory .\logs-archive\2027-01-02 `
    -Format Text -JsonOut .\report.json -HtmlOut .\report.html
```

Direct events are limited to eight per code per second (24 for `ResourceDestroyed`, `CropRegrown`, and `CropStunted`). Client queues hold 256 records with priority retention for errors and warnings, cap routine upload throughput below the server's 1024/min ceiling, retry transient send errors up to three times, send up to 32 records at a time (wire v2 carrying event `age` and strictly increasing per-peer `seq`), and allow up to two final best-effort batches when the upload link is idle. The server accepts at most four packets per second and 1024 records per minute per peer. The background writer holds 4096 records, partitions by record UTC day while enforcing retention against the current UTC date, preserves per-session summaries across restarts, and waits up to two seconds on shutdown. Use one writer per folder. Files rotate at roughly a quarter of the budget. The budget excludes other software's files.
Diagnostics do not replace character and world backups.
