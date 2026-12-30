[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Evidence,
    [Parameter(Mandatory)][int]$PilotId,
    [Parameter(Mandatory)][int]$OperatorId
)

$ErrorActionPreference = 'Stop'
$Evidence = (Resolve-Path -LiteralPath $Evidence).Path
if (!$IsWindows -and $PSVersionTable.PSEdition -eq 'Core') { throw 'The game input driver requires Windows.' }
if ($PilotId -eq $OperatorId) { throw 'Two different game processes are required.' }
if (!('GameWindowInput' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'GameWindowInput.cs') }
$ids = @{ pilot = $PilotId; operator = $OperatorId }
$windows = @{}
$logPath = Join-Path $Evidence 'input-test.txt'
[IO.File]::WriteAllText((Join-Path $Evidence 'input-driver.pid'), [string]$PID)
function Record([string]$message) {
    $line = [DateTime]::UtcNow.ToString('o') + ' ' + $message
    [IO.File]::AppendAllText($logPath, $line + [Environment]::NewLine)
    Write-Host $line
}

function Read-Panel([string]$side) {
    $path = Join-Path (Join-Path $Evidence $side) 'panel.json'
    if (![IO.File]::Exists($path)) { return }
    for ($attempt = 0; ; $attempt++) {
        try {
            $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
            break
        } catch {
            if ($_.Exception.GetBaseException() -isnot [IO.IOException] -or $attempt -ge 10) { throw }
            Start-Sleep -Milliseconds 15
        }
    }
    $reader = [IO.StreamReader]::new($stream)
    try { $state = $reader.ReadToEnd() | ConvertFrom-Json }
    finally { $reader.Dispose() }
    if ($state.pid -ne $ids[$side]) { throw "$side panel report belongs to PID $($state.pid)." }
    $state
}

function Wait-Panel([string]$side, [string]$description, [scriptblock]$condition, [int]$seconds = 12, [switch]$KeepFocus) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $refocused = $false
    do {
        if (!(Get-Process -Id $ids[$side] -ErrorAction SilentlyContinue)) { throw "$side game exited during $description." }
        $state = Read-Panel $side
        $foreground = !$KeepFocus -or [GameWindowInput]::GetForegroundWindow() -eq $windows[$side]
        if ($foreground -and $state -and (& $condition $state)) { return $state }
        if (!$foreground -and !$refocused) {
            $method = [GameWindowInput]::FocusGame($windows[$side])
            Record "Refocused $side PID $($ids[$side]) using $method during $description."
            $refocused = $true
        }
        Start-Sleep -Milliseconds 90
    } while ($timer.Elapsed.TotalSeconds -lt $seconds)
    $snapshot = if ($state) { $state | ConvertTo-Json -Depth 4 -Compress } else { 'no panel report' }
    throw "Timed out waiting for $side $description. $snapshot"
}

function Focus-Game([string]$side) {
    $window = $windows[$side]
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try { $method = [GameWindowInput]::FocusGame($window); break }
        catch {
            Record "$side foreground attempt $attempt failed. $($_.Exception.GetBaseException().Message)"
            if ($attempt -ge 3) { throw }
            # Use Windows' accessibility focus operation for this particular game window.
            try {
                Add-Type -AssemblyName UIAutomationClient
                [System.Windows.Automation.AutomationElement]::FromHandle($window).SetFocus()
            } catch { }
            Start-Sleep -Milliseconds 270
        }
    }
    Record "Focused $side PID $($ids[$side]) using $method."
    $null = Wait-Panel $side 'foreground focus' { param($s) $s.focused }
    Start-Sleep -Milliseconds 240
}

function Invoke-GameInput([string]$side, [string]$action, [scriptblock]$send) {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try { return (& $send) }
        catch {
            $failure = $_.Exception.GetBaseException()
            if ($failure -isnot [GameWindowInput+InputNotSentException] -or $attempt -eq 3) { throw }
            Record "$side $action attempt $attempt sent no input. $($failure.Message)"
            Focus-Game $side
        }
    }
}

