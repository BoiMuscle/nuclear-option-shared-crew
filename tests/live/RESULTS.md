# Shared Crew 0.1.1 live flight results

Raw game logs and screenshots from this test stay on the test PC under `dist/live-runs/`. The runner below can generate new evidence.

**All ten stock multi-seat aircraft passed** on Nuclear Option 0.35.4, Steam build 27635720, with BepInEx 5.4.23.6 on Windows. Each run loaded a mission, spawned a locally owned aircraft in flight, entered the second-seat camera, and fired a stock weapon. The test driver supplied the other player's input on the same PC. Across the ten flights, 425 input packets went through Valve's UDP loopback sockets and the built mod's packet decoder into its pilot-side weapon handler.

| Aircraft | Tested weapon or store | Operator press | Pilot press after handback | Camera distance to second-seat eye |
| --- | --- | --- | --- | --- |
| Cricket | 20mm Rotary Cannon | 500 → 499 | 490 → 489 | 0.009 m |
| Darkreach | GPO-500 | 16 → 15 | 15 → 14 | 0.002 m |
| Medusa | ARAD-116 | 6 → 5 | 5 → 4 | 0.002 m |
| Tarantula | 76mm Cannon | 500 → 499 | 498 → 497 | 0.010 m |
| Chicane | 30mm Rotary Cannon | 750 → 749 | 743 → 742 | 0.016 m |
| Ibis | 40mm GMG | 384 → 383 | 380 → 379 | 0.006 m |
| Compass | 25mm Rotary Cannon | 960 → 959 | 937 → 936 | 0.002 m |
| Vagrant | 20mm Autocannon | 250 → 249 | 239 → 238 | 0.002 m |
| Mercator | Q-4D (A2A) | 2 → 1 | 1 → 0 | 0.001 m |
| Alkyon AB-4 | GPO-2P Auger | 8 → 7 | 7 → 6 | 0.001 m |

Each flight checked that the pilot's trigger could not consume ammunition while the operator held the weapons. The gun tests also interrupted input during a burst before handing control back, which accounts for the extra rounds between the two presses. On the Cricket, firing stopped on the first game update after the 350 ms timeout, measured at 365 ms. The gun then remained at 490 rounds until the pilot fired. Five flights had tracked contacts and exercised target selection and clearing.

## Camera regression

An unspawned player entered and left the weapons seat twice, once from a chase view and once from the faction map. In 0.1.0, leaving lost the chase view, and the free camera returned approximately 106 m from its original position. In 0.1.1, both original views returned. The measured free-camera position and rotation errors were 0.000 m and 0.00°.

## Multiplayer coverage

A separate Darkreach flight ran in an invite-only, one-member Steam multiplayer host. The shipping plugin recognized the signed-in player and faction roster. Locally networked operator input released a GPO-500, the count stayed at 15 after release, and the pilot released another after handback. The independent network test also exchanged eight crew messages, from seat request to departure. A second authenticated player was unavailable, so an actual remote player's admission, view replication and behavior under internet latency remain unverified.  [Network test](../steam-loopback/run.ps1)

The table covers one representative loadout per aircraft. Camera distances are measurements from Unity's active camera. [Flight test runner](run.ps1)
