BeforeAll {
    . (Join-Path $PSScriptRoot '../scripts/resolve-release.ps1')

    function New-ReleasePullRequest {
        [pscustomobject]@{
            id = 11
            number = 7
            merged_at = '2026-12-31T12:00:00Z'
            merge_commit_sha = 'a' * 40
            base = @{ ref = 'master'; repo = @{ id = 42 } }
            head = @{ ref = 'testing'; repo = @{ id = 42 } }
        }
    }
}

Describe 'Release recovery evidence' {
    BeforeAll {
        function New-RecoveryEvidence {
            $original = 'a' * 40
            $head = 'b' * 40
            $originalPr = New-ReleasePullRequest
            $currentPr = New-ReleasePullRequest
            $currentPr.merge_commit_sha = $head
            @{
                ApprovedSha = $head
                Head = $head
                Master = $head
                RepositoryId = '42'
                FailedRunId = '53093124100'
                CurrentRun = @{
                    repository = @{ id = 42 }; head_repository = @{ id = 42 }
                    path = '.github/workflows/release.yml'; workflow_id = 55
                    event = 'workflow_dispatch'; head_branch = 'master'; head_sha = $head; run_attempt = 1
                }
                FailedRun = @{
                    id = 53093124100; repository = @{ id = 42 }; head_repository = @{ id = 42 }
                    path = '.github/workflows/release.yml'; workflow_id = 55
                    event = 'push'; head_branch = 'master'; head_sha = $original
                    status = 'completed'; conclusion = 'failure'
                }
                Version = '0.9.0'; OriginalVersion = '0.9.0'
                IsAncestor = $true; OriginalVersionChanged = $true
                OriginalPr = $originalPr; CurrentPr = $currentPr
                ChangedFiles = @('.github/workflows/release.yml', 'scripts/resolve-release.ps1')
            }
        }
    }

    It 'accepts an eligible failed promotion and infrastructure-only correction' {
        $evidence = New-RecoveryEvidence
        $evidence.ChangedFiles += @('tests/TenchyShell.App.Tests/SystemTrayScriptRunnerTests.cs', 'tests/TenchyShell.App.Tests/LocalApiServerTests.cs',
            'src/TenchyShell.Core/Diagnostics/LiveBenchmarkRecorder.cs', 'tests/TenchyShell.Core.Tests/LiveBenchmarkRecorderConcurrencyTests.cs',
            'src/TenchyShell.App/SystemTrayScriptRunner.cs')
        { Assert-RecoveryEvidence @evidence } | Should -Not -Throw
    }

    It 'rejects stale, abbreviated or unrelated commits' {
        $evidence = New-RecoveryEvidence
        $evidence.ApprovedSha = 'b' * 8
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.Master = 'c' * 40
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.IsAncestor = $false
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.CurrentRun.run_attempt = 2
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.FailedRunId = '53094970622'
        $evidence.FailedRun.id = 53094970622
        { Assert-RecoveryEvidence @evidence } | Should -Throw
    }

    It 'rejects runs from other repositories, workflows, events or outcomes' {
        foreach ($property in @('repository', 'head_repository')) {
            $evidence = New-RecoveryEvidence
            $evidence.FailedRun[$property] = @{ id = 99 }
            { Assert-RecoveryEvidence @evidence } | Should -Throw
        }
        foreach ($change in @(
            @{ key = 'workflow_id'; value = 56 }, @{ key = 'path'; value = '.github/workflows/other.yml' },
            @{ key = 'event'; value = 'workflow_dispatch' }, @{ key = 'head_branch'; value = 'testing' },
            @{ key = 'status'; value = 'in_progress' }, @{ key = 'conclusion'; value = 'cancelled' },
            @{ key = 'id'; value = 124 }
        )) {
            $evidence = New-RecoveryEvidence
            $evidence.FailedRun[$change.key] = $change.value
            { Assert-RecoveryEvidence @evidence } | Should -Throw
        }
    }

    It 'rejects unrelated promotions, version changes and application changes' {
        $evidence = New-RecoveryEvidence
        $evidence.CurrentPr.head.ref = 'feature'
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.OriginalPr.base.repo.id = 99
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.OriginalVersion = '0.9.1'
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.OriginalVersionChanged = $false
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence = New-RecoveryEvidence
        $evidence.ChangedFiles = @('src/TenchyShell.Core/ProductInfo.cs')
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence.ChangedFiles = @('tests/TenchyShell.App.Tests/OtherTests.cs')
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence.ChangedFiles = @('src/TenchyShell.Core/Diagnostics/OtherRecorder.cs')
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence.ChangedFiles = @('src/TenchyShell.App/OtherRunner.cs')
        { Assert-RecoveryEvidence @evidence } | Should -Throw
        $evidence.ChangedFiles = @()
        { Assert-RecoveryEvidence @evidence } | Should -Throw
    }
}

