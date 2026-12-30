[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')][string]$Version,
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dist = (Resolve-Path -LiteralPath $OutputDirectory).Path
$packageName = "SharedCrew-$Version.zip"
$dll = Join-Path $dist 'SharedCrew.dll'
$installerName = 'Install-SharedCrew.cmd'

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

# Read from the build inputs every time. The previous ZIP might already be a
# complete release from an earlier invocation in this output directory.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stage = Join-Path $dist ('.release-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
$assets = @($installerName, $packageName, 'SHA256SUMS.txt')
try {
    $installer = Join-Path $stage $installerName
    $package = Join-Path $stage $packageName
    & (Join-Path $repo 'installer\New-Installer.ps1') -Repository $Repository -OutputPath $installer
    $allowed = [ordered]@{
        'BepInEx/plugins/SharedCrew/SharedCrew.dll' = $dll
        'BepInEx/plugins/SharedCrew/README.md' = (Join-Path $repo 'README.md')
        'Install-SharedCrew.cmd' = $installer
    }
    $zip = [IO.Compression.ZipFile]::Open($package, 'Create')
    try {
        foreach ($name in $allowed.Keys) {
            $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $target = $entry.Open()
            try {
                $source = [IO.File]::OpenRead($allowed[$name])
                try { $source.CopyTo($target) } finally { $source.Dispose() }
            } finally { $target.Dispose() }
        }
    } finally { $zip.Dispose() }

    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        if ($zip.Entries.Count -ne $allowed.Count) { throw 'Unexpected release archive contents.' }
        foreach ($name in $allowed.Keys) {
            $entry = $zip.GetEntry($name)
            if (!$entry) { throw "Missing $name in release archive." }
            $stream = $entry.Open()
            try {
                if ((Get-StreamDigest $stream) -ne (Get-FileHash -LiteralPath $allowed[$name]).Hash) {
                    throw "The packaged $name differs from its build input."
                }
            } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }

    $lines = foreach ($file in $package, $installer) {
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $([IO.Path]::GetFileName($file))"
    }
    [IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS.txt'), (($lines -join "`n") + "`n"), [Text.Encoding]::ASCII)
    # Each rename is atomic on the same volume. The checksums are committed last.
    foreach ($asset in $assets) {
        $source = Join-Path $stage $asset
        $destination = Join-Path $dist $asset
        if ([IO.File]::Exists($destination)) {
            [IO.File]::Replace($source, $destination, [System.Management.Automation.Language.NullString]::Value)
        } else { [IO.File]::Move($source, $destination) }
    }
} finally {
    foreach ($asset in $assets) { [IO.File]::Delete((Join-Path $stage $asset)) }
    [IO.Directory]::Delete($stage)
}
Write-Host "Verified and prepared Shared Crew $Version for $Repository."
