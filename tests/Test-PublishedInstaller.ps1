[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string]$Repository = 'BoiMuscle/nuclear-option-shared-crew',
    [string]$ResultsDir
)

$ErrorActionPreference = 'Stop'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$temporary = !$ResultsDir
$testId = [Guid]::NewGuid().ToString('N')
if ($temporary) { $ResultsDir = Join-Path $tempRoot ("SharedCrewReleaseTest-" + $testId) }
$work = [IO.Path]::GetFullPath($ResultsDir)
if (Test-Path -LiteralPath $work) { throw "Choose a fresh test directory: $work" }
[void][IO.Directory]::CreateDirectory($work)
$oldGame = $env:SHAREDCREW_GAME_DIR
$oldPause = $env:SHAREDCREW_NO_PAUSE

function Get-LatestRelease {
    Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/latest" -UserAgent SharedCrew-ReleaseTest
}

try {
    # Only the directory markers are needed to test the Windows installation path.
    $game = Join-Path $work 'Test Steam Library\steamapps\common\Nuclear Option'
    $managed = [IO.Directory]::CreateDirectory((Join-Path $game 'NuclearOption_Data\Managed')).FullName
    [IO.File]::WriteAllBytes((Join-Path $game 'NuclearOption.exe'), [byte[]]@())
    [IO.File]::WriteAllBytes((Join-Path $managed 'Assembly-CSharp.dll'), [byte[]]@())
    $env:SHAREDCREW_GAME_DIR = $game
    $env:SHAREDCREW_NO_PAUSE = '1'
    $installer = Join-Path $work 'Install-SharedCrew.cmd'
    $download = "https://github.com/$Repository/releases/latest/download/Install-SharedCrew.cmd"

    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $release = Get-LatestRelease
        $tag = $release.tag_name
        if ($release.draft -or $release.prerelease -or $tag -notmatch '^v(\d+\.\d+\.\d+\.\d+)$') {
            throw "Unexpected stable release: $tag"
        }
        $version = $Matches[1]
        $packageName = "SharedCrew-$version.zip"
        $cmdAsset = @($release.assets | Where-Object name -CEQ 'Install-SharedCrew.cmd')
        $zipAsset = @($release.assets | Where-Object name -CEQ $packageName)
        if ($cmdAsset.Count -ne 1 -or $zipAsset.Count -ne 1) { throw "Release $tag is missing its installer or package." }
        Invoke-WebRequest -UseBasicParsing -Uri $download -OutFile $installer
        if ("sha256:$((Get-FileHash $installer).Hash)" -ine $cmdAsset[0].digest) {
            if ((Get-LatestRelease).tag_name -cne $tag) { continue }
            throw 'Downloaded installer digest differs from the GitHub release.'
        }
        & $installer
        if ($LASTEXITCODE -ne 0) { throw "Published one-click installer exited with $LASTEXITCODE." }
        $sentinel = Join-Path $game 'BepInEx\config\existing-test.cfg'
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($sentinel))
        [IO.File]::WriteAllText($sentinel, 'existing settings')
        & $installer
        if ($LASTEXITCODE -ne 0 -or [IO.File]::ReadAllText($sentinel) -cne 'existing settings') {
            throw 'Repeat installation failed or changed existing settings.'
        }
        if ((Get-LatestRelease).tag_name -cne $tag) { continue }

        $zip = Join-Path $work $packageName
        Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/$Repository/releases/download/$tag/$packageName" -OutFile $zip
        if ("sha256:$((Get-FileHash $zip).Hash)" -ine $zipAsset[0].digest) { throw 'Published ZIP digest mismatch.' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            $entry = $archive.GetEntry('BepInEx/plugins/SharedCrew/SharedCrew.dll')
            if (!$entry) { throw 'The release does not contain the expected mod.' }
            $bundled = $archive.GetEntry('Install-SharedCrew.cmd')
            if (!$bundled) { throw 'The release ZIP does not include its installer.' }
            $stream = $entry.Open()
            $sha = [Security.Cryptography.SHA256]::Create()
            try {
                $expected = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
                $cmdStream = $bundled.Open()
                try { $cmdHash = [BitConverter]::ToString($sha.ComputeHash($cmdStream)).Replace('-', '') }
                finally { $cmdStream.Dispose() }
                if ("sha256:$cmdHash" -ine $cmdAsset[0].digest) { throw 'Bundled installer differs from the standalone asset.' }
            }
            finally { $sha.Dispose(); $stream.Dispose() }
        } finally { $archive.Dispose() }
        $plugin = Join-Path $game 'BepInEx\plugins\SharedCrew\SharedCrew.dll'
        $core = Join-Path $game 'BepInEx\core\BepInEx.dll'
        if ((Get-FileHash -LiteralPath $plugin).Hash -ne $expected -or
            [Reflection.AssemblyName]::GetAssemblyName($plugin).Version -ne [version]$version -or
            [Reflection.AssemblyName]::GetAssemblyName($core).Version.Major -ne 5 -or
            ![IO.File]::Exists((Join-Path $game 'winhttp.dll'))) { throw 'Installed files failed verification.' }
        Write-Host "Verified the public installer for $tag, including repeat installation. Plugin SHA256 $expected."
        return
    }
    throw 'The stable release changed throughout verification. Retry against the latest release.'
} finally {
    $env:SHAREDCREW_GAME_DIR = $oldGame
    $env:SHAREDCREW_NO_PAUSE = $oldPause
    if ($temporary -and $work -eq (Join-Path $tempRoot ("SharedCrewReleaseTest-" + $testId))) {
        [IO.Directory]::Delete($work, $true)
    }
}
