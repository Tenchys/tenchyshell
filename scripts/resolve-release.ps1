[CmdletBinding()]
param([switch] $ValidateRecoveryPublication)

$ErrorActionPreference = 'Stop'

function Get-ProductVersion {
    param([Parameter(Mandatory)][string] $Source)
    $declarations = [regex]::Matches($Source, '\bpublic\s+const\s+string\s+Version\s*=')
    $versions = [regex]::Matches($Source, 'public const string Version = "([0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)";')
    if ($declarations.Count -ne 1 -or $versions.Count -ne 1) {
        throw 'ProductInfo.Version falta, es ambiguo o tiene un formato inválido.'
    }
    return $versions[0].Groups[1].Value
}

function Get-MatchingReleasePullRequest {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]] $PullRequests,
        [Parameter(Mandatory)][string] $Commit,
        [Parameter(Mandatory)][string] $RepositoryId
    )
    $matches = @($PullRequests | Where-Object {
        $_.merged_at -and $_.merge_commit_sha -ceq $Commit -and
        $_.base.ref -ceq 'master' -and $_.head.ref -ceq 'testing' -and
        [string]$_.base.repo.id -ceq $RepositoryId -and
        [string]$_.head.repo.id -ceq $RepositoryId -and
        $_.number -gt 0 -and $_.id -gt 0
    })
    if ($matches.Count -gt 1) { throw 'Más de un PR coincide con el commit de publicación.' }
    if ($matches.Count -eq 1) { return $matches[0] }
}

function Get-GitCommit {
    param([Parameter(Mandatory)][string] $Revision)
    $commit = git rev-parse --verify "$Revision^{commit}"
    if ($LASTEXITCODE -ne 0 -or $commit -cnotmatch '\A[0-9a-f]{40}\z') {
        throw "No se pudo resolver el commit $Revision."
    }
    return $commit
}

function Get-VersionAtCommit {
    param([Parameter(Mandatory)][string] $Commit)
    $source = git show "${Commit}:src/TenchyShell.Core/ProductInfo.cs"
    if ($LASTEXITCODE -ne 0) { throw "No se pudo leer ProductInfo en $Commit." }
    return Get-ProductVersion ($source -join "`n")
}

function Get-GitHubJson {
    param([Parameter(Mandatory)][string] $Endpoint, [switch] $Paginate)
    $arguments = @('api')
    if ($Paginate) { $arguments += @('--paginate', '--slurp') }
    $arguments += $Endpoint
    $json = gh @arguments
    if ($LASTEXITCODE -ne 0) { throw "No se pudo consultar $Endpoint." }
    if ($Paginate) { return ,(($json -join "`n") | ConvertFrom-Json -NoEnumerate) }
    return ($json -join "`n") | ConvertFrom-Json
}

function Get-ReleasePullRequest {
    param([Parameter(Mandatory)][string] $Commit)
    $pages = Get-GitHubJson "repos/$env:GITHUB_REPOSITORY/commits/$Commit/pulls" -Paginate
    if ($pages -isnot [array]) { throw 'Respuesta de PR inválida.' }
    $requests = @($pages | ForEach-Object { $_ })
    return Get-MatchingReleasePullRequest -PullRequests $requests -Commit $Commit -RepositoryId $env:GITHUB_REPOSITORY_ID
}

