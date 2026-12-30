# All game installations, release assets and loader assemblies used here are disposable fixtures.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repo 'installer\SharedCrewInstaller.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$scratch = Join-Path $tempRoot ('SharedCrewInstallerTests-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($scratch)

function Check([bool]$Result, [string]$Message) { if (!$Result) { throw $Message } }
function Expect-Failure([scriptblock]$Action, [string]$Message) {
    try { & $Action } catch { if ($_.Exception.Message -like $Message) { return }; throw }
    throw "Expected a failure matching $Message"
}
function New-Game([string]$Root) {
    [void][IO.Directory]::CreateDirectory((Join-Path $Root 'NuclearOption_Data\Managed'))
    [IO.File]::WriteAllText((Join-Path $Root 'NuclearOption.exe'), 'fixture')
    [IO.File]::WriteAllText((Join-Path $Root 'NuclearOption_Data\Managed\Assembly-CSharp.dll'), 'fixture')
}
function New-Assembly([string]$Filename, [string]$Version) {
    $code = Join-Path $scratch 'fixture.cs'
    [IO.File]::WriteAllText($code, ('[assembly:System.Reflection.AssemblyVersion("' + $Version + '")] public class Fixture {}'))
    & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:library "/out:$Filename" $code
    if ($LASTEXITCODE -ne 0) { throw "Could not compile $Filename" }
}
function New-Zip([string]$Filename, [hashtable]$Files) {
    if ([IO.File]::Exists($Filename)) { [IO.File]::Delete($Filename) }
    $zip = [IO.Compression.ZipFile]::Open($Filename, 'Create')
    try {
        foreach ($name in $Files.Keys) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $Files[$name], $name)
        }
    } finally { $zip.Dispose() }
}

# Substitute GitHub, BepInEx download and the process list at the external boundaries.
function Get-SharedCrewRelease([string]$Repository) {
    return @{ Metadata = @{ tag_name = 'v1.2.3'; assets = @($asset, @{ name = 'SHA256SUMS.txt'; id = 2 }) }; Token = $null }
}
function Save-ReleaseAsset([string]$Repository, $Asset, [string]$Token, [string]$Destination) {
    if ($Asset.id -eq 1) { [IO.File]::Copy($packageSource, $Destination) }
    elseif ($Asset.id -eq 2) { [IO.File]::WriteAllText($Destination, "$checksum  SharedCrew-1.2.3.zip") }
    else { throw 'Unexpected test asset ID.' }
}
function Save-BepInEx([string]$Archive) { $script:loaderDownloads++; [IO.File]::Copy($loaderSource, $Archive) }
function Get-Process { param([string]$Name, [string]$ErrorAction); if ($simulateRunning) { 'NuclearOption' } }

