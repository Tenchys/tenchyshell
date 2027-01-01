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