function Assert-RecoveryEvidence {
    param(
        [Parameter(Mandatory)][string] $ApprovedSha,
        [Parameter(Mandatory)][string] $Head,
        [Parameter(Mandatory)][string] $Master,
        [Parameter(Mandatory)][string] $RepositoryId,
        [Parameter(Mandatory)][string] $FailedRunId,
        [Parameter(Mandatory)][object] $CurrentRun,
        [Parameter(Mandatory)][object] $FailedRun,
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $OriginalVersion,
        [Parameter(Mandatory)][bool] $IsAncestor,
        [Parameter(Mandatory)][bool] $OriginalVersionChanged,
        [Parameter(Mandatory)][object] $OriginalPr,
        [Parameter(Mandatory)][object] $CurrentPr,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]] $ChangedFiles
    )
    if ($ApprovedSha -cnotmatch '\A[0-9a-f]{40}\z' -or $Head -cne $ApprovedSha -or $Master -cne $Head -or
        $RepositoryId -cnotmatch '\A[0-9]+\z' -or $FailedRunId -cne '53093124100') {
        throw 'El SHA aprobado, HEAD, master o el ID de recuperación no son válidos.'
    }
    if ([string]$CurrentRun.repository.id -cne $RepositoryId -or
        [string]$CurrentRun.head_repository.id -cne $RepositoryId -or
        [string]$FailedRun.repository.id -cne $RepositoryId -or
        [string]$FailedRun.head_repository.id -cne $RepositoryId -or
        $CurrentRun.path -cne '.github/workflows/release.yml' -or $FailedRun.path -cne $CurrentRun.path -or
        $CurrentRun.workflow_id -le 0 -or $FailedRun.workflow_id -ne $CurrentRun.workflow_id -or
        $CurrentRun.event -cne 'workflow_dispatch' -or $CurrentRun.head_branch -cne 'master' -or
        $CurrentRun.head_sha -cne $Head -or $CurrentRun.run_attempt -ne 1 -or [string]$FailedRun.id -cne $FailedRunId -or
        $FailedRun.event -cne 'push' -or $FailedRun.head_branch -cne 'master' -or
        $FailedRun.status -cne 'completed' -or $FailedRun.conclusion -cne 'failure' -or
        $FailedRun.head_sha -cnotmatch '\A[0-9a-f]{40}\z' -or $FailedRun.head_sha -ceq $Head) {
        throw 'El run fallido no corresponde a este repositorio y workflow en master.'
    }
    if ($Version -cne '0.9.0' -or $OriginalVersion -cne $Version -or -not $IsAncestor -or -not $OriginalVersionChanged) {
        throw 'La versión o la ascendencia de la promoción original no son válidas.'
    }
    if (-not (Get-MatchingReleasePullRequest -PullRequests @($OriginalPr) -Commit $FailedRun.head_sha -RepositoryId $RepositoryId) -or
        -not (Get-MatchingReleasePullRequest -PullRequests @($CurrentPr) -Commit $Head -RepositoryId $RepositoryId)) {
        throw 'Ambos commits deben proceder de PR de testing a master en este repositorio.'
    }
    $allowed = @('.github/workflows/release.yml', 'scripts/resolve-release.ps1', 'tests/Resolve-Release.Tests.ps1',
        'docs/OPERATIONS.md', 'docs/INSTALLATION.md', 'tests/TenchyShell.App.Tests/SystemTrayScriptRunnerTests.cs',
        'tests/TenchyShell.App.Tests/LocalApiServerTests.cs',
        'src/TenchyShell.Core/Diagnostics/LiveBenchmarkRecorder.cs', 'tests/TenchyShell.Core.Tests/LiveBenchmarkRecorderConcurrencyTests.cs',
        'src/TenchyShell.App/SystemTrayScriptRunner.cs')
    if ($ChangedFiles.Count -eq 0 -or @($ChangedFiles | Where-Object { $_ -cnotin $allowed }).Count -ne 0) {
        throw 'La recuperación solo admite los archivos autorizados de release, pruebas, recorder y ejecutor de bandeja.'
    }
}

