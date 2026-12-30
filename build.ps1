[CmdletBinding()]
param(
    [string]$GameDir = $(Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Nuclear Option'),
    [string]$BepInExCore,
    [switch]$UseReferenceContracts,
    [string]$Version = ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VERSION'))).Trim(),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
$cache = Join-Path ([IO.Path]::GetTempPath()) 'SharedCrewBuildCache'
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*))?$' -or
    @($Version.Split('.') | Where-Object { $_.Length -gt 5 -or [long]$_ -gt 65534 }).Count) {
    throw 'Version must contain three or four integer components from 0 through 65534.'
}

# Fetch compiler and loader references once, outside the game and the repository.
function Get-BuildTool {
    param([string]$Name, [string]$Url, [string]$Hash, [string]$Entry)
    $destination = Join-Path $cache $Name
    $entryPath = Join-Path $destination $Entry
    if (Test-Path -LiteralPath $entryPath -PathType Leaf) { return $entryPath }

    $temp = Join-Path $cache ([guid]::NewGuid().ToString('N'))
    $archive = "$temp.zip"
    [IO.Directory]::CreateDirectory($temp) | Out-Null
    try {
        Write-Host "Downloading $Name"
        Invoke-WebRequest -Uri $Url -OutFile $archive -UseBasicParsing
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $Hash) {
            throw "Unexpected download hash for $Name."
        }
        Expand-Archive -LiteralPath $archive -DestinationPath $temp -Force
        if (-not (Test-Path -LiteralPath (Join-Path $temp $Entry) -PathType Leaf)) {
            throw "The package $Name does not contain $Entry."
        }
        try { [IO.Directory]::Move($temp, $destination) }
        catch [IO.IOException] {
            if (-not (Test-Path -LiteralPath $entryPath -PathType Leaf)) { throw }
        }
    } finally {
        if (Test-Path -LiteralPath $archive) { [IO.File]::Delete($archive) }
        # $temp is exclusively this invocation's newly created GUID directory.
        if ([IO.Directory]::Exists($temp) -and ([IO.Path]::GetDirectoryName($temp) -eq $cache)) {
            [IO.Directory]::Delete($temp, $true)
        }
    }
    return $entryPath
}

$managed = Join-Path $GameDir 'NuclearOption_Data\Managed'
if (-not $UseReferenceContracts -and -not (Test-Path -LiteralPath (Join-Path $managed 'Assembly-CSharp.dll'))) {
    throw 'Set -GameDir to the Nuclear Option installation containing NuclearOption_Data.'
}
$compiler = Get-BuildTool 'Roslyn-4.8.0' `
    'https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/4.8.0/microsoft.net.compilers.toolset.4.8.0.nupkg' `
    '37333F4F1E2CE55E621355D6DA651DC23D4CB5F94A8F76B9478816E87F110AD9' 'tasks\net472\csc.exe'
if (-not $BepInExCore) {
    $BepInExCore = Join-Path $GameDir 'BepInEx\core'
    if ($UseReferenceContracts -or -not (Test-Path -LiteralPath (Join-Path $BepInExCore 'BepInEx.dll'))) {
        $loader = Get-BuildTool 'BepInEx-5.4.23.6' `
            'https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip' `
            '6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755' 'BepInEx\core\BepInEx.dll'
        $BepInExCore = Split-Path -Parent $loader
    }
}

$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File)
$src = Join-Path $PSScriptRoot 'src'
if (Test-Path -LiteralPath $src) {
    $sources += @(Get-ChildItem -LiteralPath $src -Recurse -Filter '*.cs' -File)
}
if ($sources.Count -eq 0) { throw 'No SharedCrew source files found.' }
$sources = @($sources | Sort-Object FullName)

$scratch = Join-Path ([IO.Path]::GetTempPath()) ('SharedCrew-compile-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
$dist = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
[IO.Directory]::CreateDirectory($dist) | Out-Null
$output = Join-Path $dist 'SharedCrew.dll'
try {
    $referencePaths = if ($UseReferenceContracts) {
        & (Join-Path $PSScriptRoot 'ci\New-ReferenceContracts.ps1') -Compiler $compiler -OutputDirectory $scratch
    } else {
        @(
            'mscorlib', 'netstandard', 'System', 'System.Core', 'System.Runtime',
            'Assembly-CSharp', 'Assembly-CSharp-firstpass', 'Rewired_Core',
            'Mirage', 'Mirage.SocketLayer', 'com.rlabrecque.steamworks.net',
            'UnityEngine', 'UnityEngine.CoreModule', 'UnityEngine.IMGUIModule',
            'UnityEngine.InputLegacyModule', 'UnityEngine.PhysicsModule', 'UnityEngine.UI', 'Unity.InputSystem'
        ) | ForEach-Object { Join-Path $managed "$_.dll" }
    }
    $references = @($referencePaths | ForEach-Object { '/reference:' + $_ })
    $references += @('BepInEx.dll', '0Harmony.dll') | ForEach-Object {
        '/reference:' + (Join-Path $BepInExCore $_)
    }

    $versionSource = Join-Path $scratch 'SharedCrewBuild.cs'
    $versionCode = @"
[assembly: System.Reflection.AssemblyVersion("$Version")]
[assembly: System.Reflection.AssemblyInformationalVersion("$Version")]
namespace SharedCrew { internal static class SharedCrewBuild { internal const string Version = "$Version"; } }
"@
    [IO.File]::WriteAllText($versionSource, $versionCode)
    $pathMap = "/pathmap:$PSScriptRoot=/_/src,$scratch=/_/generated"
    & $compiler /nologo /noconfig /nostdlib+ /target:library /deterministic+ /optimize+ /langversion:9 $pathMap "/out:$output" @references $sources.FullName $versionSource
    if ($LASTEXITCODE -ne 0) { throw 'SharedCrew compilation failed.' }
    Write-Host "Built $output"
} finally {
    if ([IO.Directory]::Exists($scratch)) { [IO.Directory]::Delete($scratch, $true) }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = Join-Path $dist "SharedCrew-$Version.zip"
$temporaryPackage = Join-Path $dist ([guid]::NewGuid().ToString('N') + '.zip')
try {
    $zip = [IO.Compression.ZipFile]::Open($temporaryPackage, 'Create')
    try {
        foreach ($file in @($output, (Join-Path $PSScriptRoot 'README.md'))) {
            $entry = 'BepInEx/plugins/SharedCrew/' + [IO.Path]::GetFileName($file)
            $item = $zip.CreateEntry($entry, [IO.Compression.CompressionLevel]::Optimal)
            $item.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $target = $item.Open()
            try {
                $inputFile = [IO.File]::OpenRead($file)
                try { $inputFile.CopyTo($target) } finally { $inputFile.Dispose() }
            } finally { $target.Dispose() }
        }
    } finally { $zip.Dispose() }
    if ([IO.File]::Exists($package)) {
        [IO.File]::Replace($temporaryPackage, $package, [System.Management.Automation.Language.NullString]::Value)
    }
    else { [IO.File]::Move($temporaryPackage, $package) }
} finally {
    if ([IO.File]::Exists($temporaryPackage)) { [IO.File]::Delete($temporaryPackage) }
}
Write-Host "Packaged $package"
