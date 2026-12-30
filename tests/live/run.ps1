[CmdletBinding()]
param(
    [string[]]$Aircraft = @('Cricket', 'Darkreach'),
    [string]$GameDir = (Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Nuclear Option'),
    [string]$ResultsDir,
    [switch]$Spectator,
    [switch]$WireFlight,
    [switch]$PrivateHost,
    [switch]$Capture,
    [ValidateRange(30, 600)][int]$TimeoutSeconds = 100
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$gameData = Join-Path $GameDir 'NuclearOption_Data'
if (!(Test-Path -LiteralPath (Join-Path $GameDir 'NuclearOption.exe'))) { throw 'Set -GameDir to the installed game.' }
if (Get-Process -Name NuclearOption -ErrorAction SilentlyContinue) { throw 'Close the running Nuclear Option session before testing.' }
foreach ($name in $Aircraft) {
    if ($name -notmatch '^[a-zA-Z0-9][a-zA-Z0-9 -]{0,48}$') { throw "Invalid test aircraft name: $name" }
}
$runId = [Guid]::NewGuid().ToString('N')
if (!$ResultsDir) { $ResultsDir = Join-Path $repo ('dist\live-runs\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $runId.Substring(0, 6)) }
$results = [IO.Directory]::CreateDirectory($ResultsDir).FullName
$scratch = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$stage = Join-Path $scratch ('SharedCrewFlight-' + $runId)
$company = 'Crew' + $runId.Substring(0, 6)
$product = 'Flight' + $runId.Substring(6, 7)
$unityTestProfile = Join-Path (Join-Path (Split-Path -Parent $env:LOCALAPPDATA) 'LocalLow') $company
$prefs = 'HKCU:\Software\' + $company
if ((Test-Path -LiteralPath $unityTestProfile) -or (Test-Path -LiteralPath $prefs)) { throw 'The disposable Unity profile already exists.' }
if ($Spectator -and ($WireFlight -or $PrivateHost)) { throw 'Run the unspawned spectator test separately.' }
$cache = Join-Path $scratch 'SharedCrewBuildCache'
$loader = Join-Path $cache 'BepInEx-5.4.23.6'
$compiler = Join-Path $cache 'Roslyn-4.8.0\tasks\net472\csc.exe'
& (Join-Path $repo 'build.ps1') -GameDir $GameDir
$loaderSource = $loader
if (!(Test-Path -LiteralPath (Join-Path $loader 'winhttp.dll'))) {
    # A machine with BepInEx already installed can use its existing loader.
    $loaderSource = $GameDir
}

function Set-TestProfile {
    # The Unity player reads these two length-prefixed names from PlayerSettings.
    # Use equal-length strings and change only the disposable game's private copy.
    $path = Join-Path $stage 'NuclearOption_Data\globalgamemanagers'
    $bytes = [IO.File]::ReadAllBytes($path)
    $latin = [Text.Encoding]::GetEncoding(28591)
    $contents = $latin.GetString($bytes)
    $separator = [char]0 + [string][char]0 + [char]13 + [char]0 + [char]0 + [char]0
    $pattern = 'Shockfront' + $separator + 'NuclearOption'
    $offset = $contents.IndexOf($pattern, [StringComparison]::Ordinal)
    if ($offset -lt 0 -or $contents.LastIndexOf($pattern, [StringComparison]::Ordinal) -ne $offset) {
        throw 'Could not identify the Unity profile metadata in this game build.'
    }
    $replacement = $latin.GetBytes($company + $separator + $product)
    if ($replacement.Length -ne $pattern.Length) { throw 'Invalid disposable profile metadata.' }
    [Array]::Copy($replacement, 0, $bytes, $offset, $replacement.Length)
    [IO.File]::WriteAllBytes($path, $bytes)
    [IO.File]::WriteAllText((Join-Path $stage 'NuclearOption_Data\app.info'), "$company`n$product`n")
}

function Compile-Probes {
    $plugins = Join-Path $stage 'BepInEx\plugins'
    [IO.Directory]::CreateDirectory($plugins) | Out-Null
    $mod = Join-Path $repo 'dist\SharedCrew.dll'
    Copy-Item -LiteralPath $mod -Destination $plugins
    $managed = Join-Path $gameData 'Managed'
    $refs = @(Get-ChildItem -LiteralPath $managed -Filter '*.dll' -File | ForEach-Object { '/reference:' + $_.FullName })
    $refs += @('/reference:' + $mod)
    $core = Join-Path $stage 'BepInEx\core'
    $refs += @('BepInEx.dll','0Harmony.dll') | ForEach-Object { '/reference:' + (Join-Path $core $_) }
    foreach ($source in 'MissionDriver','LiveFlightProbe','SpectatorViewProbe') {
        $dll = Join-Path $plugins ($source + '.dll')
        $inputs = @((Join-Path $PSScriptRoot ($source + '.cs')))
        if ($source -eq 'LiveFlightProbe') {
            $inputs += (Join-Path $PSScriptRoot 'FlightWire.cs')
        }
        & $compiler /nologo /noconfig /nostdlib+ /target:library /optimize+ "/out:$dll" @refs @inputs
        if ($LASTEXITCODE -ne 0) { throw "$source compilation failed." }
    }
}

function Invoke-Flight([string]$airframe, [int]$index) {
    $out = [IO.Directory]::CreateDirectory((Join-Path $results ("{0:D2}-{1}" -f $index, $airframe))).FullName
    $hostReport = Join-Path $stage 'SharedCrew.PrivateHostReport.txt'
    $flightReport = Join-Path $stage 'SharedCrew.LiveReport.txt'
    $report = if ($PrivateHost -and !$WireFlight) { $hostReport } else { $flightReport }
    $driver = Join-Path $stage 'SharedCrew.MissionReport.txt'
    $stop = Join-Path $stage 'SharedCrew.StopTest'
    foreach ($file in @($flightReport, $hostReport, $driver, $stop)) { if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) } }
    [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.Aircraft.txt'), $airframe)
    $log = Join-Path $out 'Unity.log'
    $arguments = '-screen-fullscreen 0 -screen-width 800 -screen-height 600 -popupwindow -logFile "' + $log + '"'
    $exe = Join-Path $stage 'NuclearOption.exe'
    $client = Start-Process -FilePath $exe -WorkingDirectory $stage -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $outcome = 'TIMEOUT'
    try {
        while ($clock.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
            if ([IO.File]::Exists($report)) {
                $end = Get-Content -LiteralPath $report -Tail 1 -ErrorAction SilentlyContinue
                if ($end -match 'RESULT (PASS|FAIL)') { $outcome = $Matches[1]; break }
            }
            if ([IO.File]::Exists($driver) -and (Select-String -LiteralPath $driver -Pattern 'DRIVER FAIL' -Quiet)) {
                $outcome = 'DRIVER FAIL'; break
            }
            if ($client.HasExited) { $outcome = 'CLIENT EXIT'; break }
            Start-Sleep -Milliseconds 300
        }
    } finally {
        [IO.File]::WriteAllText($stop, '')
        if (!$client.HasExited -and !$client.WaitForExit(6000)) {
            # This handle belongs only to the disposable executable started above.
            $client.Kill()
            $client.WaitForExit()
        }
        $client.Dispose()
        foreach ($file in @($flightReport, $hostReport, $driver, (Join-Path $stage 'BepInEx\LogOutput.log'))) {
            if ([IO.File]::Exists($file)) { Copy-Item -LiteralPath $file -Destination $out }
        }
        foreach ($picture in Get-ChildItem -LiteralPath $stage -Filter 'SharedCrew*.png' -File) {
            Move-Item -LiteralPath $picture.FullName -Destination $out
        }
    }
    Write-Host "$airframe   $outcome"
    [pscustomobject]@{Aircraft = $airframe; Outcome = $outcome; Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1)}
}

[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    foreach ($file in @('NuclearOption.exe','UnityPlayer.dll','UnityCrashHandler64.exe','steam_appid.txt','build-hash.txt')) {
        Copy-Item -LiteralPath (Join-Path $GameDir $file) -Destination $stage
    }
    foreach ($folder in @('NuclearOption_Data','MonoBleedingEdge','D3D12')) {
        Copy-Item -LiteralPath (Join-Path $GameDir $folder) -Destination $stage -Recurse
    }
    Set-TestProfile
    foreach ($file in @('winhttp.dll','doorstop_config.ini')) {
        Copy-Item -LiteralPath (Join-Path $loaderSource $file) -Destination $stage
    }
    $bep = [IO.Directory]::CreateDirectory((Join-Path $stage 'BepInEx')).FullName
    Copy-Item -LiteralPath (Join-Path $loaderSource 'BepInEx\core') -Destination $bep -Recurse
    Compile-Probes
    [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.LiveTest'), '')
    if ($Spectator) { [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.SpectatorTest'), '') }
    if ($WireFlight) { [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.WireTest'), '') }
    if ($PrivateHost) { [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.PrivateHostTest'), '') }
    if ($Capture) { [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.LiveCapture'), '') }
    $index = 0
    $runs = @(foreach ($airframe in $Aircraft) { Invoke-Flight $airframe (++$index) })
    $runs | Export-Csv -LiteralPath (Join-Path $results 'flights.csv') -NoTypeInformation
    Write-Host "Flight logs: $results"
    if ($runs.Where({$_.Outcome -ne 'PASS'}).Count) { throw 'One or more flights did not pass.' }
} finally {
    # These fresh, GUID-derived paths were checked before the first launch.
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stage)) -eq $scratch) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
    $low = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) 'LocalLow'
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($unityTestProfile)) -eq $low -and (Test-Path -LiteralPath $unityTestProfile)) {
        Remove-Item -LiteralPath $unityTestProfile -Recurse -Force
    }
    if ($prefs -eq ('HKCU:\Software\Crew' + $runId.Substring(0, 6)) -and (Test-Path -LiteralPath $prefs)) {
        Remove-Item -LiteralPath $prefs -Recurse -Force
    }
}