function Assert-RecoveryResourcesAbsent {
    param([Parameter(Mandatory)][string] $Tag)
    # Una respuesta 404 es la única prueba de ausencia del tag.
    $headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json' }
    $api = "$env:GITHUB_API_URL/repos/$env:GITHUB_REPOSITORY"
    try {
        $null = Invoke-RestMethod -Uri "$api/git/ref/tags/$Tag" -Headers $headers -MaximumRedirection 0
        throw 'El tag ya existe.'
    } catch {
        if ($_.Exception.Response.StatusCode -ne 404) { throw }
    }
    $pages = Get-GitHubJson "repos/$env:GITHUB_REPOSITORY/releases?per_page=100" -Paginate
    foreach ($page in $pages) {
        foreach ($release in $page) {
            if ($release.tag_name -ceq $Tag) { throw 'El release ya existe.' }
        }
    }
}

function Assert-Recovery {
    param([Parameter(Mandatory)][string] $Head, [Parameter(Mandatory)][string] $Version)
    if ($env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:GITHUB_REF -cne 'refs/heads/master' -or
        $env:REQUESTED_MODE -cne 'recovery' -or $env:APPROVED_SHA -cnotmatch '\A[0-9a-f]{40}\z' -or
        $env:APPROVED_SHA -cne $Head -or $env:FAILED_RUN_ID -cnotmatch '\A[1-9][0-9]*\z' -or
        $env:GITHUB_RUN_ID -cnotmatch '\A[1-9][0-9]*\z' -or $env:GITHUB_REPOSITORY -cnotmatch '\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z') {
        throw 'Solicitud de recuperación inválida.'
    }
    $base = "repos/$env:GITHUB_REPOSITORY"
    $master = Get-GitHubJson "$base/git/ref/heads/master"
    if ($master.ref -cne 'refs/heads/master' -or $master.object.type -cne 'commit') { throw 'Referencia master inválida.' }
    $current = Get-GitHubJson "$base/actions/runs/$env:GITHUB_RUN_ID"
    $failed = Get-GitHubJson "$base/actions/runs/$env:FAILED_RUN_ID"
    if ($failed.head_sha -cnotmatch '\A[0-9a-f]{40}\z') { throw 'SHA del run fallido inválido.' }
    $original = Get-GitCommit $failed.head_sha
    if ($original -cne $failed.head_sha) { throw 'SHA original ambiguo.' }
    git merge-base --is-ancestor $original $Head
    $ancestor = $LASTEXITCODE -eq 0
    if ($LASTEXITCODE -gt 1) { throw 'No se pudo verificar la ascendencia.' }
    $previous = Get-GitCommit "$original^1"
    $originalVersion = Get-VersionAtCommit $original
    $previousVersion = Get-VersionAtCommit $previous
    $originalPr = Get-ReleasePullRequest $original
    $currentPr = Get-ReleasePullRequest $Head
    if ($null -eq $originalPr -or $null -eq $currentPr) { throw 'Falta un PR de promoción válido.' }
    $files = @(git diff --no-renames --name-only $original $Head --)
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo comparar la infraestructura de release.' }
    Assert-RecoveryEvidence -ApprovedSha $env:APPROVED_SHA -Head $Head -Master $master.object.sha `
        -RepositoryId $env:GITHUB_REPOSITORY_ID -FailedRunId $env:FAILED_RUN_ID -CurrentRun $current -FailedRun $failed `
        -Version $Version -OriginalVersion $originalVersion -IsAncestor $ancestor `
        -OriginalVersionChanged ($previousVersion -cne $originalVersion) -OriginalPr $originalPr -CurrentPr $currentPr -ChangedFiles $files
    Assert-RecoveryResourcesAbsent "v$Version"
}

# Dot-sourcing exposes the pure functions to the focused Pester tests.
if ($MyInvocation.InvocationName -eq '.') { return }

if ($env:GITHUB_SHA -cnotmatch '\A[0-9a-f]{40}\z') { throw 'SHA del evento inválido.' }
$head = Get-GitCommit 'HEAD'
if ($head -cne (Get-GitCommit $env:GITHUB_SHA)) { throw 'El checkout no coincide con el SHA del evento.' }
$status = @(git status --porcelain --untracked-files=all)
if ($LASTEXITCODE -ne 0 -or $status.Count -ne 0) { throw 'El checkout debe estar limpio.' }
$version = Get-VersionAtCommit $head
$tag = "v$version"
$enabled = $false
$mode = ''
$sourceRef = ''

if ($ValidateRecoveryPublication) {
    Assert-Recovery -Head $head -Version $version
    return
}

if ($env:GITHUB_EVENT_NAME -eq 'workflow_dispatch' -and $env:REQUESTED_MODE -ceq 'recovery') {
    Assert-Recovery -Head $head -Version $version
    $mode = 'recovery'
    $sourceRef = 'refs/heads/master'
    $enabled = $true
} elseif ($env:GITHUB_EVENT_NAME -eq 'push' -and $env:GITHUB_REF -ceq 'refs/heads/master') {
    $mode = 'automatic'
    $sourceRef = 'refs/heads/master'
    $event = Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
    if ($event.before -cnotmatch '\A[0-9a-f]{40}\z' -or $event.before -match '\A0{40}\z' -or
        $env:GITHUB_SHA -cne $head -or $event.after -cne $head -or $event.deleted -or [string]$event.repository.id -cne $env:GITHUB_REPOSITORY_ID -or
        $env:GITHUB_REPOSITORY_ID -notmatch '\A[0-9]+\z') {
        throw 'El evento push no identifica una actualización válida de master.'
    }
    $before = Get-GitCommit $event.before
    if ($before -cne $event.before) { throw 'El SHA anterior es ambiguo.' }
    $previousVersion = Get-VersionAtCommit $before
    $json = gh api --paginate --slurp "repos/$env:GITHUB_REPOSITORY/commits/$head/pulls"
    if ($LASTEXITCODE -ne 0) { throw 'No se pudieron consultar los PR del commit.' }
    $pages = ($json -join "`n") | ConvertFrom-Json -NoEnumerate
    if ($pages -isnot [array]) { throw 'Respuesta de PR inválida.' }
    $pullRequests = @($pages | ForEach-Object { $_ })
    $pr = Get-MatchingReleasePullRequest -PullRequests $pullRequests -Commit $head -RepositoryId $env:GITHUB_REPOSITORY_ID
    if ($null -ne $pr -and $version -cne $previousVersion) {
        $enabled = $true
        Write-Host "Publicación automática por PR #$($pr.number), versión $version."
    } else {
        Write-Host 'El push no contiene una promoción elegible con cambio de versión.'
    }
} elseif (($env:GITHUB_EVENT_NAME -eq 'push' -or $env:GITHUB_EVENT_NAME -eq 'workflow_dispatch') -and
          $env:GITHUB_REF -ceq "refs/tags/$tag") {
    if ($env:GITHUB_EVENT_NAME -eq 'workflow_dispatch' -and
        ($env:REQUESTED_MODE -notin @('', 'tag') -or -not [string]::IsNullOrEmpty($env:FAILED_RUN_ID))) {
        throw 'La publicación desde tag no admite parámetros de recuperación.'
    }
    $mode = if ($env:GITHUB_EVENT_NAME -eq 'workflow_dispatch') { 'manual' } else { 'tag' }
    $sourceRef = "refs/tags/$tag"
    if ((Get-GitCommit "refs/tags/$tag") -cne $head) { throw 'El tag no coincide con el commit del evento.' }
    if ($mode -eq 'manual' -and ($env:APPROVED_SHA -notmatch '\A[0-9a-fA-F]{40}\z' -or $env:APPROVED_SHA -ine $head)) {
        throw 'El SHA aprobado debe coincidir con el tag.'
    }
    $enabled = $true
} else {
    throw 'Evento o referencia de release no admitidos.'
}

@(
    "enabled=$($enabled.ToString().ToLowerInvariant())"
    "mode=$mode"
    "tag=$tag"
    "sha=$head"
    "source_ref=$sourceRef"
) | Out-File -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8 -Append
