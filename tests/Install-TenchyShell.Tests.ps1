Describe "Install-TenchyShell.ps1" {
    BeforeEach {
        $installer = Join-Path $PSScriptRoot "..\\scripts\\Install-TenchyShell.ps1"
        $caseId = [Guid]::NewGuid().ToString("N")
        $release = Join-Path $TestDrive $caseId
        $scripts = Join-Path $release "scripts"
        New-Item -ItemType Directory -Path $scripts -Force | Out-Null
        New-Item -ItemType File -Path (Join-Path $release "TenchyShell.exe") | Out-Null
        Set-Content -LiteralPath (Join-Path $release "TenchyShell.example.toml") -Value "[applications]`nbrowser = 'msedge.exe'" -Encoding utf8
        Set-Content -LiteralPath (Join-Path $scripts "mouse-battery.example.ps1") -Value "Write-Output 'example'" -Encoding utf8
        $installDirectory = Join-Path $TestDrive "installed-$caseId"
        $userConfig = Join-Path $TestDrive ".config\\tenchyshell\\$caseId\\config.toml"
    }

    Context "Arke dependency detection" {
        BeforeEach {
            Mock Get-Command { [pscustomobject]@{ Name = 'wt.exe' } } -ParameterFilter { $Name -eq 'wt.exe' }
        }

        It "reports Arke when its standard executable exists" {
            Mock Test-Path { $true } -ParameterFilter { $LiteralPath -eq (Join-Path $env:ProgramFiles 'Arke\arke.exe') }
            Mock Write-Host { }
            & $installer -SourceDirectory $release -InstallDirectory $installDirectory -UserConfigPath $userConfig -WhatIf
            Assert-MockCalled Write-Host -ParameterFilter { $Object -like '*Arke está disponible*' } -Times 1
            Test-Path -LiteralPath $installDirectory | Should -BeFalse
        }

        It "warns when Arke is absent without installing it" {
            Mock Test-Path { $false } -ParameterFilter { $LiteralPath -eq (Join-Path $env:ProgramFiles 'Arke\arke.exe') }
            $warnings = @()
            & $installer -SourceDirectory $release -InstallDirectory $installDirectory -UserConfigPath $userConfig -WhatIf -WarningVariable warnings
            @($warnings | Where-Object { $_ -like '*No se encontró Arke*' }).Count | Should -Be 1
            Test-Path -LiteralPath $installDirectory | Should -BeFalse
        }
    }

    It "requires WinGet when Windows Terminal is missing" {
        Mock Get-Command { $null } -ParameterFilter { $Name -in @('wt.exe', 'winget.exe') }
        { & $installer -SourceDirectory $release -InstallDirectory $installDirectory -UserConfigPath $userConfig -WhatIf } |
            Should -Throw '*falta Windows Terminal*'
        Test-Path -LiteralPath $installDirectory | Should -BeFalse
    }

    It "requires exactly one source input" {
        { & $installer -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*exactamente uno*"

        $archive = Join-Path $release "release.zip"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        { & $installer -SourceDirectory $release -ArchivePath $archive -ExpectedSha256 $hash -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*exactamente uno*"

        { & $installer -SourceDirectory $release -ReleaseTag "v0.7.12" -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*exactamente uno*"
    }

    It "rejects a missing archive, an invalid checksum, and a mismatched checksum" {
        { & $installer -ArchivePath (Join-Path $TestDrive "missing.zip") -ExpectedSha256 ("0" * 64) -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*No se encontró el ZIP*"

        $archive = Join-Path $release "release.zip"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        { & $installer -ArchivePath $archive -ExpectedSha256 "invalid" -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*SHA-256*"
        { & $installer -ArchivePath $archive -ExpectedSha256 ("0" * 64) -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*checksum del ZIP no coincide*"
    }

    It "rejects a release without the required executable or configuration template" {
        Remove-Item -LiteralPath (Join-Path $release "TenchyShell.exe")
        { & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*No se encontró TenchyShell.exe*"

        New-Item -ItemType File -Path (Join-Path $release "TenchyShell.exe") | Out-Null
        Remove-Item -LiteralPath (Join-Path $release "TenchyShell.example.toml")
        { & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*No se encontró TenchyShell.example.toml*"
    }

    It "does not write during WhatIf" {
        $archive = Join-Path $release "release.zip"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        $temporaryDirectoriesBefore = @(Get-ChildItem -Path ([IO.Path]::GetTempPath()) -Directory -Filter "TenchyShell.Install.*" | Select-Object -ExpandProperty FullName)

        & $installer -ArchivePath $archive -ExpectedSha256 $hash -SkipDependencies -WhatIf -InstallDirectory $installDirectory -UserConfigPath $userConfig

        Test-Path -LiteralPath $installDirectory | Should -BeFalse
        Test-Path -LiteralPath $userConfig | Should -BeFalse
        $temporaryDirectoriesAfter = @(Get-ChildItem -Path ([IO.Path]::GetTempPath()) -Directory -Filter "TenchyShell.Install.*" | Select-Object -ExpandProperty FullName)
        $temporaryDirectoriesAfter | Should -Be $temporaryDirectoriesBefore
    }

    It "installs a verified archive and creates the initial configuration" {
        $archive = Join-Path $release "release.zip"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash

        & $installer -ArchivePath $archive -ExpectedSha256 $hash -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig

        Test-Path -LiteralPath (Join-Path $installDirectory "TenchyShell.exe") | Should -BeTrue
        Test-Path -LiteralPath $userConfig | Should -BeTrue
        Test-Path -LiteralPath (Join-Path (Split-Path -Parent $userConfig) "scripts\\mouse-battery.example.ps1") | Should -BeTrue
    }

    It "downloads, verifies and installs a release tag" {
        $archive = Join-Path $release "release.zip"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash

        Mock Invoke-WebRequest {
            param($Uri, $OutFile)
            if ($Uri.AbsoluteUri.EndsWith(".sha256")) {
                Set-Content -LiteralPath $OutFile -Value $hash -NoNewline -WhatIf:$false
            } else {
                Copy-Item -LiteralPath $archive -Destination $OutFile -WhatIf:$false
            }
        }

        & $installer -ReleaseTag "v0.7.12" -Repository "Tenchys/tenchyshell" -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig

        Test-Path -LiteralPath (Join-Path $installDirectory "TenchyShell.exe") | Should -BeTrue
    }

    It "rejects repository and tag values that could alter the download URL" {
        Mock Invoke-WebRequest { throw "Unexpected network request" }
        foreach ($repository in @("owner/repo?x", "owner/repo#x", "owner/%2e%2e", "owner/..", "owner/repo@other", "owner/repo/extra")) {
            { & $installer -ReleaseTag "v0.9.0" -Repository $repository -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
                Should -Throw "*Repository*"
        }
        foreach ($tag in @("v0.9.0?x", "v0.9.0#x", "v0.9.0/other", "v0.9.0%2fother", "..", "v0.9.0`n")) {
            { & $installer -ReleaseTag $tag -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
                Should -Throw "*ReleaseTag*"
        }
        Assert-MockCalled Invoke-WebRequest -Times 0 -Exactly
        Test-Path -LiteralPath $installDirectory | Should -BeFalse
    }

    It "respects an explicitly supplied release checksum" {
        $archive = Join-Path $release "release.zip"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        Mock Invoke-WebRequest {
            param($Uri, $OutFile)
            if ($Uri.AbsoluteUri.EndsWith(".sha256")) {
                Set-Content -LiteralPath $OutFile -Value $hash -NoNewline -WhatIf:$false
            } else {
                Copy-Item -LiteralPath $archive -Destination $OutFile -WhatIf:$false
            }
        }
        { & $installer -ReleaseTag "v0.9.0" -ExpectedSha256 ("0" * 64) -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*no coincide con -ExpectedSha256*"
        Test-Path -LiteralPath $installDirectory | Should -BeFalse

        & $installer -ReleaseTag "v0.9.0" -ExpectedSha256 $hash.ToLowerInvariant() -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig
        Test-Path -LiteralPath (Join-Path $installDirectory "TenchyShell.exe") | Should -BeTrue
    }

    It "rejects a modified ZIP even when the published checksum matches the pin" {
        $archive = Join-Path $release "release.zip"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        [IO.File]::AppendAllText($archive, "modified")
        Mock Invoke-WebRequest {
            param($Uri, $OutFile)
            if ($Uri.AbsoluteUri.EndsWith(".sha256")) {
                Set-Content -LiteralPath $OutFile -Value $hash -NoNewline -WhatIf:$false
            } else {
                Copy-Item -LiteralPath $archive -Destination $OutFile -WhatIf:$false
            }
        }

        { & $installer -ReleaseTag "v0.9.0" -ExpectedSha256 $hash -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*checksum del ZIP no coincide*"
        Assert-MockCalled Invoke-WebRequest -Times 2 -Exactly
        Test-Path -LiteralPath $installDirectory | Should -BeFalse
        Test-Path -LiteralPath $userConfig | Should -BeFalse
    }

    It "does not download the ZIP when the published checksum differs from the pin" {
        Mock Invoke-WebRequest {
            param($Uri, $OutFile)
            if (-not $Uri.AbsoluteUri.EndsWith(".sha256")) { throw "Unexpected ZIP download" }
            Set-Content -LiteralPath $OutFile -Value ("1" * 64) -NoNewline -WhatIf:$false
        }

        { & $installer -ReleaseTag "v0.9.0" -ExpectedSha256 ("0" * 64) -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*no coincide con -ExpectedSha256*"
        Assert-MockCalled Invoke-WebRequest -Times 1 -Exactly
        Assert-MockCalled Invoke-WebRequest -Times 0 -Exactly -ParameterFilter { $Uri.AbsoluteUri.EndsWith(".zip") }
        Test-Path -LiteralPath $installDirectory | Should -BeFalse
    }

    It "rejects malformed published checksums and explicit checksums before installing" {
        Mock Invoke-WebRequest {
            param($Uri, $OutFile)
            Set-Content -LiteralPath $OutFile -Value "invalid" -NoNewline -WhatIf:$false
        }
        { & $installer -ReleaseTag "v0.9.0" -ExpectedSha256 "invalid" -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*ExpectedSha256*"
        Assert-MockCalled Invoke-WebRequest -Times 0 -Exactly
        { & $installer -ReleaseTag "v0.9.0" -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } |
            Should -Throw "*checksum publicado*"
        Assert-MockCalled Invoke-WebRequest -Times 1 -Exactly
        Test-Path -LiteralPath $installDirectory | Should -BeFalse
    }

    It "validates a release tag in WhatIf without installing it" {
        $archive = Join-Path $release "release.zip"
        $whatIfInstallDirectory = Join-Path $TestDrive "what-if-installed-$caseId"
        $whatIfUserConfig = Join-Path (Split-Path -Parent $userConfig) "what-if-config.toml"
        Compress-Archive -Path (Join-Path $release "*") -DestinationPath $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash

        Mock Invoke-WebRequest {
            param($Uri, $OutFile)
            if ($Uri.AbsoluteUri.EndsWith(".sha256")) {
                Set-Content -LiteralPath $OutFile -Value $hash -NoNewline -WhatIf:$false
            } else {
                Copy-Item -LiteralPath $archive -Destination $OutFile -WhatIf:$false
            }
        }

        & $installer -ReleaseTag "v0.7.12.2" -Repository "Tenchys/tenchyshell" -SkipDependencies -WhatIf -InstallDirectory $whatIfInstallDirectory -UserConfigPath $whatIfUserConfig

        Test-Path -LiteralPath $whatIfInstallDirectory | Should -BeFalse
        Test-Path -LiteralPath $whatIfUserConfig | Should -BeFalse
    }

    It "preserves an existing configuration and example script" {
        $userScripts = Join-Path (Split-Path -Parent $userConfig) "scripts"
        New-Item -ItemType Directory -Path $userScripts -Force | Out-Null
        Set-Content -LiteralPath $userConfig -Value "[applications]`nbrowser = 'custom.exe'" -Encoding utf8
        $existingScript = Join-Path $userScripts "mouse-battery.example.ps1"
        Set-Content -LiteralPath $existingScript -Value "custom script" -Encoding utf8

        & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig

        (Get-Content -LiteralPath $userConfig -Raw).TrimEnd() | Should -Be "[applications]`nbrowser = 'custom.exe'"
        (Get-Content -LiteralPath $existingScript -Raw).TrimEnd() | Should -Be "custom script"
    }

    It "stages an update and preserves non-release files" {
        & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig
        $customFile = Join-Path $installDirectory "local.txt"
        Set-Content -LiteralPath $customFile -Value "custom"
        Set-Content -LiteralPath (Join-Path $release "TenchyShell.exe") -Value "new release"
        & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig
        (Get-Content -LiteralPath (Join-Path $installDirectory "TenchyShell.exe")) | Should -Be "new release"
        (Get-Content -LiteralPath $customFile) | Should -Be "custom"
        @(Get-ChildItem -LiteralPath $TestDrive -Force -Filter ".TenchyShell.*").Count | Should -Be 0
    }

    It "rejects a destination inside the source before creating it" {
        $nested = Join-Path $release "nested"
        { & $installer -SourceDirectory $release -InstallDirectory $nested -UserConfigPath $userConfig -SkipDependencies } |
            Should -Throw '*uno dentro del otro*'
        Test-Path -LiteralPath $nested | Should -BeFalse
    }

    It "rejects a source inside the destination after normalizing dot segments" {
        $outer = Join-Path $TestDrive "outer-$caseId"
        $inner = Join-Path $outer "release"
        New-Item -ItemType Directory -Path $outer | Out-Null
        Copy-Item -LiteralPath $release -Destination $inner -Recurse
        $destination = Join-Path $inner ".."
        { & $installer -SourceDirectory $inner -InstallDirectory $destination -UserConfigPath $userConfig -SkipDependencies } |
            Should -Throw '*uno dentro del otro*'
        Test-Path -LiteralPath (Join-Path $inner "TenchyShell.exe") | Should -BeTrue
    }

    It "allows sibling paths with a shared prefix" {
        $destination = "$release-installed"
        & $installer -SourceDirectory $release -InstallDirectory $destination -UserConfigPath $userConfig -SkipDependencies
        Test-Path -LiteralPath (Join-Path $destination "TenchyShell.exe") | Should -BeTrue
    }

    It "allows installation into the source directory itself" {
        & $installer -SourceDirectory $release -InstallDirectory $release -UserConfigPath $userConfig -SkipDependencies
        Test-Path -LiteralPath (Join-Path $release "TenchyShell.exe") | Should -BeTrue
    }

    It "rejects a junction in the destination ancestry" {
        $link = Join-Path $TestDrive "link-$caseId"
        New-Item -ItemType Junction -Path $link -Target $release | Out-Null
        try {
            { & $installer -SourceDirectory $release -InstallDirectory (Join-Path $link "nested") -UserConfigPath $userConfig -SkipDependencies } |
                Should -Throw
            Test-Path -LiteralPath (Join-Path $release "nested") | Should -BeFalse
        } finally {
            [IO.Directory]::Delete($link)
        }
    }

    It "rejects junctions inside the release before staging" {
        $link = Join-Path $release "linked"
        New-Item -ItemType Junction -Path $link -Target $TestDrive | Out-Null
        try {
            { & $installer -SourceDirectory $release -InstallDirectory $installDirectory -UserConfigPath $userConfig -SkipDependencies } |
                Should -Throw '*enlaces*'
            Test-Path -LiteralPath $installDirectory | Should -BeFalse
        } finally {
            [IO.Directory]::Delete($link)
        }
    }

    It "rejects overlapping paths through a SUBST drive" {
        $used = @([IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1) })
        $letter = @('Z','Y','X','W','V','U','T','S','R','Q','P') |
            Where-Object { $_ -notin $used -and -not (Get-PSDrive -Name $_ -ErrorAction SilentlyContinue) } |
            Select-Object -First 1
        if (-not $letter) { Set-ItResult -Skipped -Because 'No hay una letra de unidad libre'; return }
        $drive = $letter + ':'
        & subst.exe $drive $TestDrive
        if ($LASTEXITCODE -ne 0) { throw "No se pudo crear la unidad SUBST de prueba." }
        $createdPsDrive = $false
        try {
            if (-not (Get-PSDrive -Name $letter -ErrorAction SilentlyContinue)) {
                New-PSDrive -Name $letter -PSProvider FileSystem -Root ($drive + '\') -Scope Local | Out-Null
                $createdPsDrive = $true
            }
            $aliasRelease = Join-Path ($drive + '\') $caseId
            { & $installer -SourceDirectory $aliasRelease -InstallDirectory (Join-Path $release 'nested') -UserConfigPath $userConfig -SkipDependencies } |
                Should -Throw '*uno dentro del otro*'
            $nested = Join-Path $release 'nested'
            New-Item -ItemType Directory -Path $nested | Out-Null
            Copy-Item -LiteralPath (Join-Path $release 'TenchyShell.exe') -Destination $nested
            Copy-Item -LiteralPath (Join-Path $release 'TenchyShell.example.toml') -Destination $nested
            { & $installer -SourceDirectory $nested -InstallDirectory $aliasRelease -UserConfigPath $userConfig -SkipDependencies } |
                Should -Throw '*uno dentro del otro*'
        } finally {
            if ($createdPsDrive) { Remove-PSDrive -Name $letter -Force }
            $mapping = (& subst.exe | Out-String)
            if ($mapping -match ([regex]::Escape($drive + '\: => ' + $TestDrive))) {
                & subst.exe $drive /D
            } else { Write-Warning "La unidad SUBST cambió durante la prueba; se conserva para revisión." }
        }
    }

    It "keeps the original installation when staging cannot read the release" {
        & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig
        $current = Join-Path $installDirectory "TenchyShell.exe"
        Set-Content -LiteralPath $current -Value "original"
        $lockedFile = [IO.File]::Open((Join-Path $release "TenchyShell.exe"), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
        try {
            { & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } | Should -Throw
            (Get-Content -LiteralPath $current) | Should -Be "original"
        } finally {
            $lockedFile.Dispose()
        }
        @(Get-ChildItem -LiteralPath $TestDrive -Force -Filter ".TenchyShell.*").Count | Should -Be 0
    }

    It "restores the previous directory when activating the staged update fails" {
        & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig
        $current = Join-Path $installDirectory "TenchyShell.exe"
        Set-Content -LiteralPath $current -Value "original"
        Set-Content -LiteralPath (Join-Path $release "TenchyShell.exe") -Value "new release"
        Mock Move-Item -ParameterFilter { $LiteralPath -match '\.TenchyShell\.stage\.' } { throw "simulated activation failure" }
        { & $installer -SourceDirectory $release -SkipDependencies -InstallDirectory $installDirectory -UserConfigPath $userConfig } | Should -Throw "*simulated activation failure*"
        (Get-Content -LiteralPath $current) | Should -Be "original"
        @(Get-ChildItem -LiteralPath $TestDrive -Force -Filter ".TenchyShell.*").Count | Should -Be 0
    }
}
