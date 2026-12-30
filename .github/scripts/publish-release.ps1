[CmdletBinding()]
param([Parameter(Mandatory)][string]$AssetDirectory)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$event = Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
$run = $event.workflow_run
$repository = $env:GITHUB_REPOSITORY
if ($run.conclusion -cne 'success' -or $run.event -notin 'push', 'workflow_dispatch' -or
    $run.path -cne '.github/workflows/ci.yml' -or $run.head_repository.full_name -ne $repository) {
    throw 'Expected a successful branch CI run in this repository.'
}
$commit = $run.head_sha
if ($commit -cnotmatch '^[a-f0-9]{40}$') { throw 'Invalid source revision.' }

# Never execute or unpack a development build while holding the release token.
$files = @(Get-ChildItem -LiteralPath $AssetDirectory -Force)
if ($files.Count -ne 3 -or @($files | Where-Object { $_.PSIsContainer -or $_.LinkType }).Count) {
    throw 'Expected exactly three regular files.'
}
$package = @($files | Where-Object Name -CLike 'SharedCrew-*.zip')
if ($package.Count -ne 1 -or $package[0].Name -cnotmatch '^SharedCrew-(\d+\.\d+\.\d+\.\d+)\.zip$') {
    throw 'Invalid deployment package name.'
}
$version = [version]$Matches[1]
if ($version.Revision -ne $run.run_number) { throw 'The package version does not match the CI run.' }
$payloadNames = @($package[0].Name, 'Install-SharedCrew.cmd')
$expectedNames = $payloadNames + 'SHA256SUMS.txt'
if (Compare-Object $expectedNames $files.Name -CaseSensitive) { throw 'Unexpected release contents.' }
$hashes = @{}
foreach ($file in $files) { $hashes[$file.Name] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
$manifest = @(Get-Content -LiteralPath (Join-Path $AssetDirectory 'SHA256SUMS.txt'))
foreach ($name in $payloadNames) {
    $pattern = '^(?i:' + $hashes[$name] + ') [ *]' + [regex]::Escape($name) + '$'
    if ($manifest.Count -ne 2 -or @($manifest -cmatch $pattern).Count -ne 1) {
        throw "Checksum error for $name."
    }
}

$stable = $run.head_branch -ceq 'master'
$tag = if ($stable) { "v$version" } else { "preview-v$version" }
$runUrl = "$env:GITHUB_SERVER_URL/$repository/actions/runs/$($run.id)"
$notes = "Built and tested from [$commit]($env:GITHUB_SERVER_URL/$repository/commit/$commit). [CI run]($runUrl)."
$title = "Shared Crew $version"
if (!$stable) { $title += ' (development preview)' }
$fields = 'databaseId,tagName,targetCommitish,isDraft,isPrerelease,body,assets,url'

function Get-OptionalGitHubResource([string]$path) {
    $headers = @{ Authorization = "Bearer $env:GH_TOKEN"; 'User-Agent' = 'SharedCrew-release' }
    $resource = Invoke-RestMethod -Uri "$env:GITHUB_API_URL/repos/$repository/$path" -Headers $headers `
        -SkipHttpErrorCheck -StatusCodeVariable status
    if ($status -eq 404) { return }
    if ($status -ne 200) { throw "Lookup of $path failed (HTTP $status)." }
    return $resource
}

function Find-Release {
    $output = & gh release view $tag --repo $repository --json $fields 2>&1
    if ($LASTEXITCODE -eq 0) { return ($output | ConvertFrom-Json) }
    if (($output -join ' ') -match 'release not found') { return }
    throw "Release lookup failed: $output"
}

if ($stable) {
    $comparison = Get-OptionalGitHubResource "compare/${commit}...master?per_page=1"
    if ($comparison.merge_base_commit.sha -cne $commit) { throw 'Stable releases require a commit on protected master.' }
}
$ref = Get-OptionalGitHubResource "git/ref/tags/$tag"
if ($ref -and ($ref.object.type -cne 'commit' -or $ref.object.sha -cne $commit)) {
    throw "Tag $tag points to a different source."
}
$release = Find-Release
if (!$release) {
    $createArgs = @('release', 'create', $tag, '--repo', $repository, '--draft',
        '--target', $commit, '--title', $title, '--notes', $notes)
    if (!$stable) { $createArgs += '--prerelease' }
    & gh @createArgs
    if ($LASTEXITCODE) { throw 'Draft release creation failed.' }
    $release = Find-Release
}
if (!$release -or $release.targetCommitish -cne $commit -or $release.isPrerelease -ne (!$stable) -or
    $release.body -cne $notes) {
    throw "Release $tag already belongs to a different source or run."
}
if (@($release.assets | Where-Object { $_ -and $_.name -cnotin $expectedNames }).Count) { throw 'Unexpected assets on release.' }

# A draft may survive a failed upload. Only complete, verified assets are published.
if ($release.isDraft) {
    foreach ($file in $files) {
        $asset = $release.assets | Where-Object name -CEQ $file.Name
        if ($asset -and $asset.state -eq 'uploaded' -and $asset.digest -ceq "sha256:$($hashes[$file.Name])") { continue }
        & gh release upload $tag $file.FullName --repo $repository --clobber
        if ($LASTEXITCODE) { throw "Upload failed for $($file.Name)." }
    }
    $release = Find-Release
}
foreach ($name in $expectedNames) {
    $asset = $release.assets | Where-Object name -CEQ $name
    if (!$asset -or $asset.state -ne 'uploaded' -or $asset.digest -cne "sha256:$($hashes[$name])") {
        throw "GitHub asset verification failed for $name."
    }
}

if ($release.isDraft) {
    $latest = $false
    if ($stable) {
        # CI jobs can finish out of order. Publishing an older green commit must
        # not move the installer's /releases/latest link back to an earlier build.
        $current = Get-OptionalGitHubResource 'releases/latest'
        $latest = $true
        if ($current -and $current.tag_name -cmatch '^v(\d+\.\d+\.\d+\.\d+)$') {
            $latest = $version -ge [version]$Matches[1]
        }
    }
    $latestFlag = '--latest=' + $latest.ToString().ToLowerInvariant()
    & gh release edit $tag --repo $repository --draft=false $latestFlag
    if ($LASTEXITCODE) { throw 'Release publication failed.' }
}
Write-Host "Published $($release.url) from $commit."