function Open-Panel([string]$side) {
    Focus-Game $side
    $before = Invoke-GameInput $side 'F8' {
        $state = Read-Panel $side
        if (!$state.lobby -or $state.panel) { throw "Expected a closed $side panel in an active session before F8." }
        [GameWindowInput]::F8($windows[$side])
        $state
    }
    $null = Wait-Panel $side 'F8 panel and rendered controls' {
        param($s) $s.panel -and $s.focused -and $s.panelFrame -gt $before.frame -and $s.controls.Count -gt 0
    } -KeepFocus
    Record "$side PID $($ids[$side]) opened the crew panel with Windows F8."
}

function Click-Control([string]$side, [string]$label, [switch]$Seat) {
    $seatPattern = '*   ' + [char]0xb7 + '   *'
    Invoke-GameInput $side $label {
        $state = Wait-Panel $side "visible button '$label'" {
            param($s)
            if (!$s.focused -or !$s.panel -or $s.frame - $s.panelFrame -gt 6) { return $false }
            if ($Seat) { return @($s.controls | Where-Object { $_.label -like $seatPattern }).Count -eq 1 }
            return @($s.controls | Where-Object label -eq $label).Count -eq 1
        } -KeepFocus
        $button = if ($Seat) { $state.controls | Where-Object { $_.label -like $seatPattern } }
                  else { $state.controls | Where-Object label -eq $label }
        [GameWindowInput]::Click($windows[$side], $button.x, $button.y, $state.width, $state.height)
        Record "$side PID $($ids[$side]) clicked '$($button.label)' at ($($button.x), $($button.y)) in $($state.width)x$($state.height)."
    }
}

function Next-FireStation($current) {
    Open-Panel 'operator'
    Click-Control 'operator' 'Next weapon'
    $next = Wait-Panel 'pilot' 'selected alternate station' { param($s) $s.role -eq 'Pilot' -and $s.station -ge 0 -and $s.station -ne $current.station }
    $closeLabel = 'Close panel  ' + [char]0xb7 + '  F8'
    Click-Control 'operator' $closeLabel
    $null = Wait-Panel 'operator' 'closed controls and active cockpit' { param($s) $s.inSeat -and !$s.panel }
    return $next
}

function Select-FireStation($initialStation, [switch]$AlignedOnly) {
    $current = $initialStation
    for ($i = 0; $i -lt $initialStation.stationCount; $i++) {
        # A turret checks its own gun safety separately from the station's ammunition
        # and cooldown. Let it slew toward the operator's normal camera direction.
        $settle = [Diagnostics.Stopwatch]::StartNew()
        do {
            $sample = Read-Panel 'pilot'
            if ($sample.role -ne 'Pilot' -or $sample.station -ne $current.station) {
                throw 'The assigned pilot or selected station changed before the fire check.'
            }
            if ($sample.readyToFire -and $sample.ammo -gt 0 -and !$sample.aimSafetyOn) {
                Record "Testing stock '$($sample.stationName)' with aim safety off and turret error $($sample.turretErrorDegrees) degrees."
                return $sample
            }
            if (!$AlignedOnly -and $sample.readyToFire -and $sample.isGun -and $sample.aimSafetyOn -and (Read-Panel 'operator').look) {
                Record "Stock gun '$($sample.stationName)' is inhibited at $($sample.turretErrorDegrees) degrees. Testing native head movement."
                return $sample
            }
            if (!$sample.hasAimSafety) { break }
            Start-Sleep -Milliseconds 110
        } while ($settle.Elapsed.TotalSeconds -lt 1.6)
        $camera = (Read-Panel 'operator').cameraForward -join ','
        Record "Station '$($sample.stationName)' unavailable for stock firing: ready=$($sample.readyToFire), gun safety=$($sample.aimSafetyOn), on target=$($sample.turretOnTarget), error=$($sample.turretErrorDegrees) degrees, barrel=($($sample.barrelForward -join ',')), camera=($camera)."
        if ($i + 1 -eq $initialStation.stationCount) { break }
        $current = Next-FireStation $current
    }
    throw 'No selected conventional station was available to fire under its native safety.'
}

function Dot-Vector($a, $b) {
    return [double]$a[0] * $b[0] + [double]$a[1] * $b[1] + [double]$a[2] * $b[2]
}

