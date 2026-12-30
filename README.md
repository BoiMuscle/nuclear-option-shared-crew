# Shared Crew for Nuclear Option

One player flies and one teammate operates the same aircraft’s weapons. The pilot keeps the flight controls and countermeasures. The operator uses the second crew position to aim a turret, select a tracked contact, switch weapons and fire. Both players use the ammunition carried by the pilot’s aircraft.

## Install on both PCs

Close Nuclear Option, download **Install-SharedCrew.cmd**, and double-click it on each player's Windows PC. It finds the Steam installation, installs BepInEx 5 x64 when needed, and installs the latest stable Shared Crew package. Run the same file again to update before flying together. [Download the one-click installer](https://github.com/BoiMuscle/nuclear-option-shared-crew/releases/latest/download/Install-SharedCrew.cmd)

For a manual installation, open the game's folder using Steam's **Manage → Browse local files**. Install BepInEx 5 x64 if needed, then extract the release's `SharedCrew-*.zip` beside `NuclearOption.exe`. The plugin goes in `BepInEx/plugins/SharedCrew/SharedCrew.dll`. Both players should use the same build. Disable other multicrew plugins for the session because they can also take control of the cockpit camera and weapons. [Stable release and checksums](https://github.com/BoiMuscle/nuclear-option-shared-crew/releases/latest) · [BepInEx 5.4.23.6](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6)

## Fly together

1. Join the same Steam multiplayer match and faction. The pilot spawns a multi-seat aircraft. The operator stays on the faction map without spawning an aircraft of their own.
2. The operator presses **F8** and clicks the aircraft and pilot they want to join. The pilot opens **F8** and clicks **Accept operator**. The operator’s view moves to the aircraft’s second seat.
3. The operator uses the game’s **Next Weapon**, **Previous Weapon** and **Fire** bindings. **Free Look** aims a selected turret. The center cross marks the camera’s sight line. The turret takes time to turn and has the same movement limits as in the base game.
4. To choose a contact, point the sight at it and use the game’s **Select** binding, or open **F8** and click a contact from the faction’s tracking list. The panel shows the pilot’s current weapon, ammunition and target. **Clear target** returns a turret to manual aim. Close the panel to fire.
5. The operator can **Leave weapons seat** at any time. The pilot can use **Take weapons back and end crew**. Losing the aircraft, changing faction or losing the connection also ends the handoff.

The mod supports one weapons operator per aircraft, including on aircraft with three or four seats. It uses the game’s existing weapon-release conditions. Weapon effects and scoring go through the pilot’s aircraft. The crew list can show an eligible teammate whose game lacks the plugin. Their seat request will time out.

## Aircraft coverage

The mod reads the crew array on the spawned aircraft. The installed 0.35.4 game data contained these multi-seat aircraft.

| Crew positions | Aircraft |
| --- | --- |
| 2 | Alkyon AB-4, Chicane, Compass, Cricket, Darkreach, Ibis, Vagrant |
| 3 | Mercator, Tarantula |
| 4 | Medusa |

Custom aircraft that expose the same pilot and weapon components use the same discovery logic. Custom aircraft and custom weapon systems have not been tested.

## Build and verification

Develop on a branch from `master` and submit a pull request. GitHub Actions builds the plugin, runs regression tests and publishes releases. [Development and release workflow](CONTRIBUTING.md) · [GitHub Releases](https://github.com/BoiMuscle/nuclear-option-shared-crew/releases)

On Windows, run `.\build.ps1` in the project folder. For a non-default Steam library, pass `-GameDir 'D:\SteamLibrary\steamapps\common\Nuclear Option'`. The build uses the managed assemblies in that installation and caches the compiler and BepInEx references in the temporary directory. It writes the plugin and install ZIP to `dist`.

Run `.\tests\run.ps1` for the protocol tests. They exercise accepting and declining a seat, routing operator input, releasing a held trigger, dropping stale messages and disconnecting.

On game version **0.35.4**, Steam build **27635720**, all ten stock multi-seat aircraft passed live flight tests. The tests checked the second-seat camera, blocked pilot weapon input during handoff, operator firing against actual ammunition, and return of weapon controls to the pilot. The six single-seat prefabs were also checked for exclusion. Version **0.1.1** fixes spectator camera restoration after leaving the crew. Separate tests exercised Steam networking on localhost and the production player lookup in an invite-only multiplayer host. Pairing two distinct Steam players in one match remains unverified.

To repeat the tests on one Windows PC, sign in to Steam, close the game and run these commands from the source project. The runner makes a disposable copy of the game and an isolated Unity profile. Results are written under `dist/live-runs`.

```powershell
.\tests\live\run.ps1 -Aircraft Cricket,Darkreach -WireFlight
.\tests\live\run.ps1 -Aircraft Cricket -Spectator
.\tests\live\run.ps1 -Aircraft Darkreach -PrivateHost -WireFlight -Capture
```

The first command sends operator input over Valve's localhost sockets into the mod's weapon handler during a live mission. The second tests an unspawned player's view on entry and exit. The third repeats the firing and handback test in a one-member, invite-only Steam host, checks the real roster, and captures the operator camera. See `tests/live/RESULTS.md` in the source project for the measured results.

### Test F8 with two game windows on one Windows PC

Close any running Nuclear Option game and run `.\tests\dual\run.ps1 -Aircraft Darkreach` from the source project. Allow the test to focus both windows and use the keyboard and mouse during the run. It launches two temporary copies with separate Unity profiles. Each copy opens Free Flight. The pilot flies the test aircraft and the operator starts on the faction map.

The test connects the two copies over localhost and sends the mod's seat messages between them. The operator sees a matching AI aircraft in a separate mission. Each game simulates its own aircraft's flight. Operator commands cross the connection to the pilot's weapon manager, and the pilot's weapon readout returns to the operator. Windows input drives F8, the seat request, pilot acceptance and departure. Per-window logs, cockpit images and the input transcript are saved under `dist/dual-runs`.

The install ZIP uses the Steam match roster and Steam peer messaging. The local test connection is compiled separately by the test runner. An online acceptance test requires two players with separate Steam accounts and access to the game in the same match. [Valve's multiplayer testing guidance](https://partner.steamgames.com/doc/store/testing)

All ten stock multi-seat aircraft passed the F8 request, pilot acceptance, cockpit entry, weapon-station change and seat departure checks in the two-window fixture. For each aircraft, firing from the operator's window consumed ammunition in the pilot's game. The Ibis firing check used a 15 m/s mission start (`-StartSpeedMps 15`). See the [results by aircraft](tests/dual/RESULTS.md).

For a first multiplayer check, take a Cricket with the belly turret. Check that only the operator can fire, that both players see the same ammunition expenditure, and that the pilot can fire again after the operator leaves. A Darkreach with bombs exercises the same handoff with a different weapon type.

## If the panel does not appear

F8 opens the panel after joining a Steam multiplayer match as a regular player. The key can be changed in `BepInEx/config/nuclearoption.sharedcrew.cfg`. Check `BepInEx/LogOutput.log` for the Shared Crew ready message and installed version. If the plugin loads but the panel disappears on mission entry, check the `HideManagerGameObject` setting under `[Chainloader]` in `BepInEx/config/BepInEx.cfg`. Some Nuclear Option installations need it set to `true`. [BepInEx troubleshooting](https://docs.bepinex.dev/articles/user_guide/troubleshooting.html)
