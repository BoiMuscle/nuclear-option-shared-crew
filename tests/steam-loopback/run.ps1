param([string]$GameDir = (Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Nuclear Option'))

$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'NuclearOption_Data\Managed'
$native = Join-Path $GameDir 'NuclearOption_Data\Plugins\x86_64\steam_api64.dll'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$protocol = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'CrewProtocol.cs'
$stagingParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$testDir = Join-Path $stagingParent ('SharedCrewSocketTest-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testDir) | Out-Null
try {
    Copy-Item -LiteralPath $native -Destination $testDir
    foreach ($file in 'com.rlabrecque.steamworks.net.dll', 'UnityEngine.CoreModule.dll') {
        Copy-Item -LiteralPath (Join-Path $managed $file) -Destination $testDir
    }
    Copy-Item -LiteralPath (Join-Path $GameDir 'steam_appid.txt') -Destination $testDir
    $exe = Join-Path $testDir 'CrewLoopback.exe'
    $reference = '/reference:' + (Join-Path $testDir 'com.rlabrecque.steamworks.net.dll')
    & $compiler /nologo /target:exe /platform:x64 '/warn:4' "/out:$exe" $reference $protocol (Join-Path $PSScriptRoot 'Program.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Loopback test compilation failed.' }
    Push-Location -LiteralPath $testDir
    try {
        & $exe
        if ($LASTEXITCODE -ne 0) { throw 'Steam loopback test failed.' }
    } finally { Pop-Location }
} finally {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($testDir)) -eq $stagingParent) {
        Remove-Item -LiteralPath $testDir -Recurse -Force
    }
}