function Aim-StockGun($initial, $operatorState) {
    $binding = $operatorState.look
    $changed = $false
    $leftRight = 1
    $upDown = 1
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Record "Aiming across independent local aircraft poses. Pilot barrel ($($initial.barrelForward -join ',')), operator camera ($($operatorState.cameraForward -join ','))."
    if ($binding.center -and ([math]::Abs($operatorState.pan) -gt 25 -or [math]::Abs($operatorState.tilt) -gt 25)) {
        [GameWindowInput]::LookKeyPulse($windows.operator, $binding.center, 90)
    }
    do {
        $actual = Read-Panel 'pilot'
        $eye = Read-Panel 'operator'
        if ($actual.station -ne $initial.station -or !$eye.inSeat -or $eye.panel -or !$eye.focused) {
            throw 'The selected gun or focused operator view changed during head movement.'
        }
        if ($changed -and !$actual.aimSafetyOn -and $actual.turretOnTarget) {
            Record "PASS native cockpit aim cleared '$($actual.stationName)' gun safety, onTarget=$($actual.turretOnTarget), error=$($actual.turretErrorDegrees) degrees, head pan/tilt $($eye.pan)/$($eye.tilt)."
            return $true
        }
        $forward = Dot-Vector $actual.barrelForward $eye.cameraForward
        $right = Dot-Vector $actual.barrelForward $eye.cameraRight
        $up = Dot-Vector $actual.barrelForward $eye.cameraUp
        $yaw = [math]::Atan2($right, $forward) * 180 / [math]::PI
        $pitchDown = -[math]::Atan2($up, [math]::Sqrt($forward*$forward + $right*$right)) * 180 / [math]::PI
        $pan = [math]::Abs($yaw) -ge [math]::Abs($pitchDown)
        $angle = if ($pan) { $yaw } else { $pitchDown }
        $direction = [math]::Sign($angle)
        if ($direction -eq 0) { $direction = 1 }
        if ($pan) {
            $sign = $direction * $leftRight
            $key = if ($sign -gt 0) { $binding.panPositive } else { $binding.panNegative }
            $mouse = $binding.mousePan
        } else {
            $sign = $direction * $upDown
            if ($binding.invertPitch) { $sign = -$sign }
            $key = if ($sign -gt 0) { $binding.tiltPositive } else { $binding.tiltNegative }
            $mouse = $binding.mouseTilt
        }
        if ($key) {
            $rate = 120 * [math]::Max(0.1, [double]$binding.sensitivity)
            $ms = [int][math]::Min(400, [math]::Max(65, 1000 * [math]::Abs($angle) / $rate))
            [GameWindowInput]::LookKeyPulse($windows.operator, $key, $ms)
            $used = "$key for $ms ms"
        } elseif ($mouse) {
            $pixels = $sign * [int][math]::Min(100, [math]::Max(10, 2 * [math]::Abs($angle)))
            if ($pan) { [GameWindowInput]::LookMouse($windows.operator, $pixels, 0) }
            else { [GameWindowInput]::LookMouse($windows.operator, 0, $pixels) }
            $used = "relative mouse $pixels"
        } else { throw 'The active control map has no supported binding for this cockpit look axis.' }
        Start-Sleep -Milliseconds 155
        $after = Wait-Panel 'operator' 'native head movement sample' { param($s) $s.frame -gt $eye.frame -and $s.inSeat -and $s.focused } 3
        $delta = if ($pan) { $after.pan - $eye.pan } else { $after.tilt - $eye.tilt }
        if ([math]::Abs($delta) -gt 0.15) {
            $changed = $true
            if ([math]::Sign($delta) -ne $direction) {
                if ($pan) { $leftRight = -$leftRight } else { $upDown = -$upDown }
            }
        }
        Record "Look input $used, native head pan/tilt $($eye.pan)/$($eye.tilt) -> $($after.pan)/$($after.tilt), safety=$($actual.aimSafetyOn), barrel error=$($actual.turretErrorDegrees)."
    } while ($clock.Elapsed.TotalSeconds -lt 9)
    Record "The stock gun did not align during native head movement. Last gun safety=$($actual.aimSafetyOn), error=$($actual.turretErrorDegrees) degrees, native head changed=$changed."
    return $false
}