try {
    $modSource = Join-Path $scratch 'SharedCrew.dll'
    $loaderCore = Join-Path $scratch 'BepInEx.dll'
    $readme = Join-Path $scratch 'readme.txt'
    $packageSource = Join-Path $scratch 'mod.zip'
    $loaderSource = Join-Path $scratch 'bepinex.zip'
    New-Assembly $modSource '1.0.0.0'
    New-Assembly $loaderCore '5.4.23.6'
    [IO.File]::WriteAllText($readme, 'sample documentation')
    $pluginEntry = 'BepInEx/plugins/SharedCrew/SharedCrew.dll'
    $modEntries = @{ $pluginEntry = $modSource; 'BepInEx/plugins/SharedCrew/README.md' = $readme }
    New-Zip $packageSource $modEntries
    New-Zip $loaderSource @{
        'BepInEx/core/BepInEx.dll' = $loaderCore; 'BepInEx/core/BepInEx.Preloader.dll' = $loaderCore
        'BepInEx/core/0Harmony.dll' = $loaderCore; 'winhttp.dll' = $loaderCore; 'doorstop_config.ini' = $readme
    }
    $asset = @{ id = 1; name = 'SharedCrew-1.2.3.zip'; digest = 'sha256:' + (Get-FileHash $packageSource).Hash }
    $loaderDownloads = 0
    $simulateRunning = $false
    $steam = Join-Path $scratch 'steam'
    $library = Join-Path $scratch 'Library with spaces'
    $game = Join-Path $library 'steamapps\common\Nuclear Option'
    New-Game $game
    [void][IO.Directory]::CreateDirectory((Join-Path $steam 'steamapps'))
    [IO.File]::WriteAllText((Join-Path $steam 'steamapps\libraryfolders.vdf'), ('"path" "' + $library.Replace('\','\\') + '"'))
    Check ((Find-SteamGame @($steam)) -eq $game) 'Secondary library was not detected.'
    Install-SharedCrew 'test/repo' $game
    $installed = Join-Path $game $pluginEntry
    Check ((Get-FileHash $installed).Hash -eq (Get-FileHash $modSource).Hash) 'Fresh DLL differs.'
    Check ((Test-ExistingLoader $game) -and $loaderDownloads -eq 1) 'Fresh loader failed.'
    Write-Host 'PASS legacy two-file package, fresh install and secondary Steam library discovery'

    $config = Join-Path $game 'doorstop_config.ini'
    [IO.File]::WriteAllText($config, 'existing configuration')
    $other = Join-Path $game 'BepInEx\plugins\Unrelated.dll'
    [IO.File]::WriteAllText($other, 'unrelated')
    Install-SharedCrew 'test/repo' $game
    Check ($loaderDownloads -eq 1 -and [IO.File]::ReadAllText($config) -eq 'existing configuration') 'Existing loader was overwritten.'
    $custom = Join-Path $game 'BepInEx\plugins\SharedCrew.dll'
    [IO.File]::Move($installed, $custom)
    New-Assembly $modSource '1.2.3.0'
    $archiveCmd = Join-Path $scratch 'embedded.cmd'
    $ranCmd = Join-Path $scratch 'embedded-cmd-ran.txt'
    [IO.File]::WriteAllText($archiveCmd, ('@echo ran > "' + $ranCmd + '"'))
    $modEntries['Install-SharedCrew.cmd'] = $archiveCmd
    New-Zip $packageSource $modEntries
    $asset.digest = $null
    $checksum = (Get-FileHash -LiteralPath $packageSource).Hash
    Install-SharedCrew 'test/repo' $game
    Check ((Get-FileHash $custom).Hash -eq (Get-FileHash $modSource).Hash) 'Custom-location upgrade failed.'
    Check (![IO.File]::Exists($installed) -and [IO.File]::ReadAllText($other) -eq 'unrelated') 'Unrelated plugin or duplicate changed.'
    Check (![IO.File]::Exists($ranCmd) -and !(Get-ChildItem -LiteralPath $game -Filter 'Install-SharedCrew.cmd' -Recurse -File)) 'Embedded installer was executed or installed in the game.'
    Write-Host 'PASS repeat installation, in-place upgrade, checksum fallback and config preservation'

    $before = (Get-FileHash $custom).Hash
    $zip = [IO.Compression.ZipFile]::Open($packageSource, 'Update')
    try { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $archiveCmd, 'Install-SharedCrew.cmd') } finally { $zip.Dispose() }
    $asset.digest = 'sha256:' + (Get-FileHash $packageSource).Hash
    Expect-Failure { Install-SharedCrew 'test/repo' $game } '*Duplicate file in the package: Install-SharedCrew.cmd*'
    $modEntries['nested/Install-SharedCrew.cmd'] = $archiveCmd
    New-Zip $packageSource $modEntries
    $asset.digest = 'sha256:' + (Get-FileHash $packageSource).Hash
    Expect-Failure { Install-SharedCrew 'test/repo' $game } '*Unexpected file in the mod package: nested/Install-SharedCrew.cmd*'
    $modEntries.Remove('nested/Install-SharedCrew.cmd')
    Write-Host 'PASS three-file package accepts only the optional root installer'
    $asset.digest = 'sha256:' + ('0' * 64)
    Expect-Failure { Install-SharedCrew 'test/repo' $game } '*failed its SHA-256 check*'
    $modEntries['../unwanted.txt'] = $readme
    New-Zip $packageSource $modEntries
    $asset.digest = 'sha256:' + (Get-FileHash $packageSource).Hash
    Expect-Failure { Install-SharedCrew 'test/repo' $game } '*Unexpected file in the mod package*'
    Check ((Get-FileHash $custom).Hash -eq $before) 'Rejected release touched installed files.'
    $modEntries.Remove('../unwanted.txt')
    New-Zip $packageSource $modEntries
    $asset.digest = 'sha256:' + (Get-FileHash $packageSource).Hash
    [IO.File]::Copy($custom, $installed)
    Expect-Failure { Install-SharedCrew 'test/repo' $game } '*Multiple SharedCrew.dll*'
    $simulateRunning = $true
    Expect-Failure { Install-SharedCrew 'test/repo' $game } '*Close Nuclear Option*'
    $simulateRunning = $false
    $conflict = Join-Path $scratch 'another-game'
    New-Game $conflict
    $proxy = Join-Path $conflict 'winhttp.dll'
    [IO.File]::WriteAllText($proxy, 'existing loader')
    Expect-Failure { Install-SharedCrew 'test/repo' $conflict } '*conflicts with BepInEx*'
    Check ([IO.File]::ReadAllText($proxy) -eq 'existing loader' -and ![IO.File]::Exists((Join-Path $conflict $pluginEntry))) 'A conflicting loader was changed.'
    Write-Host 'PASS integrity, path validation, running game, duplicate plugin and loader conflicts'

    # Fail the second write after replacing an existing plugin file. The original
    # bytes must be restored even if directory creation fails partway through.
    $rollback = Join-Path $scratch 'rollback'
    [void][IO.Directory]::CreateDirectory($rollback)
    [IO.File]::WriteAllText((Join-Path $rollback 'SharedCrew.dll'), 'previous installation')
    [IO.File]::WriteAllText((Join-Path $rollback 'occupied'), 'fixture blocking directory creation')
    $next = Join-Path $scratch 'next.dll'
    [IO.File]::Copy($modSource, $next)
    $didFail = $false
    try {
        Install-StagedFiles $rollback $scratch @{ 'SharedCrew.dll' = $next } @{ 'occupied\winhttp.dll' = $loaderCore }
    } catch { $didFail = $true }
    Check ($didFail -and [IO.File]::ReadAllText((Join-Path $rollback 'SharedCrew.dll')) -eq 'previous installation') 'Failed upgrade did not restore the old plugin.'
    Write-Host 'PASS partial installation rolls back'

    $cmd = Join-Path $scratch 'one click & update.cmd'
    & (Join-Path $repo 'installer\New-Installer.ps1') -Repository 'test/repo' -OutputPath $cmd
    $oldGame = $env:SHAREDCREW_GAME_DIR
    $oldPause = $env:SHAREDCREW_NO_PAUSE
    try {
        $env:SHAREDCREW_GAME_DIR = Join-Path $scratch 'invalid folder'
        $env:SHAREDCREW_NO_PAUSE = '1'
        $output = & $cmd 2>&1
        $installerExit = $LASTEXITCODE
        Check ($installerExit -eq 1) "Invalid-folder test expected installer exit 1, received $installerExit."
        Check (($output -join ' ') -like '*Installation stopped. Select the game folder containing NuclearOption.exe and NuclearOption_Data.*') 'Generated CMD did not report the expected invalid-folder error.'
    } finally {
        $env:SHAREDCREW_GAME_DIR = $oldGame
        $env:SHAREDCREW_NO_PAUSE = $oldPause
    }
    Write-Host 'PASS standalone generated CMD launched through Windows'

    # Exercise the real CMD -> Windows PowerShell path when the parent supplies
    # incompatible module paths. Network calls and the game process check use fixtures.
    $sourceDir = [IO.Directory]::CreateDirectory((Join-Path $scratch 'launcher-source')).FullName
    Copy-Item -LiteralPath (Join-Path $repo 'installer\New-Installer.ps1') -Destination $sourceDir
    $fixtureCode = @'
$fixtureDir = [IO.Path]::GetDirectoryName($env:SHAREDCREW_INSTALLER_FILE)
if ($PSVersionTable.PSVersion.Major -ne 5 -or ($env:PSModulePath -split ';') -contains (Join-Path $fixtureDir 'PS7-only')) {
    throw 'The CMD did not isolate the Windows PowerShell module path.'
}
function Get-FileHash { throw 'Get-FileHash is unavailable in this fixture.' }
function Get-SharedCrewRelease {
    $release = [IO.File]::ReadAllText((Join-Path $fixtureDir 'release.json')) | ConvertFrom-Json
    return @{ Metadata = $release; Token = $null }
}
function Save-ReleaseAsset($Repository, $Asset, $Token, $Destination) {
    [IO.File]::Copy((Join-Path $fixtureDir 'mod.zip'), $Destination)
}
function Save-BepInEx($Archive) { [IO.File]::Copy((Join-Path $fixtureDir 'bepinex.zip'), $Archive) }
function Assert-GameClosed {}
'@
    $body = [IO.File]::ReadAllText((Join-Path $repo 'installer\SharedCrewInstaller.ps1'))
    [IO.File]::WriteAllText((Join-Path $sourceDir 'SharedCrewInstaller.ps1'), ($body + [Environment]::NewLine + $fixtureCode))
    [IO.File]::WriteAllText((Join-Path $scratch 'release.json'), (@{tag_name = 'v1.2.3'; assets = @($asset)} | ConvertTo-Json -Depth 4))
    & (Join-Path $sourceDir 'New-Installer.ps1') -Repository 'test/repo' -OutputPath $cmd
    $launcherGame = Join-Path $scratch 'launcher-game'
    New-Game $launcherGame
    $oldModules = $env:PSModulePath
    try {
        $env:PSModulePath = (Join-Path $scratch 'PS7-only') + ';' + $oldModules
        $env:SHAREDCREW_GAME_DIR = $launcherGame
        $env:SHAREDCREW_NO_PAUSE = '1'
        foreach ($operation in 'install','update') {
            $output = & $cmd 2>&1
            Check ($LASTEXITCODE -eq 0) "Cross-shell $operation failed: $($output -join ' ')"
        }
    } finally {
        $env:PSModulePath = $oldModules
        $env:SHAREDCREW_GAME_DIR = $oldGame
        $env:SHAREDCREW_NO_PAUSE = $oldPause
    }
    Check ((Get-FileHash (Join-Path $launcherGame $pluginEntry)).Hash -eq (Get-FileHash $modSource).Hash) 'Cross-shell installation produced a different plugin.'
    Write-Host 'PASS generated CMD installs and updates with incompatible parent module paths'
} finally {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($scratch)) -ne $tempRoot -or [IO.Path]::GetFileName($scratch) -notmatch '^SharedCrewInstallerTests-[a-f0-9]{32}$') {
        throw "Unexpected fixture path: $scratch"
    }
    [IO.Directory]::Delete($scratch, $true)
}

# A completed suite has its own exit status, including when testing error paths.
exit 0