Describe 'Recovery remote resources' {
    BeforeEach {
        Mock Invoke-RestMethod {
            $errorResponse = [System.Exception]::new('not found')
            $errorResponse | Add-Member -NotePropertyName Response -NotePropertyValue @{ StatusCode = 404 }
            throw $errorResponse
        }
        Mock Get-GitHubJson { return ,@() }
    }

    It 'accepts a missing tag and release' {
        { Assert-RecoveryResourcesAbsent 'v0.9.0' } | Should -Not -Throw
    }

    It 'rejects existing tags and unexpected API errors' {
        Mock Invoke-RestMethod { return @{ ref = 'refs/tags/v0.9.0' } }
        { Assert-RecoveryResourcesAbsent 'v0.9.0' } | Should -Throw
        Mock Invoke-RestMethod {
            $errorResponse = [System.Exception]::new('denied')
            $errorResponse | Add-Member -NotePropertyName Response -NotePropertyValue @{ StatusCode = 403 }
            throw $errorResponse
        }
        { Assert-RecoveryResourcesAbsent 'v0.9.0' } | Should -Throw
    }

    It 'rejects existing releases including drafts' {
        Mock Get-GitHubJson { return ,@(@{ tag_name = 'v0.9.0'; draft = $true }) }
        { Assert-RecoveryResourcesAbsent 'v0.9.0' } | Should -Throw
    }
}

Describe 'ProductInfo.Version for release' {
    It 'accepts a single valid version' {
        Get-ProductVersion 'public const string Version = "0.9.1";' | Should -Be '0.9.1'
        Get-ProductVersion 'public const string Version = "1.2.3.4";' | Should -Be '1.2.3.4'
    }

    It 'rejects missing, invalid and duplicate declarations' {
        { Get-ProductVersion 'public const string Version = "invalid";' } | Should -Throw
        { Get-ProductVersion 'public const string Name = "TenchyShell";' } | Should -Throw
        { Get-ProductVersion 'public const string Version = "1.2.3"; public const string Version = "2.3.4";' } | Should -Throw
    }
}

Describe 'Release promotion pull request' {
    It 'accepts only the exact merged commit from testing in the same repository' {
        $pr = New-ReleasePullRequest
        $result = Get-MatchingReleasePullRequest -PullRequests @($pr) -Commit ('a' * 40) -RepositoryId '42'
        $result.number | Should -Be 7
        Get-MatchingReleasePullRequest -PullRequests @($pr) -Commit ('b' * 40) -RepositoryId '42' | Should -BeNullOrEmpty
        $pr.head.repo.id = 43
        Get-MatchingReleasePullRequest -PullRequests @($pr) -Commit ('a' * 40) -RepositoryId '42' | Should -BeNullOrEmpty
    }

    It 'rejects unmerged requests and other branches' {
        $pr = New-ReleasePullRequest
        $pr.merged_at = $null
        Get-MatchingReleasePullRequest -PullRequests @($pr) -Commit ('a' * 40) -RepositoryId '42' | Should -BeNullOrEmpty
        $pr = New-ReleasePullRequest
        $pr.head.ref = 'feature'
        Get-MatchingReleasePullRequest -PullRequests @($pr) -Commit ('a' * 40) -RepositoryId '42' | Should -BeNullOrEmpty
        $pr = New-ReleasePullRequest
        $pr.base.ref = 'other'
        Get-MatchingReleasePullRequest -PullRequests @($pr) -Commit ('a' * 40) -RepositoryId '42' | Should -BeNullOrEmpty
    }

    It 'handles no associated requests and rejects ambiguous matches' {
        Get-MatchingReleasePullRequest -PullRequests @() -Commit ('a' * 40) -RepositoryId '42' | Should -BeNullOrEmpty
        $first = New-ReleasePullRequest
        $second = New-ReleasePullRequest
        { Get-MatchingReleasePullRequest -PullRequests @($first, $second) -Commit ('a' * 40) -RepositoryId '42' } | Should -Throw
    }
}
