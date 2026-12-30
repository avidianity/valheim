# Boat handling checks for 0.4.9

An isolated Valheim dedicated server ran the stock ship prefabs in Unity with
no players aboard. A temporary test plugin alternated the handling setting
before spawning each boat. It ran 500 physics steps of 20 ms at a starting
heading of 37 degrees. The synthetic water height in metres was
`150 + 3 * sin(0.38 * x + 0.045 * step)`. The table shows peak deck tilt
from upright over those ten seconds.

| Boat | Stock | Improved handling |
| --- | ---: | ---: |
| Raft | 177.8° | 57.2° |
| Karve | 171.5° | 53.5° |
| Longship | 58.1° | 42.6° |
| Drakkar | 16.2° | 16.2° |

In a separate flat-water test, each boat started fully inverted. All four
were still inverted at 2.98 seconds and upright at 3.04 seconds. They kept
their heading, horizontal position and health. Each boat with storage kept
all seven pieces of wood. A solid overhead platform blocked recovery on
all four boats. The clearance check samples the rotation at intervals of
up to four degrees, so it can miss thin obstacles.

The probe also removed and restored network ownership. Only the owner
righted the hull. Two connected players and natural storms remain untested.
The headless run logged two resource upload failures and Steam API assertions
at shutdown. The temporary probe is excluded from the release.

For repeatable logic tests, run `tests/world.ps1` as part of the coverage
suite. The simulated ship cases live in `tests/fixtures/BoatPhysicsTests.cs`.
The suite does not reproduce the Unity wave experiment.

## Recovery performance in 0.4.10

A private dedicated server ran the clearance routine on inverted hulls with
eight nearby cube colliders along the heading. After eight warmups, all 120
checks per hull found a clear path. Times are means per clearance check.
The mod only runs these checks during recovery, at most once per second
per overturned boat.

| Boat | 0.4.9 | 0.4.10 |
| --- | ---: | ---: |
| Raft | 0.84 ms | 0.19 ms |
| Karve | 1.98 ms | 0.39 ms |
| Longship | 3.01 ms | 0.65 ms |
| Drakkar | 6.12 ms | 1.17 ms |

Unity's Mono heap profiler measured no heap growth during any of the four
warmed-up 0.4.10 loops. No collections occurred during either build's timed
loops. The profiler reports coarse heap changes and cannot rule out small
allocations. Crowded docks, longer sessions and real multiplayer latency
remain outside this benchmark.

The separate blocked-dock, cargo, owner and simulated-wave checks also
passed on 0.4.10. The peak tilts matched the earlier experiment.
