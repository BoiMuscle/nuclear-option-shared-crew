[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string]$Repository = 'BoiMuscle/nuclear-option-shared-crew'
)

$ErrorActionPreference = 'Stop'

function Set-GitHubResource([string]$Method, [string]$Endpoint, [hashtable]$Body) {
    $Body | ConvertTo-Json -Depth 8 -Compress |
        gh api --method $Method $Endpoint --input - --silent
    if ($LASTEXITCODE -ne 0) { throw "GitHub rejected $Method $Endpoint." }
}

$base = "repos/$Repository"
Set-GitHubResource PATCH $base @{
    default_branch = 'master'
    allow_squash_merge = $true
    allow_merge_commit = $false
    allow_rebase_merge = $false
    delete_branch_on_merge = $true
}
Set-GitHubResource PUT "$base/actions/permissions/workflow" @{
    default_workflow_permissions = 'read'
    can_approve_pull_request_reviews = $false
}
Set-GitHubResource PUT "$base/branches/master/protection" @{
    enforce_admins = $true
    required_status_checks = @{
        strict = $true
        checks = @(@{ context = 'Build and regression'; app_id = 15368 }) # GitHub Actions
    }
    required_pull_request_reviews = @{
        required_approving_review_count = 0
        dismiss_stale_reviews = $true
    }
    restrictions = $null
    required_linear_history = $true
    required_conversation_resolution = $true
    allow_force_pushes = $false
    allow_deletions = $false
}
Write-Host "Applied pull-request and Actions settings to $Repository."
