# Run from the project root with .\tests\run.ps1
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$testProgram = Join-Path ([IO.Path]::GetTempPath()) ('SharedCrewTests-' + [guid]::NewGuid() + '.exe')
$protocol = Join-Path (Split-Path -Parent $PSScriptRoot) 'CrewProtocol.cs'
$tests = Join-Path $PSScriptRoot 'CrewProtocolTests.cs'
try {
    & $compiler /nologo /warn:4 /target:exe "/out:$testProgram" $protocol $tests
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the crew protocol tests.' }
    & $testProgram
    if ($LASTEXITCODE -ne 0) { throw 'Crew protocol tests failed.' }
} finally {
    if ([IO.File]::Exists($testProgram)) { [IO.File]::Delete($testProgram) }
}
