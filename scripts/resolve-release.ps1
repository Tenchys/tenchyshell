[CmdletBinding()]
param()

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

if ($env:GITHUB_EVENT_NAME -eq 'push' -and $env:GITHUB_REF -ceq 'refs/heads/master') {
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
