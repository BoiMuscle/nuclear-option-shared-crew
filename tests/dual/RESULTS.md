# Two-copy F8 flight test

Raw game logs and screenshots from this test stay on the test PC under `dist/dual-runs/`. The runner below can generate new evidence.

On December 30, 2026, two retail copies of Nuclear Option 0.35.4 ran concurrently on one Windows PC with one signed-in Steam account. Both loaded Shared Crew 0.1.1 through BepInEx 5.4.23.6. Windows sent F8, Space and mouse clicks to the game windows. The driver observed the rendered controls, the crew state in each process and the pilot aircraft's weapon manager.

Each copy loaded a separate Free Flight mission and used a disposable Unity profile. The game assigned the aircraft and flight controls to the pilot in one mission. The unspawned operator attached to the corresponding crew seat of an AI aircraft in the other. A test-only TCP connection on localhost carried the mod's crew messages between the two processes. [Local test connection](DualBridge.cs)

A separate Darkreach control run used the freshly built mod in a stock private Steam multiplayer lobby with one local member. The production transport found the lobby, matched the signed-in identity and recognized the local roster entry. The host's weapon checks also passed using loopback input. Steam delivery between distinct accounts and the pilot's aircraft motion as seen by a second Steam player still require a two-account multiplayer test.

## Darkreach flight

Pilot process 27348 and operator process 13320 were both in the game world. Over the same sampling interval their frame counts advanced from 258 to 289 and from 292 to 323 respectively. Their combined working set at that point was 2.78 GiB. Both exited with code 0.

1. The operator pressed F8 and selected **SFB-81 Darkreach · Local test pilot**. The pilot pressed F8 and clicked **Accept operator**.
2. Both processes reported the same crew session. The pilot retained flight authority. The operator camera was within 6 mm of the second-seat eye position.
3. Pressing Space in the operator window reduced the pilot aircraft's GPO-2P Auger ammunition from 6 to 3. Clicking **Next weapon** selected station 1 from station 0, and the operator panel displayed **GPO-500 (16)**. Clicking **Leave weapons seat** returned both players to idle.

## Results by aircraft

All ten stock multi-seat aircraft passed the full test. The operator joined through F8, fired a stock weapon, changed stations and left the seat while the pilot retained flight authority. The ammunition column records the pilot aircraft's count before and after Space in the operator window. The station column records the index before and after **Next weapon**.

| Aircraft | F8 join and leave | Pilot ammunition | Weapon station | Overall run |
| --- | --- | --- | --- | --- |
| Alkyon AB-4 | Pass | 8 → 7 | 0 → 1 | Pass |
| SAH-46 Chicane | Pass | 750 → 749 | 0 → 1 | Pass |
| T/A-30 Compass | Pass | 960 → 952 | 0 → 1 | Pass |
| CI-22 Cricket | Pass | 500 → 499 | 0 → 1 | Pass |
| SFB-81 Darkreach | Pass | 6 → 3 | 0 → 1 | Pass |
| UH-90 Ibis | Pass | 250 → 247 | 0 → 1 | Pass |
| EW-25 Medusa | Pass | 6 → 5 | 1 → 2 | Pass |
| C-75 Mercator | Pass | 2 → 1 | 0 → 1 | Pass |
| VL-49 Tarantula | Pass | 500 → 499 | 0 → 1 | Pass |
| VT-7 Vagrant | Pass | 250 → 246 | 0 → 1 | Pass |

The two helicopters fly independently in this fixture, so the operator's view can diverge from the pilot aircraft's gun direction. An earlier Ibis run completed the seat sequence with the gun safety still engaged. The successful run started both Ibis helicopters at 15 m/s. The operator aimed from the cockpit until the game reported the **25mm Autocannon** on target, then pressed Space and consumed three rounds.

## Run it again

The installed game's Unity Player setting `forceSingleInstance` was disabled. Separate company and product names in the two temporary copies gave each its own Unity save directory. The production mod addresses players by their Steam identity in the match roster. A second signed-in player with access to Nuclear Option is needed to exercise that route end to end. [Unity single-instance setting](https://docs.unity3d.com/ScriptReference/PlayerSettings-forceSingleInstance.html) · [Unity save locations](https://docs.unity3d.com/ScriptReference/Application-persistentDataPath.html) · [Valve's multiplayer testing guidance](https://partner.steamgames.com/doc/store/testing)

With Steam signed in and any existing flight closed, run this command in PowerShell from the project root. The runner temporarily uses the foreground keyboard and mouse to operate the two 800 × 600 game windows.

```powershell
.\tests\dual\run.ps1 -Aircraft Darkreach
```

Use the tested starting speed to reproduce the Ibis flight.

```powershell
.\tests\dual\run.ps1 -Aircraft Ibis -StartSpeedMps 15
```

Use another stock aircraft name for a different flight. For a custom Steam library, append `-GameDir 'D:\SteamLibrary\steamapps\common\Nuclear Option'`. The runner prints the evidence directory under `dist\dual-runs`, shuts down both processes and removes the disposable game copies and profiles. A completed run records `RESULT PASS` in both `input-test.txt` and `run.log`. [Test runner](run.ps1)
