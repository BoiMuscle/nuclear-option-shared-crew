# Developing Shared Crew

## Start a change

Create a short-lived branch from the latest `master`. Use a descriptive name such as `feature/crew-panel` or `fix/seat-handback`.

```powershell
git switch master
git pull --ff-only origin master
git switch -c feature/crew-panel
```

Run the source build against your Steam installation and the regression suites on Windows.

```powershell
.\build.ps1
.\tests\run.ps1
.\tests\installer\run.ps1
```

The hosted build uses compile-time declarations in `ci/references`. When using a new game or Unity API, update the corresponding declaration and check the result against the installed game. The comparison builds the plugin both ways and verifies identical DLL and ZIP bytes.

```powershell
.\tests\compare-game-build.ps1
```

For changes to seat admission, camera, weapons or game API bindings, run a game regression and record the result in the PR. The dual test uses two temporary game copies, native Windows input and a localhost connection between independent missions. It takes control of the keyboard and mouse during the flight. To test a particular published build, pass its installed or extracted DLL.

```powershell
.\tests\dual\run.ps1 -Aircraft Darkreach
.\tests\dual\run.ps1 -Aircraft Ibis -StartSpeedMps 15 -PluginFile 'D:\test\SharedCrew.dll'
```

A two-account Steam flight checks delivery in a shared online mission. The [live flight results](tests/live/RESULTS.md) and [two-window results](tests/dual/RESULTS.md) record the scope of the local regressions.

## Submit and merge

Push the branch. Open a pull request into `master` and describe how you verified the change.

```powershell
git push -u origin HEAD
gh pr create --base master --fill
```

The **Build and regression** check must pass on the proposed merge. Update the branch when GitHub reports it behind `master`, and resolve open review conversations. Squash-merge the PR when it is green. The repository deletes the merged branch. The sole maintainer can merge their own PR after the checks pass. Additional reviewers are welcome.

## Releases

Successful builds of a development branch in this repository publish a **prerelease** on GitHub Releases. PRs test the proposed merge and retain their build artifacts in Actions. A successful build on protected `master` publishes a **stable release**. The installer follows GitHub's latest stable release. Share the same download link for first-time installs and updates. [Installer](https://github.com/BoiMuscle/nuclear-option-shared-crew/releases/latest/download/Install-SharedCrew.cmd) · [Releases](https://github.com/BoiMuscle/nuclear-option-shared-crew/releases)

Each published build includes a versioned plugin ZIP, the standalone Windows installer and SHA-256 checksums. The same installer also sits at the root of the ZIP. GitHub-hosted runners compile from source and run the automated checks. Live game regressions run on a Windows computer with Nuclear Option installed.

`VERSION` supplies the three-part base version. CI appends its run number, so the installed plugin, ZIP and release agree on one four-part version. A rerun of the same CI run keeps its version. After a stable release goes live, Windows downloads the public installer, runs it twice in a disposable test directory, and checks the installed mod against the published ZIP.

To roll back a gameplay change, revert its merge in a new PR and let the normal checks publish a new stable build. Players can run the installer again to receive it. A repository administrator can reapply the tracked branch and Actions settings with `scripts/Set-RepositoryPolicy.ps1`. The script requires an authenticated GitHub CLI with administration rights.