function Test-FireStation($pilot) {
    $triggerStarted = $false
    $lookHeld = $null
    try {
        $startFrame = (Read-Panel 'operator').frame
        $armed = Wait-Panel 'operator' 'unpressed fire control' {
            param($s)
            $s.frame -gt $startFrame -and $s.role -eq 'Operator' -and $s.inSeat -and !$s.panel -and
                $s.spaceFires -and $s.controlsClear -and $s.focused -and $s.neutralFrames -ge 2 -and
                !$s.mustRelease -and !$s.firePressed -and !$s.sentHeld
        } -KeepFocus
        Record "Stock Fire armed, neutral frames $($armed.neutralFrames), pilot turret error $($pilot.turretErrorDegrees) degrees."
        if ($pilot.aimSafetyOn) {
            Record "Active native look bindings: $($armed.look | ConvertTo-Json -Compress)"
            if ($armed.look.virtualJoystick) {
                if (!$armed.look.modifier) { throw 'The active Free Look modifier has no supported desktop binding.' }
                [GameWindowInput]::LookControl($windows.operator, $armed.look.modifier, $true)
                $lookHeld = $armed.look.modifier
            }
            if (!(Aim-StockGun $pilot $armed)) { return $false }
        }
        if ($lookHeld -ne 'Space') {
            [GameWindowInput]::SpaceDown($windows.operator)
            $triggerStarted = $true
        }
        $fired = Wait-Panel 'pilot' 'stock ammunition consumption' {
            param($s) $s.accepting -and $s.station -eq $pilot.station -and $s.ammo -lt $pilot.ammo
        } 6
        Record "PASS operator's stock Space binding consumed pilot ammunition $($pilot.ammo) -> $($fired.ammo)."
        return $true
    } finally {
        try { if ($triggerStarted) { [GameWindowInput]::SpaceUp() } }
        finally { if ($lookHeld) { [GameWindowInput]::LookControl($windows.operator, $lookHeld, $false) } }
    }
}

