# Valheim QoL

Experimental C# plugin for BepInEx 5 and Harmony. Build with `.\build.cmd` on
64-bit Windows using .NET Framework 4.8. Set `VALHEIM_DIR` to your Valheim
directory if Steam is installed outside the default location. The project
references your installed game and BepInEx assemblies. The only file to deploy
is `artifacts\ValheimQoL.dll`.

## Refuel from chests

Use **E** as usual on player-built torches, braziers and fires. If your pack
has no matching fuel, each refill takes one item from a closed, accessible
public chest in a workbench area shared by you and the chest. This uses
`[Building] UseWorkbenchChests`. A Standing Wood Torch takes Resin and a
campfire takes Wood. Lights with an on/off switch keep their normal controls.
Keep aiming at the fire while waiting for multiplayer access. Looking away
cancels the request. The mod never refuels unattended fires.

## Quick deposit

Aim at a chest, pot, gift box, cart, sled or boat storage hatch and tap **F**
to transfer as many matching unequipped items as fit (the same item rules as
Valheim's native Place Stacks button, including materials, consumables, trophies,
boss items like Ancient Seeds, fish and spare stacks). Cart and sled handles work too.
Unhitch the cart or release the helm first. Only player-built storage is eligible.
Put one of each desired item in empty storage first. Equipped items, sheathed
hand items, mid-equip actions and dedicated slots (gear, food and ammo slots)
stay with you. The chest must be closed and accessible. Keep looking at the
target during a multiplayer handoff. Brief hover flickers (up to 0.3 s) and
attacks or dodges preserve the pending request until timeout; opening a menu or
looking away longer cancels it.

At a kiln, smelter, blast furnace, windmill or other processor, aim at the input
you want to fill and tap **F**. Fuel and inputs are separate. Machines take
accepted unequipped inputs from your regular backpack in recipe order until full.
Kilns can consume valuable wood types too. Unhitch a battering ram before filling it.
Away from storage, machines and ready harvestable plants F still activates your Forsaken power. Change
`[Interaction] DepositKey` to another Unity key or `None` to disable it.

## Inventory deposit and mass harvest

Both actions use `DepositKey` (**F** by default) and are enabled by default
under `[Interaction]`.

- `InventoryDeposit`: Open your inventory with **Tab** and press **F** to move
  matching backpack items (sparing your hotbar, equipped gear and dedicated
  slots) into nearby public chests. `InventoryDepositRange` sets the horizontal
  search radius (default 20 m, range 4–40 m).
- `MassHarvest`: Aim at a ready crop, berry bush, mushroom, herb or vineberry
  and press **F** to harvest up to 64 nearby plants per press.
  `MassHarvestRange` sets the horizontal radius around the target (default 6 m,
  range 2–15 m, within ±3 m vertically). `MassHarvestSameTypeOnly` defaults to `true`. Set it to
  `false` to include harvestable plants that yield different items.

## Neck tails

`[Gameplay] NeckDropBoost` defaults to `true`. Match it on the server and
all clients. A zero-star Neck drops 1–2 base tails (100% chance) before
star multipliers and world resource rate scaling apply. Trophy odds stay
unchanged.

## Sleep progress

`[Gameplay] SleepProgress` defaults to `true`. Match it on the server and all
clients. When everyone sleeps through the night, farms and machines move
forward by more time than the night itself. Morning still comes at its normal
time, because the world clock never changes.

| Setting | Default | Effect |
| --- | --- | --- |
| `SleepProgressScale` | 3 | Multiplies the skipped time, 1 to 10. The server's value applies to everyone. |
| `SleepProgressMaxSeconds` | 1800 | Most progress one sleep can give, 540 to 7200 seconds. The server's value applies to everyone. |
| `SleepProgressWildPickables` | `false` | Also regrows wild bushes and mushrooms. The server's value applies to everyone. |
| `SleepProgressGuardianPower` | `true` | Shortens Forsaken Power cooldown for players who slept in bed. The server setting enables it; clients can opt out locally. |

