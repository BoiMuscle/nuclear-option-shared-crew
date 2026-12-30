# Installer source and test entry points. New-Installer.ps1 embeds this file in the release CMD.
function Get-InstallerSha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $algorithm = [Security.Cryptography.SHA256]::Create()
        try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
        finally { $algorithm.Dispose() }
    } finally { $stream.Dispose() }
}

function Test-GameFolder([string]$Path) {
    if (!$Path) { return $false }
    return ([IO.File]::Exists((Join-Path $Path 'NuclearOption.exe')) -and
        [IO.File]::Exists((Join-Path $Path 'NuclearOption_Data\Managed\Assembly-CSharp.dll')))
}

function Find-SteamGame([string[]]$SteamRoots) {
    $libraries = @($SteamRoots | Where-Object { $_ })
    foreach ($root in $SteamRoots) {
        if (!$root) { continue }
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if (![IO.File]::Exists($vdf)) { continue }
        foreach ($line in [IO.File]::ReadLines($vdf)) {
            if ($line -match '^\s*"(?:path|[0-9]+)"\s+"([A-Za-z]:[\\/][^"]+)"') {
                $libraries += $Matches[1].Replace('\\','\')
            }
        }
    }
    foreach ($library in ($libraries | Select-Object -Unique)) {
        $apps = Join-Path $library 'steamapps'
        $folder = 'Nuclear Option'
        $manifest = Join-Path $apps 'appmanifest_2168680.acf'
        if ([IO.File]::Exists($manifest) -and [IO.File]::ReadAllText($manifest) -match '(?m)^\s*"installdir"\s+"([^"\\/:]+)"') {
            $folder = $Matches[1]
        }
        $candidate = Join-Path (Join-Path $apps 'common') $folder
        if (Test-GameFolder $candidate) { return $candidate }
    }
}

function Get-GameFolder([string]$GameDir) {
    if (!$GameDir) {
        $roots = @(
            (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
            (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -ErrorAction SilentlyContinue).InstallPath
            (Get-ItemProperty 'HKLM:\SOFTWARE\Valve\Steam' -ErrorAction SilentlyContinue).InstallPath
            (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam')
        )
        $GameDir = Find-SteamGame $roots
        if (!$GameDir) {
            Add-Type -AssemblyName System.Windows.Forms
            $picker = New-Object System.Windows.Forms.FolderBrowserDialog
            try {
                $picker.Description = 'Select the Nuclear Option installation folder that contains NuclearOption.exe.'
                $picker.ShowNewFolderButton = $false
                if ($picker.ShowDialog() -eq 'OK') { $GameDir = $picker.SelectedPath }
            } finally { $picker.Dispose() }
        }
    }
    if (!(Test-GameFolder $GameDir)) { throw 'Select the game folder containing NuclearOption.exe and NuclearOption_Data.' }
    return [IO.Path]::GetFullPath($GameDir).TrimEnd('\')
}

function Assert-GameClosed {
    if (Get-Process -Name NuclearOption -ErrorAction SilentlyContinue) {
        throw 'Close Nuclear Option, then run this installer again.'
    }
}

function Get-ReleaseToken {
    if ($env:GH_TOKEN) { return $env:GH_TOKEN }
    if ($env:GITHUB_TOKEN) { return $env:GITHUB_TOKEN }
    if (Get-Command gh.exe -CommandType Application -ErrorAction SilentlyContinue) {
        try {
            $token = & gh.exe auth token --hostname github.com 2>$null
            if ($LASTEXITCODE -eq 0) { return [string]$token }
        } catch { return }
    }
}

function Get-SharedCrewRelease([string]$Repository) {
    $uri = "https://api.github.com/repos/$Repository/releases/latest"
    $headers = @{ Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
    $token = $null
    try {
        $release = Invoke-RestMethod -Uri $uri -Headers $headers -UserAgent 'SharedCrew-Installer'
    } catch {
        $response = $_.Exception.Response
        if (!$response -or [int]$response.StatusCode -notin @(401,403,404)) { throw }
        $token = Get-ReleaseToken
        if (!$token) { throw "GitHub could not provide a stable release for $Repository. For a private repository, sign in with 'gh auth login' using an account with read access." }
        $headers.Authorization = "Bearer $token"
        $release = Invoke-RestMethod -Uri $uri -Headers $headers -UserAgent 'SharedCrew-Installer'
    }
    if ($release.prerelease -or $release.draft -or !$release.tag_name) { throw 'GitHub did not return a published stable release.' }
    return @{ Metadata = $release; Token = $token }
}

function Save-ReleaseAsset([string]$Repository, $Asset, [string]$Token, [string]$Destination) {
    $headers = @{ Accept = 'application/octet-stream'; 'X-GitHub-Api-Version' = '2022-11-28' }
    if ($Token) { $headers.Authorization = "Bearer $Token" }
    $id = [long]$Asset.id
    if ($id -le 0) { throw 'Invalid GitHub release asset ID.' }
    Invoke-WebRequest -UseBasicParsing -UserAgent 'SharedCrew-Installer' -Headers $headers -OutFile $Destination -Uri "https://api.github.com/repos/$Repository/releases/assets/$id"
}

function Get-VerifiedPackage([string]$Repository, [string]$Work) {
    $result = Get-SharedCrewRelease $Repository
    $release = $result.Metadata
    $packages = @($release.assets | Where-Object { $_.name -cmatch '^SharedCrew-[0-9][A-Za-z0-9.+_-]*\.zip$' })
    if ($packages.Count -ne 1) { throw "Expected one SharedCrew deployment ZIP on release $($release.tag_name)." }
    $asset = $packages[0]
    if ($asset.digest -match '^sha256:([0-9a-f]{64})$') {
        $expected = $Matches[1]
    } else {
        $sums = @($release.assets | Where-Object name -CEQ 'SHA256SUMS.txt')
        if ($sums.Count -ne 1) { throw 'The release does not have a SHA-256 for its deployment ZIP.' }
        $manifest = Join-Path $Work 'SHA256SUMS.txt'
        Save-ReleaseAsset $Repository $sums[0] $result.Token $manifest
        $pattern = '^([0-9a-fA-F]{64})\s+\*?' + [regex]::Escape($asset.name) + '$'
        $hashes = @(foreach ($line in [IO.File]::ReadLines($manifest)) { if ($line -cmatch $pattern) { $Matches[1] } })
        if ($hashes.Count -ne 1) { throw 'The release checksum file does not identify exactly one deployment ZIP.' }
        $expected = $hashes[0]
    }
    $package = Join-Path $Work 'SharedCrew.zip'
    Write-Host "Downloading $($asset.name) from $Repository."
    Save-ReleaseAsset $Repository $asset $result.Token $package
    if ((Get-InstallerSha256 $package) -ne $expected) { throw 'The downloaded mod failed its SHA-256 check.' }
    return $package
}

function Save-BepInEx([string]$Archive) {
    Write-Host 'Downloading BepInEx 5.4.23.6 for Windows x64.'
    Invoke-WebRequest -UseBasicParsing -OutFile $Archive -Uri 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip'
    if ((Get-InstallerSha256 $Archive) -ne '6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755') {
        throw 'The downloaded BepInEx archive failed its SHA-256 check.'
    }
}

function Assert-InstallPath([string]$GameDir, [string]$Relative) {
    $full = [IO.Path]::GetFullPath((Join-Path $GameDir $Relative))
    if (!$full.StartsWith($GameDir + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Invalid installation path: $Relative" }
    # Do not write through a redirected child directory or a linked file.
    for ($path = $full; $path -ne $GameDir; $path = [IO.Path]::GetDirectoryName($path)) {
        if ((Test-Path -LiteralPath $path) -and ((Get-Item -Force -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "The installation path is a link. Review it before installing: $path"
        }
    }
}

function Test-ExistingLoader([string]$GameDir) {
    $core = Join-Path $GameDir 'BepInEx\core\BepInEx.dll'
    if ([IO.File]::Exists((Join-Path $GameDir 'BepInEx\core\BepInEx.Core.dll'))) { throw 'This installation uses BepInEx 6. Shared Crew requires BepInEx 5.' }
    if (![IO.File]::Exists($core)) { return $false }
    if ([Reflection.AssemblyName]::GetAssemblyName($core).Version.Major -ne 5) { throw 'Shared Crew requires BepInEx 5.' }
    foreach ($required in 'BepInEx\core\BepInEx.Preloader.dll','BepInEx\core\0Harmony.dll','doorstop_config.ini') {
        if (![IO.File]::Exists((Join-Path $GameDir $required))) { return $false }
    }
    return ([IO.File]::Exists((Join-Path $GameDir 'winhttp.dll')) -or [IO.File]::Exists((Join-Path $GameDir 'version.dll')))
}

function Get-PluginDestination([string]$GameDir) {
    $plugins = Join-Path $GameDir 'BepInEx\plugins'
    if ([IO.Directory]::Exists($plugins)) {
        $found = @(Get-ChildItem -LiteralPath $plugins -Recurse -File -Filter 'SharedCrew.dll')
        if ($found.Count -gt 1) { throw 'Multiple SharedCrew.dll files are installed. Keep the copy you use and run the installer again.' }
        if ($found.Count -eq 1) {
            if ([Reflection.AssemblyName]::GetAssemblyName($found[0].FullName).Name -ne 'SharedCrew') { throw "An unrelated assembly is using the plugin filename: $($found[0].FullName)" }
            return $found[0].FullName.Substring($GameDir.Length + 1)
        }
    }
    return 'BepInEx\plugins\SharedCrew\SharedCrew.dll'
}

function Get-StagedFiles([string]$Archive, [string]$Work, [string]$Plugin, [switch]$Loader) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    $files = @{}
    $hasInstaller = $false
    try {
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName.Replace('\','/')
            if ($Loader) {
                if ($name -cnotmatch '^(?:BepInEx/core/[a-zA-Z0-9._-]+\.dll|winhttp\.dll|doorstop_config\.ini|\.doorstop_version)$') { continue }
                $destination = $name.Replace('/','\')
            } elseif ($name -ceq 'BepInEx/plugins/SharedCrew/SharedCrew.dll') {
                $destination = $Plugin
            } elseif ($name -ceq 'BepInEx/plugins/SharedCrew/README.md') {
                if ($Plugin -ne 'BepInEx\plugins\SharedCrew\SharedCrew.dll') { continue }
                $destination = 'BepInEx\plugins\SharedCrew\README.md'
            } elseif ($name -ceq 'Install-SharedCrew.cmd') {
                if ($hasInstaller) { throw "Duplicate file in the package: $name" }
                $hasInstaller = $true
                # This is the standalone download included for people sharing the ZIP.
                continue
            } elseif (!$entry.Name) { continue }
            else { throw "Unexpected file in the mod package: $name" }
            if ($files.ContainsKey($destination)) { throw "Duplicate file in the package: $name" }
            $source = Join-Path $Work ([guid]::NewGuid().ToString('N'))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $source)
            $files[$destination] = $source
        }
    } finally { $zip.Dispose() }
    $required = if ($Loader) { 'BepInEx\core\BepInEx.dll','BepInEx\core\0Harmony.dll','BepInEx\core\BepInEx.Preloader.dll','winhttp.dll','doorstop_config.ini' } else { $Plugin }
    foreach ($item in $required) { if (!$files.ContainsKey($item)) { throw "Required file missing from package: $item" } }
    return $files
}

function Install-StagedFiles([string]$GameDir, [string]$Work, [hashtable]$ModFiles, [hashtable]$LoaderFiles) {
    $plan = @(foreach ($files in @($ModFiles,$LoaderFiles)) {
        foreach ($relative in $files.Keys) {
            Assert-InstallPath $GameDir $relative
            $target = Join-Path $GameDir $relative
            $source = $files[$relative]
            if ([IO.File]::Exists($target)) {
                if ((Get-InstallerSha256 $target) -eq (Get-InstallerSha256 $source)) { continue }
                if ($files -eq $LoaderFiles) { throw "An existing file conflicts with BepInEx. Your files were preserved: $target" }
            } elseif ([IO.Directory]::Exists($target)) { throw "A directory occupies the intended file path: $target" }
            [pscustomobject]@{ Target = $target; Source = $source; Backup = $null }
        }
    })
    # Expose the loader entry point last.
    $plan = @($plan | Sort-Object { [int]([IO.Path]::GetFileName($_.Target) -eq 'winhttp.dll') })
    $applied = [Collections.Generic.List[object]]::new()
    try {
        foreach ($item in $plan) {
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($item.Target))
            if ([IO.File]::Exists($item.Target)) {
                $item.Backup = Join-Path $Work ([guid]::NewGuid().ToString('N') + '.bak')
                [IO.File]::Replace($item.Source, $item.Target, $item.Backup)
            } else { [IO.File]::Move($item.Source, $item.Target) }
            $applied.Add($item)
        }
    } catch {
        $installError = $_
        $rollbackErrors = @()
        for ($i = $applied.Count - 1; $i -ge 0; $i--) {
            $item = $applied[$i]
            try {
                if ($item.Backup) { [IO.File]::Replace($item.Backup, $item.Target, [System.Management.Automation.Language.NullString]::Value) }
                else { [IO.File]::Delete($item.Target) }
            } catch { $rollbackErrors += $_.Exception.Message }
        }
        if ($rollbackErrors) {
            [IO.File]::WriteAllText((Join-Path $Work 'recovery.txt'), ($rollbackErrors -join [Environment]::NewLine))
            throw "Installation stopped. Recovery files remain in $Work."
        }
        throw $installError
    }
}

function Install-SharedCrew {
    [CmdletBinding()]
    param([Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')][string]$Repository, [string]$GameDir)
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Assert-GameClosed
    $GameDir = Get-GameFolder $GameDir
    Assert-InstallPath $GameDir '.SharedCrew.install.lock'
    $lock = [IO.FileStream]::new((Join-Path $GameDir '.SharedCrew.install.lock'), [IO.FileMode]::CreateNew,
        [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
    $work = Join-Path $GameDir ('.SharedCrew.install-' + [guid]::NewGuid().ToString('N'))
    try {
        [void][IO.Directory]::CreateDirectory($work)
        $plugin = Get-PluginDestination $GameDir
        $package = Get-VerifiedPackage $Repository $work
        $mod = Get-StagedFiles -Archive $package -Work $work -Plugin $plugin
        $loader = @{}
        if (!(Test-ExistingLoader $GameDir)) {
            $archive = Join-Path $work 'loader.zip'
            Save-BepInEx $archive
            $loader = Get-StagedFiles -Archive $archive -Work $work -Loader
        }
        Assert-GameClosed
        Install-StagedFiles $GameDir $work $mod $loader
        Write-Host "Shared Crew is ready in $GameDir. Launch Nuclear Option and open F8 in your multiplayer match."
    } finally {
        try {
            if ([IO.Directory]::Exists($work) -and ![IO.File]::Exists((Join-Path $work 'recovery.txt'))) {
                [IO.Directory]::Delete($work, $true)
            }
        } finally { $lock.Dispose() }
    }
}
