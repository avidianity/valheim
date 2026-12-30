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
