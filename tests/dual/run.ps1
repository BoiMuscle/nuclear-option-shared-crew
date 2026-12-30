[CmdletBinding()]
param(
    [string]$GameDir = (Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Nuclear Option'),
    [string]$ResultsDir,
    [string]$PluginFile,
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9 -]{0,48}$')][string]$Aircraft = 'Darkreach',
    [ValidateRange(0,190)][int]$StartSpeedMps,
    [ValidateRange(40,600)][int]$TimeoutSeconds = 180,
    [switch]$ProcessOnly
)

$ErrorActionPreference = 'Stop'
$hasStartingSpeed = $PSBoundParameters.ContainsKey('StartSpeedMps')
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$scratch = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$low = Join-Path (Split-Path -Parent $env:LOCALAPPDATA) 'LocalLow'
$run = [guid]::NewGuid().ToString('N')
if (!$ResultsDir) { $ResultsDir = Join-Path $repo ('dist\dual-runs\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $run.Substring(0,6)) }
if ([IO.Directory]::Exists($ResultsDir) -and (Get-ChildItem -LiteralPath $ResultsDir -Force)) { throw 'Choose an empty evidence directory.' }
if (Get-Process -Name NuclearOption -ErrorAction SilentlyContinue) { throw 'A Nuclear Option session is already running.' }
$results = [IO.Directory]::CreateDirectory($ResultsDir).FullName
$plugin = Join-Path $repo 'dist\SharedCrew.dll'
if ($PluginFile) {
    # Snapshot the release before the local fixture setup can rebuild dist.
    $plugin = Join-Path $results 'SharedCrew.dll'
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $PluginFile) -Destination $plugin
}
$cache = Join-Path $scratch 'SharedCrewBuildCache'
$compiler = Join-Path $cache 'Roslyn-4.8.0\tasks\net472\csc.exe'
$loader = Join-Path $cache 'BepInEx-5.4.23.6'
& (Join-Path $repo 'build.ps1') -GameDir $GameDir
if (!(Test-Path -LiteralPath (Join-Path $loader 'winhttp.dll'))) { $loader = $GameDir }

function Write-RunLog([string]$Message) {
    $line = ([datetime]::UtcNow.ToString('O') + ' ' + $Message)
    Add-Content -LiteralPath (Join-Path $results 'run.log') -Value $line
    Write-Host $line
}

function New-Stage([string]$Role) {
    $id = [guid]::NewGuid().ToString('N')
    $company = 'Crew' + $id.Substring(0,6)
    $item = [pscustomobject]@{
        Id=$id; Role=$Role; Stage=(Join-Path $scratch ('SharedCrewDual-' + $id)); Company=$company
        Profile=(Join-Path $low $company); Prefs=('HKCU:\Software\' + $company)
        Out=([IO.Directory]::CreateDirectory((Join-Path $results $Role)).FullName)
        Product=('Flight' + $id.Substring(6,7)); Process=$null; First=0; Latest=0
    }
    foreach ($path in @($item.Stage, $item.Profile, $item.Prefs)) {
        if (Test-Path -LiteralPath $path) { throw 'Disposable stage or Unity profile already exists.' }
    }
    [IO.Directory]::CreateDirectory($item.Stage) | Out-Null
    return $item
}

function Install-Stage($Item) {
    $stage = $Item.Stage
    foreach ($name in 'NuclearOption.exe','UnityPlayer.dll','UnityCrashHandler64.exe','steam_appid.txt','build-hash.txt',
            'NuclearOption_Data','MonoBleedingEdge','D3D12') {
        Copy-Item -LiteralPath (Join-Path $GameDir $name) -Destination $stage -Recurse
    }
    # Isolate only Unity's company/product save names as in the single-client fixture.
    $metadata = Join-Path $stage 'NuclearOption_Data\globalgamemanagers'
    $bytes = [IO.File]::ReadAllBytes($metadata)
    $encoding = [Text.Encoding]::GetEncoding(28591)
    $contents = $encoding.GetString($bytes)
    $separator = [char]0 + [string][char]0 + [char]13 + [char]0 + [char]0 + [char]0
    $pattern = 'Shockfront' + $separator + 'NuclearOption'
    $offset = $contents.IndexOf($pattern, [StringComparison]::Ordinal)
    if ($offset -lt 0 -or $offset -ne $contents.LastIndexOf($pattern, [StringComparison]::Ordinal)) { throw 'Unrecognized Unity profile metadata.' }
    $replacement = $encoding.GetBytes($Item.Company + $separator + $Item.Product)
    if ($replacement.Length -ne $pattern.Length) { throw 'Unexpected profile name length.' }
    [Array]::Copy($replacement, 0, $bytes, $offset, $replacement.Length)
    [IO.File]::WriteAllBytes($metadata, $bytes)
    [IO.File]::WriteAllText((Join-Path $stage 'NuclearOption_Data\app.info'), ($Item.Company + "`n" + $Item.Product + "`n"))
    foreach ($file in 'winhttp.dll','doorstop_config.ini') {
        Copy-Item -LiteralPath (Join-Path $loader $file) -Destination $stage
    }
    $bep = [IO.Directory]::CreateDirectory((Join-Path $stage 'BepInEx')).FullName
    Copy-Item -LiteralPath (Join-Path $loader 'BepInEx\core') -Destination $bep -Recurse
    $plugins = [IO.Directory]::CreateDirectory((Join-Path $bep 'plugins')).FullName
    Copy-Item -LiteralPath $plugin -Destination $plugins
    $refs = @(Get-ChildItem -LiteralPath (Join-Path $GameDir 'NuclearOption_Data\Managed') -Filter '*.dll' -File |
        ForEach-Object { '/reference:' + $_.FullName })
    $refs += @('BepInEx.dll','0Harmony.dll') | ForEach-Object { '/reference:' + (Join-Path $bep ('core\' + $_)) }
    $refs += '/reference:' + (Join-Path $plugins 'SharedCrew.dll')
    $sources = @((Join-Path $PSScriptRoot '..\live\MissionDriver.cs'), (Join-Path $PSScriptRoot 'ProcessProbe.cs'))
    if (!$ProcessOnly) {
        $bridge = Join-Path $PSScriptRoot 'DualBridge.cs'
        $assembly = Join-Path $plugins 'DualBridge.dll'
        & $compiler /nologo /noconfig /nostdlib+ /target:library /optimize+ "/out:$assembly" @refs $bridge
        if ($LASTEXITCODE -ne 0) { throw "Test bridge compilation failed." }
        $sources += Join-Path $PSScriptRoot 'PanelProbe.cs'
        $refs += '/reference:' + $assembly
        [IO.File]::WriteAllLines((Join-Path $stage 'SharedCrew.DualTest.txt'), [string[]]@($Item.Role, $results, $run))
    }
    $dll = Join-Path $plugins 'SharedCrew.DualFixture.dll'
    & $compiler /nologo /noconfig /nostdlib+ /target:library /optimize+ "/out:$dll" @refs @sources
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed for $($Item.Role)." }
    foreach ($entry in @{
        'SharedCrew.LiveTest'=''; 'SharedCrew.Aircraft.txt'=$Aircraft
        'SharedCrew.DualRole.txt'=$Item.Role; 'SharedCrew.DualSession.txt'=$results
    }.GetEnumerator()) {
        [IO.File]::WriteAllText((Join-Path $stage $entry.Key), $entry.Value)
    }
    if ($Item.Role -eq 'operator') { [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.SpectatorTest'), '') }
    if ($hasStartingSpeed) { [IO.File]::WriteAllText((Join-Path $stage 'SharedCrew.StartSpeedMps.txt'), [string]$StartSpeedMps) }
}

function Remove-Stage($Item) {
    if ($Item.Id -notmatch '^[a-f0-9]{32}$') { throw 'Invalid test stage ID.' }
    $company = 'Crew' + $Item.Id.Substring(0,6)
    $expectedStage = Join-Path $scratch ('SharedCrewDual-' + $Item.Id)
    $expectedProfile = Join-Path $low $company
    if ([IO.Path]::GetFullPath($Item.Stage) -ne $expectedStage -or
        [IO.Path]::GetFullPath($Item.Profile) -ne $expectedProfile -or
        $Item.Company -ne $company -or $Item.Prefs -ne ('HKCU:\Software\' + $company)) {
        throw 'Disposable paths do not match this test stage.'
    }
    $errorsLeft = @()
    foreach ($target in @($expectedStage, $expectedProfile, $Item.Prefs)) {
        # Native DLLs may remain mapped briefly after the Unity process exits.
        for ($attempt = 1; $attempt -le 10 -and (Test-Path -LiteralPath $target); $attempt++) {
            try {
                Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop
                break
            } catch {
                if ($attempt -eq 10) { $errorsLeft += "$target ($($_.Exception.Message))" }
                else { Start-Sleep -Seconds 1 }
            }
        }
    }
    if ($errorsLeft.Count) { throw ('Could not remove disposable test paths: ' + ($errorsLeft -join ', ')) }
}

function Read-InFlight($Item) {
    $samples = Join-Path $Item.Out 'frames.tsv'
    if (!(Test-Path -LiteralPath $samples)) { return }
    $line = Get-Content -LiteralPath $samples -Tail 1 -ErrorAction SilentlyContinue
    if (!$line) { return }
    $fields = $line.Split("`t")
    if ($fields.Count -ne 7 -or $fields[1] -ne [string]$Item.Process.Id -or $fields[5] -ne 'True') { return }
    if (($fields[6] -eq '-') -ne ($Item.Role -eq 'operator')) { return }
    return [int]$fields[2]
}

function Test-UnstartedInput($Items, [string]$ErrorText) {
    # This exact focus failure occurs before Windows receives any activation click.
    if ($ErrorText -notmatch 'Could not verify activation click') { return $false }
    foreach ($item in $Items) {
        $state = Get-Content -LiteralPath (Join-Path $item.Out 'panel.json') -Raw | ConvertFrom-Json
        if ($state.pid -ne $item.Process.Id -or $state.role -ne 'Idle' -or $state.panel) { return $false }
        if (Select-String -LiteralPath (Join-Path $item.Out 'panel-events.txt') -Pattern 'Unity received F8|Unity button clicked:' -Quiet) {
            return $false
        }
    }
    return $true
}

$items = @()
$ui = $null
$retries = 0
try {
    foreach ($role in @('pilot','operator')) {
        $item = New-Stage $role
        $items += $item
        Install-Stage $item
    }
    Write-RunLog "Built two disposable retail copies for $Aircraft. ProcessOnly=$ProcessOnly. Plugin SHA256=$((Get-FileHash -LiteralPath $plugin).Hash)"
    foreach ($item in $items) {
        $log = Join-Path $item.Out 'Unity.log'
        $arguments = '-screen-fullscreen 0 -screen-width 800 -screen-height 600 -logFile "' + $log + '"'
        $windowStyle = if ($ProcessOnly) { 'Hidden' } else { 'Normal' }
        $item.Process = Start-Process -PassThru -FilePath (Join-Path $item.Stage 'NuclearOption.exe') -WorkingDirectory $item.Stage -ArgumentList $arguments -WindowStyle $windowStyle
        Write-RunLog "$($item.Role) PID $($item.Process.Id) started from $($item.Stage)"
    }
    $deadline = [datetime]::UtcNow.AddSeconds($TimeoutSeconds)
    $bothReady = $false
    while ([datetime]::UtcNow -lt $deadline) {
        $frames = @()
        $resident = [int64]0
        foreach ($item in $items) {
            if ($item.Process.HasExited) { throw "$($item.Role) exited with code $($item.Process.ExitCode) during the test. See Unity.log." }
            $item.Process.Refresh()
            $resident += $item.Process.WorkingSet64
            $driver = Join-Path $item.Stage 'SharedCrew.MissionReport.txt'
            if ((Test-Path -LiteralPath $driver) -and (Select-String -LiteralPath $driver -Pattern 'DRIVER FAIL' -Quiet)) { throw "$($item.Role) mission failed." }
            $frames += @(Read-InFlight $item)
        }
        if ($resident -gt 10GB) { throw 'The two clients exceeded the test working-set limit of 10 GiB.' }
        if ($frames.Count -eq 2 -and !$bothReady) {
            if (!$items[0].First) {
                for ($i=0; $i -lt 2; $i++) { $items[$i].First = $frames[$i] }
            } elseif ($frames[0] -gt $items[0].First + 2 -and $frames[1] -gt $items[1].First + 2) {
                $bothReady = $true
                Write-RunLog "Simultaneous in-mission frames pilot $($items[0].First)->$($frames[0]), operator $($items[1].First)->$($frames[1]); combined working set $([math]::Round($resident / 1GB,2)) GiB"
                if ($ProcessOnly) { break }
            }
        }
        if ($bothReady -and !$ui) {
            $drive = Join-Path $PSScriptRoot 'drive.ps1'
            $uiArgs = '-NoProfile -ExecutionPolicy Bypass -File "' + $drive + '" -Evidence "' + $results + '" -PilotId ' + $items[0].Process.Id + ' -OperatorId ' + $items[1].Process.Id
            $start = New-Object Diagnostics.ProcessStartInfo
            $start.FileName = (Get-Command powershell.exe -CommandType Application).Source
            $start.Arguments = $uiArgs
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            $ui = [Diagnostics.Process]::Start($start)
            $uiOutput = $ui.StandardOutput.ReadToEndAsync()
            $uiErrors = $ui.StandardError.ReadToEndAsync()
        }
        if ($ui -and $ui.HasExited) {
            $ui.WaitForExit()
            $proof = Join-Path $results 'input-test.txt'
            if ($ui.ExitCode -ne 0) {
                if ($retries -ge 3 -or !(Test-UnstartedInput $items $uiOutput.Result)) {
                    throw "Window input driver exited with $($ui.ExitCode). See driver-errors.log."
                }
                $retries++
                [IO.File]::AppendAllText((Join-Path $results 'driver.log'), $uiOutput.Result)
                [IO.File]::AppendAllText((Join-Path $results 'driver-errors.log'), $uiErrors.Result)
                $ui.Dispose()
                $ui = $null
                Write-RunLog "Retrying initial window activation ($retries/3). Both panels closed and both crews idle."
                Start-Sleep -Seconds 1
                continue
            }
            if (!(Test-Path -LiteralPath $proof) -or (Get-Content -LiteralPath $proof -Tail 1) -notmatch '\bRESULT PASS\b') {
                throw 'The UI driver did not record a passing end-to-end input test.'
            }
            break
        }
        Start-Sleep -Milliseconds 350
    }
    if (!$bothReady -or (!$ProcessOnly -and (!$ui -or !$ui.HasExited))) { throw 'Live test timed out. Inspect the process and mission logs.' }
    Write-RunLog 'RESULT PASS'
} catch {
    Write-RunLog ('RESULT FAIL ' + $_.Exception.Message)
    throw
} finally {
    $cleanupErrors = @()
    if ($ui) {
        if (!$ui.HasExited) { $ui.Kill(); $ui.WaitForExit() }
        [IO.File]::AppendAllText((Join-Path $results 'driver.log'), $uiOutput.Result)
        [IO.File]::AppendAllText((Join-Path $results 'driver-errors.log'), $uiErrors.Result)
        $ui.Dispose()
    }
    foreach ($item in $items) {
        if ($item.Process) { [IO.File]::WriteAllText((Join-Path $item.Stage 'SharedCrew.StopTest'), '') }
    }
    foreach ($item in $items) {
        if ($item.Process) {
            if (!$item.Process.HasExited -and !$item.Process.WaitForExit(10000)) {
                Write-RunLog "Forced shutdown of owned $($item.Role) process after ten seconds."
                $item.Process.Kill()
                $item.Process.WaitForExit()
            }
            Write-RunLog "$($item.Role) exited with code $($item.Process.ExitCode)"
            $item.Process.Dispose()
        }
        foreach ($file in 'SharedCrew.MissionReport.txt','SharedCrew.DualReport.txt','BepInEx\LogOutput.log') {
            $path = Join-Path $item.Stage $file
            if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $item.Out }
        }
        try { Remove-Stage $item } catch { $cleanupErrors += $_.Exception.Message }
    }
    Write-Host "Evidence: $results"
    if ($cleanupErrors.Count) { throw ($cleanupErrors -join [Environment]::NewLine) }
}