$oldDpi = [GameWindowInput]::SetThreadDpiAwarenessContext([IntPtr](-4))
$oldWindow = [GameWindowInput]::GetForegroundWindow()
$oldPoint = New-Object 'GameWindowInput+Point'
$havePoint = [GameWindowInput]::GetCursorPos([ref]$oldPoint)
try {
    foreach ($side in 'pilot','operator') {
        $owned = Get-Process -Id $ids[$side]
        if ($owned.ProcessName -ne 'NuclearOption') { throw "$side process is not Nuclear Option." }
        $windows[$side] = [GameWindowInput]::Find($ids[$side])
        if ($windows[$side] -eq [IntPtr]::Zero) { throw "$side PID $($ids[$side]) has no Unity player window." }
        $null = Wait-Panel $side 'crew transport and idle seat' { param($s) $s.lobby -and $s.role -eq 'Idle' } 45
    }
    [GameWindowInput]::Tile($windows.pilot, $windows.operator)
    Record "Two Unity player windows found, pilot PID $PilotId and operator PID $OperatorId."
    Open-Panel 'operator'
    Click-Control 'operator' 'available aircraft and pilot' -Seat
    $request = Wait-Panel 'operator' 'sent request' { param($s) $s.role -eq 'Asking' }
    $null = Wait-Panel 'pilot' 'matching request' { param($s) $s.role -eq 'Requested' -and $s.session -eq $request.session }
    Open-Panel 'pilot'
    Click-Control 'pilot' 'Accept operator'
    $null = Wait-Panel 'pilot' 'accepted, locally flown aircraft' { param($s) $s.role -eq 'Pilot' -and $s.localPilot -and $s.session -eq $request.session }
    Focus-Game 'operator'
    $seat = Wait-Panel 'operator' 'native second cockpit' {
        param($s) $s.role -eq 'Operator' -and $s.inSeat -and !$s.localPilot -and !$s.panel -and
            $s.eyeDistance -ge 0 -and $s.eyeDistance -lt 1.25 -and $s.session -eq $request.session -and
            [IO.File]::Exists((Join-Path $Evidence 'operator\cockpit.png'))
    }
    $pilot = Wait-Panel 'pilot' 'active operator controls' { param($s) $s.role -eq 'Pilot' -and $s.accepting -and $s.localPilot }
    Record "PASS second-seat join, paired session $($seat.session), aircraft '$($seat.aircraft)', camera $($seat.eyeDistance) m from crew eye, pilot retained flight authority."
    $weaponErrors = [Collections.Generic.List[string]]::new()
    if ($pilot.stationCount -gt 0) {
        try {
            $tried = [Collections.Generic.HashSet[int]]::new()
            while ($true) {
                $pilot = Select-FireStation $pilot -AlignedOnly:($tried.Count -gt 0)
                if (!$tried.Add($pilot.station)) { throw 'No remaining stocked conventional station could complete the fire test.' }
                if (Test-FireStation $pilot) { break }
                Record "Gun '$($pilot.stationName)' stayed inhibited. Trying the next real station in the operator panel."
                if ($tried.Count -ge $pilot.stationCount) { throw 'All tested guns stayed inhibited.' }
                $pilot = Next-FireStation $pilot
            }
        } catch {
            $weaponErrors.Add($_.Exception.Message)
            Record "FAIL stock Fire: $($_.Exception.Message)"
        }
    } else { Record 'No weapon stations in this test loadout.' }
    if ((Read-Panel 'operator').panel) { Focus-Game 'operator' } else { Open-Panel 'operator' }
    $pilot = Read-Panel 'pilot'
    if ($pilot.stationCount -gt 1) {
        try {
            $initial = Wait-Panel 'operator' 'initial rendered weapon name' {
                param($s)
                $live = Read-Panel 'pilot'
                $live.station -eq $pilot.station -and $live.session -eq $s.session -and
                    $s.weapon -eq $live.stationName -and $s.panelWeapon -eq $live.stationName
            }
            Click-Control 'operator' 'Next weapon'
            $changed = Wait-Panel 'pilot' 'weapon station change' { param($s) $s.accepting -and $s.station -ge 0 -and $s.station -ne $pilot.station }
            Record "PASS operator button changed the pilot's live weapon station from $($pilot.station) to $($changed.station)."
            $received = Wait-Panel 'operator' 'updated rendered weapon name' {
                param($s)
                $live = Read-Panel 'pilot'
                $live.station -eq $changed.station -and $live.session -eq $s.session -and
                    $s.panelWeapon -eq $live.stationName -and $s.weapon -eq $live.stationName
            }
            Record "PASS pilot's new weapon rendered in the operator panel: '$($received.panelWeapon)' (previous '$($initial.panelWeapon)')."
        } catch {
            $weaponErrors.Add($_.Exception.Message)
            Record "FAIL weapon station: $($_.Exception.Message)"
        }
    } else {
        Record "Station cycling skipped for this loadout ($($pilot.stationCount) stations)."
    }
    Click-Control 'operator' 'Leave weapons seat'
    $null = Wait-Panel 'operator' 'left cockpit' { param($s) $s.role -eq 'Idle' -and !$s.inSeat }
    $null = Wait-Panel 'pilot' 'released operator controls' { param($s) $s.role -eq 'Idle' -and !$s.accepting }
    Record 'PASS operator left the weapons seat and pilot and operator both returned to Idle.'
    if ($weaponErrors.Count) { throw ($weaponErrors -join ' | ') }
    Record 'RESULT PASS'
} catch {
    Record "RESULT FAIL $($_.Exception.Message)"
    throw
} finally {
    if ($oldWindow -ne [IntPtr]::Zero -and $windows.Values -contains [GameWindowInput]::GetForegroundWindow()) {
        $null = [GameWindowInput]::Focus($oldWindow)
        if ($havePoint) { $null = [GameWindowInput]::SetCursorPos($oldPoint.X, $oldPoint.Y) }
    }
    if ($oldDpi -ne [IntPtr]::Zero) { $null = [GameWindowInput]::SetThreadDpiAwarenessContext($oldDpi) }
}