- Progress covers crops, saplings, vines and vineberries, planted pickables,
  beehives, fermenters, smelters, kilns and similar machines, sap collectors,
  ancient roots, eggs, young animals and pregnancies, both near players
  (including outer loaded sectors beyond 96 m) and far away.
- Taming and breeding move forward only near players, and only for as long as
  the animal's (and partner's) meal lasts, consuming that meal time so one meal
  cannot be counted twice. Alerted animals make no progress.
- Machines use their normal fuel and ore, and sap collectors cap each bulk
  production tick to remaining capacity and strictly drainable root sap (with
  same-peer coordination for shared remote roots). Cold eggs, uncovered
  fermenters (including unloaded barrels last recorded uncovered) and blocked
  beehives wait, as they do in the normal game.
- Beehives and sap collectors keep the time left over after each unit while
  below capacity, and discard excess time once full. This applies all day while
  the feature is on.
- Age-based timers (crops, fermenters, pickables, vines, young animals, eggs
  and pregnancies) started mid-sleep earn bonus proportional to the remaining
  portion of the night; periodic machines and collectors receive full extra
  credit.
- Food, rested time, fires, cooking stations, dropped items, raids, creature
  spawns, building decay and ward shields keep their normal time.
- Ownership migration occurring right during wake-up is guarded on a
  best-effort basis by a per-sleep ZDO stamp.
- The `sleep` console command does not count as sleeping.

## Cart handling

`[Carts] ImprovedHandling` defaults to `true`. Match this setting on the server
and all clients, then restart. Set it to `false` everywhere to restore stock
handling without losing cart markers.

The stock cart has a firmer hitch, a 12 cm lower center of mass and more
angular damping. The wheels follow remote carts and inherit chassis motion
when simulation ownership transfers. If Valheim lifts a buried cart, the
wheels move with it. The game still decides when to recover the cart.
Cargo mass, damage rules and hitch break force are unchanged when hauling solo.
When teammates stay in close proximity (1.15–3 m) of a hitched cart, the
effective cart mass is divided by the total number of players helping
(2 players = 50%, 3 players = 33%, 4 players = 25%).

