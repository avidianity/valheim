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
| MaxStorageMB | 100 | Per installation budget in MiB, 1 to 2048. Oldest managed files go first. |
| CameraSamples | true | First-person frame samples every ten seconds and on exit, including the separate BepInEx log. |

Level Off disables structured logging. Normal BepInEx and game messages have
separate controls. A successful matching feature handshake and server offer
are required for uploads. With all nine shared features disabled the server
still exchanges compatibility info with matching plugin peers while allowing
vanilla and mismatched clients to join; set `Centralized = false` to disable
uploads. The client never backfills local history. No chat, player names,
Steam IDs, map coordinates, labels, raw packets, paths or exception text are
fields in this diagnostic protocol. Regular game logs and save data can contain
personal information. Treat client reports as untrusted and restrict log access.

## Read the files

On the server browse to `BepInEx/logs/ValheimQoL/YYYY-MM-DD/` using your
host's file manager or file transfer access. Use the UTC date.

* `summary.json` covers the latest process on that date. Severity totals count
  rows. Event totals sum the count field in its original units. Dropped counts
  local writer losses since process start. Rotating a file does not reset totals.
* `server.jsonl` contains dedicated host events. `player-01.jsonl` and subsequent
  files contain client reports. Numbers identify connections within a process.
  Reconnecting gets a new number. After restart filter by the random session
  field because files append and numbers can repeat.
* `local.jsonl` on each gaming PC contains its own events, including solo play.
  A player-hosted game also uses this name for its host stream.

Each row is one JSON object. UTC on the server is receipt time for uploads.
Peer 0 is the dedicated server, -1 the local game. The event determines the
meaning of a through d. Unused fields are zero. Count defaults to one.
Timings report sample count, mean microseconds in a, maximum in b and
samples over 5 ms in c. Pin turnaround includes batching and server saves.

| Event | Values in order |
| --- | --- |
| Startup | Configured feature bits added together for slots 1, planting 2, map 4, chest building 8, first person 16, build camera 32, chest crafting 64, vertical melee 128, quick deposit 256, cart handling 512, boat handling 1024, action speed 2048, chest planting 4096, recoverable arrows 8192, expanded bow aim 16384 and responsive block 32768 |
| SessionStart, SessionEnd | Role (solo 0, host 1, client 2), feature bits |
| SessionHealth | Managed heap MiB, cumulative generation-zero collections |
| PeerJoined, PeerLeft | Connection number |
| UploadReceived | Connection number, records in batch |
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
| FirstPerson, BuildCamera | Enabled 1 or disabled 0, automatic build camera exit 1 |
| CameraFrames | Frames, mean and peak frame microseconds, frames over 50 ms |
| CameraClip | Near plane in millimetres, changes, hidden renderer count (Debug) |
| PlantRecipes | Registered recipes |
| PatchUprooted, UprootDenied | Mushroom patches removed and removal attempts denied by owner checks |
| BerryPlanted, BerryRestored | Newly planted berry bushes tagged for 150-minute regrowth and restored on load |
| PlantPaid | Cultivator placements charged to nearby storage |
| BuildFailure, ChestMismatch | Failure stage (planning 1, placement 2) or requested and observed debit |
| CraftPaid, CraftMissing, CraftWaiting | Crafts charged to storage, attempts missing materials, attempts waiting for ownership |
| CraftFailure, CraftTiming | Exceptions during crafting and duration of station completion attempts |
| RepairAll | Items repaired, worn items considered |
| RepairFailure | Button setup or display 1, repair action 2 |
| QuickDeposit | Target (stationary storage 0, machine 1, cart or sled 2, boat hold 3), number of items moved |
| ChestStored, FuelLoaded, InputLoaded | Total units deposited into chests, machine fuel and machine inputs respectively |
| ChestRefuel, RefuelRejected | Chest fuel accepted by fires and lights, and rejected units returned to storage |
| DepositBlocked, DepositWaiting, DepositCancelled | Access unavailable, ownership or inventory refresh pending, pending target changed or lost |
| DepositTiming, DepositTimeout | Transfer execution timing excluding waits, count of access timeouts |
| DepositFailure | Requested and accepted counts on refund, zeros on exception |
| MeleeTiming | Eligible melee direction calculations, including pitch selection |
| MeleeRaised, MeleeLowered, MeleeFallback | Upward and downward corrections, fallback to look direction when camera is missing or raycast buffer fills. These counts do not establish hits. |
| ArrowRecovered, ArrowBroken, ArrowRecoveryFailure | Fired arrows and bolts recovered as world drops, lost on impact, and exceptions during recovery |
| BowAimTiming, BowAimRestored, BowAimSteep, BowAimFailure | Active bow spine-pitch timing, pose restores preventing double-rotation, steep (>45°) facing-locked projectile aims, and exceptions disabling bow pitch on one character |
| BlockRecoveryCancel, BlockUnfreeze, BlockQueueCleared | Attacks cancelled into an immediate block (once per cancelled attack), hitstop freeze frames ended by blocking, and buffered attacks or stale hold-chains cleared when blocking engages |
| CartPopulation, BoatPopulation | Previous and new tracked counts for carts and boats respectively, including initial discovery |
| CartScanTiming | Time per incremental server discovery step |
| CartStabilized, CartUnsupported | Stock cart setups and skipped setups with incompatible wheel or chassis components |
| CartHitch, CartHandoff | Owner hitch adjustments and transfers from remote simulation to local control |
| CartCoopAssist | Previous hauler count, new hauler count and base cart mass when co-op proximity mass scaling changes (rate-limited per cart) |
| CartWheelCorrection | Remote simulation steps that corrected wheel displacement of 10 cm or more |
| CartRecovered | Owner recoveries following a native terrain lift |
| BoatStabilized | Physics steps applying tilt correction beyond 35° |
| BoatCapsized, BoatObstructed, BoatRecovered | Start of inversion, first deferred attempt per incident and successful owner recovery |
| BoatDestroyed | Owner ship destruction: kind (Raft 1, Karve 2, Longship 3, Drakkar 4, other 0), state flags (onboard 1, inverted 2, moving 4, Ashlands boiling damage 8), depth below water in cm and hull speed in cm/s |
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

Direct events are limited to eight per code per second. Client queues hold 128
records, send up to 32 at a time and allow up to two final best-effort batches
when the upload link is idle. The server accepts at most two packets per second
and 512 records per minute per peer. The background writer holds 4096 records
and waits up to two seconds on shutdown. Use one writer per folder.
Files rotate at roughly a quarter of the budget. The budget excludes other
software's files. Diagnostics do not replace character and world backups.
