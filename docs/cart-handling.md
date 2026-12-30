# Cart handling verification for 0.4.4

The plugin changes stock cart handling on startup. Set `[Carts] ImprovedHandling`
the same way on the server and clients. Restart after changing it. The built-in
cargo calculation, damage handlers, hitch travel and break force are untouched.
Different impact speeds can still change how much damage a trip causes.

## Isolated dedicated server

A temporary test plugin spawned the stock cart prefab in a disposable local
world. A test run compared the unmodified setup with the new handling enabled.
The probe is separate from the release DLL. The following measurements describe
one controlled course and do not predict every terrain or player speed.

| Check | Stock | Improved |
| --- | ---: | ---: |
| Center of mass Y, local metres | 0.88 | 0.76 |
| Angular damping | 0.05 | 0.45 |
| Hitch spring | 5000 | 11250 |
| Hitch damping | 1000 | 1500 |
| Loaded mass supplied to the game | 230 | 230 |
| Peak hitch separation | 33.7 cm | 4.9 cm |
| Lowest hitch height above the flat floor | 91.6 cm | 96.4 cm |
| Attached at finish | Yes | Yes |

Each cart ran separately because attaching a second cart detaches the first.
The test used a kinematic puller at 5 m/s, a 20 ms physics step and three
12 cm high, 40 cm long bumps spaced 5 m apart. The load used the stock formula
with 1,800 units of simulated cargo weight. No player inventory was used.

A synthetic ground height of 149 m triggered the native terrain check with
the cart at 143 m. The chassis ended at 150 m with the measured wheel offset
within 0.01 mm of its original value. A separate check moved one wheel 2 m
out of place while the cart had no owner. The next correction aligned it and
returning ownership restored wheel gravity.

The headless engine logged asset upload errors and Steam API assertions.
The probe completed and the BepInEx log showed no plugin exceptions.
The ownership test changed local network state in a single process.

## Two-client checks still needed

1. Use a disposable multiplayer world with matching settings. Have one player
   pull an empty cart and then a loaded cart over a slope and a bridge seam.
   Check both views for wheel jitter and listen for rolling audio.
2. Stop, disconnect the owner, then have the other player take over. Check
   wheel alignment, cargo counts, damage and the cart marker before and after
   reconnecting. Check the logs for repeated wheel corrections at rest.
3. Repeat with handling disabled everywhere. Verify the map still tracks the
   cart and the game retains the same cargo mass. A mismatched client should
   be rejected during the handshake.