Design references include [Tenemo's hitch and wheel fixes](https://github.com/Tenemo/valheim-epicloot-progression-fix/tree/master/movement)
and [Passenger Cart](https://github.com/bobisme/valheim-mods/tree/main/mods/PassengerCart).
Our implementation keeps the wheels dynamic and uses the stock cart's mass and joints.

## Boat handling

`[Boats] ImprovedHandling` defaults to `true`. Match the setting on the server
and both clients. The Raft, Karve, Longship and Drakkar get progressively
stronger righting forces when the deck tilts more than 35 degrees. At smaller
angles Valheim handles movement normally.

After three seconds upside down, an empty boat tries to right itself in place
with the same heading. It stops sailing and can rise up to 1.25 m. The hull
and cargo remain the same objects. Only the network owner applies corrections.

**If your boat stays overturned, step clear.** The mod waits while anyone is
on board, water data is unavailable or the hull and mast lack clearance.
It retries once per second. A boat pinned under a dock may need you to clear
the obstruction. Upside-down damage pauses during recovery, and yields back to
vanilla damage if an unattended boat remains obstructed for 60 seconds. Enemies,
collisions, water impacts and Ashlands damage can still destroy the boat.
This feature does not anchor boats or change sailing speed settings.
See the [boat physics test results and limitations](docs/boat-physics.md).

## Cart and boat tracking

![Black and white cart marker](docs/cart-icon.png)
![Black and white boat marker](docs/boat-icon.png)

Carts and boats appear on the minimap and world map. A sailboat marks a Raft,
Karve, Longship or Drakkar. Both icons shrink as you zoom out. These markers
follow vehicles without saving personal pins. Tracking works in solo worlds
and for shared map subscribers in multiplayer, including distant vehicles.

The server discovers vehicles in batches, waiting fifteen seconds between scan
cycles. It checks movement and removals about once a second and refreshes
stationary markers every ten seconds. Clients hide markers after 30 seconds
without a valid update. The limits are 512 carts and 512 boats per world.

## Shared map

Install 0.5.8 on the server and both clients. Match `[Map] SharedMap = true`
in `BepInEx/config/avidianity.ValheimQoL.cfg`. Dedicated servers and open
multiplayer worlds share a map. Closed solo worlds keep their normal map.
Everyone in a shared world can edit its markers.

* Personal exploration in this world uploads on join. Enable shared map data
  in the map screen to see teammates' discoveries. Rejoin to catch up.
* New manual pins are shared. Start the label with `!` to keep it private.
  Escape cancels a new draft. Press Enter to confirm a blank label.
  On the full map click **Share personal pins** and click again within eight
  seconds to share existing manual markers. The button disappears when no
  eligible pins remain. Automatic markers, other players' pins and names
  beginning with `!` are excluded. Exact matches already received from the
  server are merged. A queued marker stays locally saved until acknowledged.
  Claiming a legacy cartography marker keeps it out of bulk sharing. It may
  appear unclaimed again after reload. Older saves that already lost both the
  owner and author cannot distinguish those markers from your own.
* Click to check, right-click to remove, or Shift + left-click to rename
  and press Enter. A rename starting with `!` removes the public marker and
  keeps a personal copy. Others may already have seen its previous name.
  If you disconnect before a removal is confirmed, reconnect with the same
  character on the same computer. The client retries only if the public pin
  still matches its previous state or your outstanding edit. A teammate's
  conflicting edit wins. The old marker may remain visible until confirmation.
  Names longer than 64 characters or containing angle brackets stay local.
* The first accepted edit wins when players change the same revision.
  Stale edits cannot resurrect deleted pins.

Pending removals use a local `<world UID>.<player ID>.removals` file in
`BepInEx/config/ValheimQoL`. It stores IDs and fingerprints of public marker
states. Keep it out of client sync. A disk write failure can prevent recovery
after disconnect. Closed solo worlds use the game's normal cartography rules.

Back up `BepInEx/config/ValheimQoL/<world UID>.map` and its `.bak` with the
world. Pin edits are saved in batches before the server acknowledges them.
Exploration saves approximately every 15 seconds, on world saves and at
shutdown. A crash can lose recent exploration. Restoring a world does not roll
back this file automatically. The limit is 4096 active pins and 65536 total
records including deletions.

Run `tests/map.ps1` after building to check packets, simulated peers, edit
conflicts and disk recovery. Verify two connected clients, private markers,
a late join, server restart and world switching before live deployment.
[ServerSideMap](https://github.com/Mydayyy/Valheim-ServerSideMap) informed
the chunked map transfer and server-managed pins.

## Movement during actions

Keep jogging or sprinting while opening doors, picking up items, eating,
or switching weapons and armor. This applies to the local player's shared
interaction animation, so other uses of that animation also keep their speed.
Action durations, intentional walking, stamina costs, encumbrance and equipped
item speed modifiers still apply. Set `[Movement] RemoveActionSlowdown = false`
and restart the client to restore the original movement rules.

## Melee on slopes

Aim the crosshair to tilt a melee swing up to 75 degrees uphill or downhill.
The local player keeps the normal facing direction, swing origin, reach,
damage and collision checks. The character animation may still look level.
Throws, area attacks, full spins, mining and harvesting keep their usual aim.
Set `[Combat] VerticalMelee = false` and restart the client to disable it.

The implementation uses the game's melee direction hook. References include
[Digitalroot's patch](https://github.com/Digitalroot-Valheim/Digitalroot.Valheim.SlopeCombatFix/blob/main/src/Digitalroot.SlopeCombatAssistance/Patch.cs),
[SlopeCombat](https://github.com/mugshot-source/SlopeCombat/blob/main/HitboxFix/HitboxFix.cs)
and [FreeAngleMelee](https://thunderstore.io/c/valheim/p/AreaZ/FreeAngleMelee/).

## Expanded bow aim and animation

Set `[Combat] ExpandedBowAim = true` (default) to let the bow-drawing torso
animation pitch smoothly up to 80 degrees upward or downward (instead of
stopping at Valheim's ~35–45 degree LookAt IK clamp) while holding the pose
briefly through arrow release in third-person and for remote teammates.
Projectiles that lock to character facing with vertical aim also preserve up to
85 degrees of vertical elevation (reduced by any launch angle) instead of
capping at 45 degrees in both third-person and first-person views.

## Responsive blocking and parry window

Set `[Combat] ResponsiveBlock = true` (default) to remove the animation lock-out
delay when blocking mid-swing or after an attack, and tune `[Combat] ParryWindow`
(default `0.35` seconds, range `0.25` to `0.60`, vanilla `0.25`):

- Pressing Block during a non-looping melee, area, or single-burst projectile
  attack (either wind-up or post-hit recovery, excluding bow draw and fishing
  casts) immediately aborts the swing, turns off weapon trails, ends hitstop
  freeze-frames, and crossfades the animator straight into the weapon's blocking
  pose in 40 ms so your shield visually raises, movement/turn speed restore, and
  the parry window starts right away.
- Cancelling during wind-up suppresses the attack's hit so no damage lands;
  cancelling after a hit suppresses any remaining multi-hit triggers and keeps
  the remaining vanilla swing cadence before the next swing so block-cancelling
  cannot be used to swing faster than vanilla. Blocking or parrying a real
  incoming hit immediately unlocks your counter-attack.
- Engaging Block clears previously buffered attack inputs and suppresses stale
  hold-chaining so an earlier click won't swing instead of raising your shield,
  while preserving Toggle Block combos and fresh counter-attack clicks.
- `[Combat] ParryWindow` widens the timed parry window (default `0.35s` vs
  vanilla `0.25s`). When `ResponsiveBlock` is enabled or `ParryWindow` is above
  `0.25s`, it also fixes vanilla's sub-20 ms tick boundary where a frame-perfect
  block before `UpdateBlock` ran counted as a normal block.

## Recoverable arrows and bolts

Set `[Combat] RecoverableArrows = true` (default) on the server and all clients.
Fired arrows and crossbow bolts have a surface-dependent chance to drop back as
a collectible item at the impact point:

| Surface | Recovery chance |
| --- | --- |
| Soil / terrain ground | 90% |
| Wood structures, trees, logs | 80% |
| Creatures | 60% |
| Shallow water (wading depth, ≤ 1.5 m) | 50% |
| Stone, metal, and other hard surfaces | 25% |
| Fire arrows, deep water, tar, lava, archery targets, shield domes | 0% |

Only the local shooter's primary arrow or bolt is tracked (at most one drop per
consumed ammo). Enemy archers, ballistas, thrown spears, fishing bait, bombs,
and magic staffs are excluded. Pass-through hits on teammates or dodging
targets do not prematurely consume recovery tracking.

## Repair all

At a station that supports repairs, the original hammer repairs one item.
Click the second hammer directly below it to repair every eligible item you
carry, including equipped gear. The new button follows the original button's
enabled state. It uses the station's level and repair rules, awards the normal
crafting skill per item and shows one total. It never repairs chest contents.

## Crafting from nearby storage

Set `[Crafting] UseStationChests = true` (default) on all peers. Open a
workbench, forge, cauldron or another station with the normal crafting menu.
Recipes and upgrades can draw from public player-built storage within 20 metres
of that station, or its build radius if larger. Distance is horizontal.
No separate workbench is needed. Open, private and ward-restricted storage
is excluded. Stay within interaction distance while crafting.

Hover over a recipe ingredient to see the carried amount, nearby chest
amount and combined total. The hammer and crafting menus refresh when chest changes arrive. Periodic
scans also cover movement and changes to station range. At completion the mod
checks the materials again and charges chests only for the shortfall after
carried materials. Alternative ingredients follow the game's recipe order
and quality selection. If another player owns a needed chest, the crafting
bar waits up to two seconds for access and rechecks supplies every quarter
second. A retry stops if the selected ingredient, grade or cost changes.
Cancel or close the menu to stop waiting. If access times out, try
again. Station level, discovery, output space and normal upgrade
rules still apply. Hand crafting and feeding machines stay unchanged; planting
has its own `[Cultivator] UseNearbyChests` setting.

Before deploying, try a batch and an upgrade on a test server. Split the
ingredients between two chests and a backpack. Check the exact totals after
success, cancellation, losing access and two players using the last stack.

## Building from workbench chests

Set `[Building] UseWorkbenchChests = true` (default) on the server and both
clients. The hammer uses your backpack first. It can take the remainder
from public player-built chests when you and the chest are inside the same
workbench's build radius. Overlapping workbenches count. The camera position
doesn't affect range. Wards still apply. Open chests, personal chests, carts,
boats and graves are excluded. Station crafting has its own setting.

The preview refreshes every 0.3 seconds. Placement rechecks inventory and access.
If a chest is still syncing after someone closes it, the hammer skips it until
Valheim refreshes its contents. This usually takes about a second. Retry the
placement if the other chests didn't contain enough materials.
If another client owns a needed chest, wait for access and click again.
If two builders need the same chests, the lower network peer ID gets priority
for up to 1.5 seconds. This rule covers building and crafting requests. A rejected
placement spends nothing. Test simultaneous builds and ownership
transfer with two clients before deploying to a valued world.

Behavior references include [AzuCraftyBoxes](https://thunderstore.io/c/valheim/p/Azumatt/AzuCraftyBoxes/)
for container access and [ServerSideMap](https://github.com/Mydayyy/Valheim-ServerSideMap)
for map synchronization.

## Camera controls

Building starts with the stock camera. Press **B** while building to enter
build camera mode. Press **B** again or leave build mode to return. The mode
is never saved. Keep `BuildCamera = true` to allow the shortcut.

| Action | Default |
| --- | --- |
| Toggle build camera with a placement tool equipped | B |
| Move camera | Movement keys or left stick |
| Ascend / descend | Jump / crouch |
| Move faster | Hold run |
| Toggle first person | F6 |

The build camera pauses first person and leaves the character in place.
Unequip the tool or toggle again to return. Camera travel defaults to 10 m
from the player. Normal placement distance, resources and ward checks remain
in effect. First person follows the animated head with a fixed 17 cm near plane.
The body mesh stays visible, including the hands and arms. Only renderers
attached to the local helmet socket are hidden. Leaving first person restores
the previous clipping distance and shadow settings.

Edit the generated `[Camera]` settings in `BepInEx/config/avidianity.ValheimQoL.cfg`
and restart. Each player can choose their own `BuildKey`, `FirstPersonKey`,
`BuildRadius` (1 to 20 m), `BuildCamera` and `FirstPerson` settings.
Use different keys. In debug mode Valheim reserves B for free building.
Choose a different BuildKey before testing the build camera in debug mode. Avoid running other camera mods simultaneously.

Control and behavior references were [Build Camera](https://github.com/gittywithexcitement/ValheimBuildCamera)
and [FirstPersonMode](https://github.com/AzumattDev/FirstPersonMode).
The latter's [camera placement](https://github.com/AzumattDev/FirstPersonMode/blob/9d8574b9fd032e64807ab63bdcd4aa10fc641f60/Util/Util.cs#L140-L165)
and [visibility patches](https://github.com/AzumattDev/FirstPersonMode/blob/9d8574b9fd032e64807ab63bdcd4aa10fc641f60/Patches.cs#L50-L115)
informed our head tracking and local equipment handling.
Both features are implemented independently in this project.

### Dedicated server and local diagnostics

Version 0.5.8 records frame, Update, LateUpdate and fixed-step distributions,
client FPS and 1% lows, memory, GC activity, network quality and rates, loaded
world counts, zone generation, server save timings, Unity runtime error hashes,
startup config snapshots, and structured gameplay telemetry across combat,
farming, mining/gathering, building, crafting, storage, vehicles and cameras.
The sampler keeps twelve snapshots and uses the existing rotating logs. Set
`[Diagnostics] PerformanceSamples = false` to disable performance sampling.
See [performance reports](docs/performance.md) for the reader and benchmarks,
and [diagnostics](docs/diagnostics.md) for controls, wire v2 limits, event
definitions, and daily download/triage scripts (`tools/DownloadDailyLogs.ps1`
and `tools/DailyLogReport.ps1`).

By default a compatible multiplayer host receives numeric mod events from
connected clients. Tell players before joining. Set `Centralized = false` under
`[Diagnostics]` and restart for local-only logging. Set `Level = Off` to disable
structured logs. See [diagnostics](docs/diagnostics.md) for controls, limits
and event definitions.

Open `BepInEx/logs/ValheimQoL/YYYY-MM-DD/summary.json` on the server,
then inspect `server.jsonl` and `player-01.jsonl` etc. Each client also keeps
`local.jsonl` on its own machine. Folders use UTC dates.

Check `BepInEx/LogOutput.log` for Valheim QoL startup, camera transitions and
first-person timing. With `[Diagnostics] CameraSamples = true`, a summary is
logged every 10 seconds of first person and on exit. It includes average and
peak frame time, frames over 50 ms, near clip changes and hidden renderer count.
These counters measure frame timing and camera state. They cannot detect pixel
flashes. Set CameraSamples to false and restart to disable summaries.
The plugin sends no external telemetry. Check Unity's Player.log for planting,
slot recovery and handshake warnings.

## Cultivator

The `[Cultivator]` setting `Planting` is enabled by default. Both players and
the server must agree on it. Extra recipes register at player spawn in solo
and compatible multiplayer worlds. Joining an unmodded server does not teach
new custom recipes. Existing recipe history is preserved.

Set `[Cultivator] UseNearbyChests = true` (default) on the server and all
clients to plant vanilla crops and custom cultivator recipes using seeds or
materials from closed, accessible public player-built chests within 20 metres
horizontally of the player. No workbench is required. Backpack materials are
consumed first, and only the shortfall is taken from nearby chests after a
placement succeeds. Naturally generated loot chests, private chests, open
chests, carts, boats, graves and ward-restricted chests are excluded. If
another player owns a needed chest, the mod requests ownership and cancels the
placement without spending anything; click again once access transfers.

The plugin defines 27 recipes based on the feature list of
[Plant Everything](https://thunderstore.io/c/valheim/p/Advize/PlantEverything/).
Only persistent prefabs with a usable resource icon are registered. Check
the BepInEx log for the actual recipe count after joining a world.

| Group | Cost per placement |
| --- | --- |
| Raspberry, blueberry, cloudberry, lingonberry | 5 matching berries |
| Red, yellow and blue mushrooms | 3 matching mushrooms |
| Thistle, dandelion, smoke puff, fiddlehead | 5 matching harvest items |
| Small trees, bushes, shrubs, fern and vines | Seeds, cones or wood as shown in the recipe |
| Autumn birch, ancient tree, Yggdrasil shoot, scorched tree | 2 birch seeds or 20 of the matching wood |

New mushroom patches keep a small gold ring on the ground even after picking.
Keep patch centers at least half a meter apart. When the mushroom appears,
press **E** to pick it. The first harvest and each regrowth take 60 minutes
of world time. Wild
mushrooms and older unmarked patches keep their original timing because
older saves do not record which mushrooms were planted.

Newly planted berry bushes (raspberry, blueberry, cloudberry and lingonberry)
enforce 1 m spacing, start growing immediately on placement, and regrow in 150
minutes instead of the vanilla 300 minutes. Other planted pickables (thistle,
dandelion, smoke puff and fiddlehead) enforce 0.5 m spacing and keep their
vanilla respawn time. Wild plants and older unmarked bushes keep their original
timing and cannot be uprooted.

With a cultivator equipped, aim at a planted mushroom patch (inside the gold
ring), berry bush or other planted pickable and press Remove (middle mouse by
default) to uproot it, even between harvests. Three matching mushrooms or five
matching berries/pickables drop on the ground. Ward and building restrictions
still apply.

Harvest amounts and other plants' respawn times follow the original prefabs. The last four trees appear mature immediately.
Plants are not refundable build pieces and some cannot be removed with tools.
Test in a separate world. This version does not add seed drops or adjustable growth controls. Do not combine with another planting overhaul.

## Dedicated slots

The inventory adds one slot each for helmet, chest, legs, cape, utility and
trinket, plus three food and three ammunition slots. Equipping gear moves it
into place. Sorting leaves existing hotbar stacks alone. Carry weight and
equipment effects use the game rules. The supported base inventory is 8 by 4.
Avoid other inventory layout plugins. [ExtraSlots](https://github.com/shudnal/ExtraSlots)
was a design reference and is incompatible with this plugin.

## Offline tests and coverage

Use Windows PowerShell with the game and BepInEx references required by
`build.cmd`. Install [Codeint 0.16.0](https://github.com/avidianity/codeint/releases/tag/v0.16.0)
on PATH. The JSON configuration pins the matching schema.

```powershell
.\build.cmd
codeint doctor
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\check.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\coverage.ps1
```

The coverage command fails below **95% production line coverage**. It compiles
a separate optimized test build with symbols, runs the executable suites in
isolated processes, and runs Codeint with the resulting LCOV report.
`artifacts/coverage/lcov.info` records line hits and
`artifacts/coverage/codeint.txt` contains the analysis. Codeint's weighted test
gap is a separate metric. Normal `codeint check` works before coverage is generated.

The denominator includes every distinct visible sequence point start line
in the production PDB under `src`. A line counts once if any probe on it runs.
Tests use the compiled plugin and production sources compiled with deterministic
game and network doubles. The runner maps both to the production line numbers.
Metadata checks and saved session log checks run separately. Line coverage
does not verify every branch, real rendering or multiplayer timing.
Keep instrumented files under `artifacts/coverage` out of game installations.

## Test before deployment

Back up the world and characters. Use a disposable world and fresh characters
on a test server. Copy the DLL into BepInEx/plugins on each stopped instance.
Servers running shared features require the same plugin version and matching
dedicated slot, planting, chest planting, workbench chest, station chest, cart handling, boat handling,
recoverable arrows, neck drop boost, sleep progress and shared map settings on clients.
AutoModSync 2.6.1 updated an older DLL and installed a missing DLL on a
previously trusted Windows client during local dedicated-server tests.
Verify the first connection's trust code against the server log. After a
download, Valheim may restart and prompt for the password again.
Keep the matching DLL available for manual installation.

Use a completed automatic backup or stop the server before copying a live save.
For a chunked world, copy the entire world folder including all chunks,
the manifest, and matching `.db2`, `.fwl2` and `.ok` files. For a legacy world
copy the matching `.db` and `.fwl` files together. Both players should
separately back up their characters.
Use disposable characters and an unlisted server with its own game installation,
BepInEx configuration and save directory. A copied world retains its UID.
Changing only `-savedir` can still overwrite the original shared map.
Keep the original backups untouched. After the first run, include the shared
map and its backup in server snapshots. Keep these files out of client sync.
If the rehearsal fails, leave production unchanged. For a full rollback after
launch, restore the world, both characters and any map files from the same
checkpoint. If the checkpoint predates map sharing, set aside both the newer
`<world UID>.map` and `<world UID>.map.bak` before restarting. A remaining
backup is loaded automatically. Rollback discards progress since the checkpoint.

1. In separate Windows PowerShell sessions run `tests/check.ps1` to verify
   patch signatures, `tests/inventory.ps1` for inventory tests, `tests/map.ps1`
   for persistence and retries, `tests/imports.ps1` for legacy cartography,
   `tests/contention.ps1` for simultaneous chest
   requests and mixed stacks, `tests/crafting.ps1` for station payments,
   `tests/repair.ps1` for durability and skill awards, `tests/melee.ps1` for slope aim,
   `tests/planting.ps1` for recipe cleanup, and
   `tests/controller.ps1` for navigation.
   Use `tests/check.ps1 -DedicatedDir <server directory>` for server signatures.
   These checks cannot verify actual Harmony execution, rendering or networking.
   Run `codeint check` for code quality.
2. Test both cameras, including opening menus, swapping weapons and armor,
   swimming, teleporting, death, leaving the world and returning. Verify camera
   travel does not increase build reach and the other player still sees your body.
3. Connect two clients. Confirm a missing or mismatched client is rejected.
   Import the same personal pin simultaneously. Check that only one remains,
   the button disappears, and a private `!` pin stays private even at the
   cartography table. Verify a late join and a server restart preserve the map.
4. Drag, equip, unequip and swap gear. Check invalid drops, full bags, weight,
   stack splitting, food use, ammo consumption and controller navigation.
   On a controller, move right from the backpack into the side panel. To
   enter a chest, release and press Down at the backpack's bottom row.
5. Record every stack, save, reconnect, restart the server and compare counts.
   Repeat after death, including partial recovery and taking the entire grave.
6. Test the cultivator in a disposable world. Check placement costs, ward
   restrictions, harvest and regrowth, visibility to the second player and
   persistence after a restart. Check that a rejected placement costs nothing.
7. Test removal on a copy. Recover all graves first. Set `DedicatedSlots = false`
   in `BepInEx/config/avidianity.ValheimQoL.cfg` on the server and clients.
   Restart with the plugin still installed, empty the extra cells, save,
   reconnect and check counts before removing the DLL. If planting, all three chest features,
   cart handling, boat handling, recoverable arrows, neck drop boost, sleep progress and map sharing are also off, use a closed solo world for this step. With all eleven
   shared features disabled the server does not reject vanilla or mismatched clients,
   though matching plugin peers still negotiate compatibility and centralized
   diagnostics unless `Centralized = false`.

Leave one ordinary backpack cell free before upgrading an item in a dedicated
slot. The plugin blocks this upgrade when the backpack is full because the game
can remove the original before discovering that the replacement won't fit.

On servers without a matching handshake the extra inventory remains closed.
Return to a matching server or a local world to access saved slot items.
Slot items are serialized separately in character custom data. The plugin verifies
a SHA-256 checksum before loading new records and keeps a second copy of the
same payload. This approximately doubles the slot portion of the save. If the
primary payload is damaged, the matching copy can restore it. If both copies
fail, the plugin keeps the original record and leaves slots disabled. Older
single-copy records still load. Both copies are inside the character file, so
this cannot recover a lost file or replace external backups.

First person caches outfit renderers and refreshes them when equipment changes
or once a second to account for third-party attachments.

Slot items are stored outside the ordinary backpack. They will be
inaccessible without the plugin until recovered. Keep backups. In-game save
recovery, network timing, UI placement and multiplayer behavior still need
validation. Do not use on a valued character yet.
