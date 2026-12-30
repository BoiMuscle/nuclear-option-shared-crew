[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')][string]$Version,
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dist = (Resolve-Path -LiteralPath $OutputDirectory).Path
$package = Join-Path $dist "SharedCrew-$Version.zip"
$dll = Join-Path $dist 'SharedCrew.dll'
$installer = Join-Path $dist 'Install-SharedCrew.cmd'

function Get-StreamDigest([IO.Stream]$Stream) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($Stream)).Replace('-', '') }
    finally { $algorithm.Dispose() }
}

# Inspect package contents as data. The game and the compiled plugin are never loaded here.
$expectedVersion = if (($Version -split '\.').Count -eq 3) { "$Version.0" } else { $Version }
$identity = [Reflection.AssemblyName]::GetAssemblyName($dll)
if ($identity.Name -cne 'SharedCrew' -or $identity.Version.ToString() -cne $expectedVersion) {
    throw "The compiled plugin does not match the requested version $Version."
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $prefix = 'BepInEx/plugins/SharedCrew/'
    $allowed = [ordered]@{ 'SharedCrew.dll' = $dll; 'README.md' = (Join-Path $repo 'README.md') }
    if ($zip.Entries.Count -ne $allowed.Count) { throw 'Unexpected release archive contents.' }
    foreach ($name in $allowed.Keys) {
        $entry = $zip.GetEntry($prefix + $name)
        if (!$entry) { throw "Missing $name in release archive." }
        $stream = $entry.Open()
        try {
            if ((Get-StreamDigest $stream) -ne (Get-FileHash -LiteralPath $allowed[$name]).Hash) {
                throw "The packaged $name differs from its build input."
            }
        } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }

& (Join-Path $repo 'installer\New-Installer.ps1') -Repository $Repository -OutputPath $installer
$lines = foreach ($file in $package, $installer) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($file))"
}
[IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS.txt'), (($lines -join "`n") + "`n"), [Text.Encoding]::ASCII)
Write-Host "Verified and prepared Shared Crew $Version for $Repository."
