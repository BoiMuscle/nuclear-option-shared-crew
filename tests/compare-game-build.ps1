[CmdletBinding()]
param(
    [string]$GameDir = (Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Nuclear Option'),
    [string]$Version = ([IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'VERSION'))).Trim()
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('SharedCrew-parity-' + [guid]::NewGuid().ToString('N'))
$native = Join-Path $scratch 'game'
$hosted = Join-Path $scratch 'contracts'
try {
    & (Join-Path $repo 'build.ps1') -GameDir $GameDir -Version $Version -OutputDirectory $native
    & (Join-Path $repo 'build.ps1') -UseReferenceContracts -GameDir (Join-Path $scratch 'no-game') -Version $Version -OutputDirectory $hosted
    foreach ($name in 'SharedCrew.dll', "SharedCrew-$Version.zip") {
        $expected = (Get-FileHash -LiteralPath (Join-Path $native $name)).Hash
        $actual = (Get-FileHash -LiteralPath (Join-Path $hosted $name)).Hash
        if ($expected -ne $actual) {
            throw "Game and CI build differ for $name. Update compiler contracts before releasing."
        }
        Write-Host "PASS licensed-game and hosted builds of $name are byte-identical ($actual)"
    }
} finally {
    if ([IO.Directory]::Exists($scratch)) { [IO.Directory]::Delete($scratch, $true) }
}
