[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$SourceDirectory,

    [string]$ArchivePath,

    [string]$ExpectedSha256,

    [string]$ReleaseTag,

    [string]$Repository = "Tenchys/tenchyshell",

    [string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA "TenchyShell\\app"),

    # Permite ejecutar pruebas aisladas sin modificar el perfil del usuario.
    [string]$UserConfigPath,

    [switch]$SkipDependencies
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($UserConfigPath)) {
    $profileDirectory = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    $userConfig = Join-Path $profileDirectory ".config\\tenchyshell\\config.toml"
} else {
    $userConfig = $UserConfigPath
}
$temporaryDirectory = $null

if (@($SourceDirectory, $ArchivePath, $ReleaseTag | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -ne 1) {
    throw "Indica exactamente uno de -SourceDirectory, -ArchivePath o -ReleaseTag."
}

try {
    if (-not [string]::IsNullOrWhiteSpace($ReleaseTag)) {
        # Solo se interpolan segmentos de GitHub. Rechazar separadores, escapes,
        # consultas y fragmentos impide cambiar el destino de la descarga.
        if ($Repository -cnotmatch '\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9_.-]{1,100}\z' -or
            ($Repository.Split('/')[1] -in @('.', '..'))) {
            throw "-Repository debe tener el formato propietario/repositorio."
        }
        if ($ReleaseTag -cnotmatch '\Av[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?\z') {
            throw "-ReleaseTag debe tener el formato vX.Y.Z o vX.Y.Z.W."
        }
        if ($PSBoundParameters.ContainsKey('ExpectedSha256') -and $ExpectedSha256 -notmatch '\A[A-Fa-f0-9]{64}\z') {
            throw "-ExpectedSha256 debe contener un SHA-256 de 64 caracteres."
        }

        $temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) ("TenchyShell.Install." + [Guid]::NewGuid().ToString("N"))
        # La descarga y validación se realizan también con -WhatIf; el temporal
        # es interno, se elimina en finally y no representa una instalación.
        New-Item -ItemType Directory -Path $temporaryDirectory -Force -WhatIf:$false | Out-Null
        $assetBaseName = "TenchyShell-$ReleaseTag-win-x64"
        $releaseBaseUri = "https://github.com/$Repository/releases/download/$ReleaseTag"
        $ArchivePath = Join-Path $temporaryDirectory "$assetBaseName.zip"
        $checksumPath = "$ArchivePath.sha256"

        Write-Host "Descargando release $ReleaseTag desde GitHub..."
        Invoke-WebRequest -Uri ([uri]"$releaseBaseUri/$assetBaseName.zip.sha256") -OutFile $checksumPath
        $publishedSha256 = (Get-Content -LiteralPath $checksumPath -Raw).Trim()
        if ($publishedSha256 -notmatch '\A[A-Fa-f0-9]{64}\z') {
            throw "El checksum publicado debe contener un SHA-256 de 64 caracteres."
        }
        if ($PSBoundParameters.ContainsKey('ExpectedSha256') -and
            -not [string]::Equals($ExpectedSha256, $publishedSha256, [StringComparison]::OrdinalIgnoreCase)) {
            throw "El checksum publicado no coincide con -ExpectedSha256; la instalación fue cancelada."
        }
        if (-not $PSBoundParameters.ContainsKey('ExpectedSha256')) { $ExpectedSha256 = $publishedSha256 }
        Invoke-WebRequest -Uri ([uri]"$releaseBaseUri/$assetBaseName.zip") -OutFile $ArchivePath
    }

    if (-not [string]::IsNullOrWhiteSpace($ArchivePath)) {
        if (-not (Test-Path -LiteralPath $ArchivePath -PathType Leaf)) {
            throw "No se encontró el ZIP del release: '$ArchivePath'."
        }
        if ($ExpectedSha256 -notmatch '^[A-Fa-f0-9]{64}$') {
            throw "-ExpectedSha256 debe contener el SHA-256 de 64 caracteres publicado junto al release."
        }

        # Get-FileHash respeta $WhatIfPreference en Windows PowerShell y no
        # devuelve un hash cuando el instalador se invoca con -WhatIf. La
        # comprobación es estrictamente de lectura, por lo que debe ejecutarse
        # antes de simular las operaciones que sí modifican el sistema.
        $previousWhatIfPreference = $WhatIfPreference
        try {
            $WhatIfPreference = $false
            $actualHash = (Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash
        }
        finally {
            $WhatIfPreference = $previousWhatIfPreference
        }
        if (-not [string]::Equals($actualHash, $ExpectedSha256, [StringComparison]::OrdinalIgnoreCase)) {
            throw "El checksum del ZIP no coincide; la instalación fue cancelada."
        }

        if ($null -eq $temporaryDirectory) {
            $temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) ("TenchyShell.Install." + [Guid]::NewGuid().ToString("N"))
        }
        $extractionDirectory = Join-Path $temporaryDirectory "release"
        # La extracción temporal valida el contenido del ZIP aun en modo
        # simulación; finally la elimina siempre sin dejar residuos.
        Expand-Archive -LiteralPath $ArchivePath -DestinationPath $extractionDirectory -WhatIf:$false
        $SourceDirectory = $extractionDirectory
    }

    $releaseExecutable = Join-Path $SourceDirectory "TenchyShell.exe"
    $templatePath = Join-Path $SourceDirectory "TenchyShell.example.toml"
    $templateScripts = Join-Path $SourceDirectory "scripts"

    if (-not (Test-Path -LiteralPath $releaseExecutable -PathType Leaf)) {
        throw "No se encontró TenchyShell.exe en '$SourceDirectory'."
    }
    if (-not (Test-Path -LiteralPath $templatePath -PathType Leaf)) {
        throw "No se encontró TenchyShell.example.toml en '$SourceDirectory'."
    }

function Test-CommandAvailable([string]$CommandName) {
    return $null -ne (Get-Command $CommandName -ErrorAction SilentlyContinue)
}

function Install-WingetDependency([string]$PackageId, [string]$DisplayName, [string]$CommandName) {
    if (Test-CommandAvailable $CommandName) {
        Write-Host "$DisplayName ya está disponible ($CommandName)."
        return
    }

    if (-not (Test-CommandAvailable "winget.exe")) {
        throw "No se encontró WinGet y falta $DisplayName. Instala App Installer/WinGet o vuelve a ejecutar con -SkipDependencies tras instalarlo manualmente."
    }

    if ($PSCmdlet.ShouldProcess($DisplayName, "Instalar con winget ($PackageId)")) {
        & winget.exe install --id $PackageId --exact --source winget --accept-package-agreements --accept-source-agreements
        if ($LASTEXITCODE -ne 0) {
            throw "WinGet no pudo instalar $DisplayName (código $LASTEXITCODE)."
        }
    }
}

function Remove-PrivateInstallDirectory([string]$Path, [string]$ExpectedParent) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $directory = Get-Item -LiteralPath $Path -Force
    if (-not $directory.PSIsContainer -or
        ([IO.Path]::GetDirectoryName($directory.FullName) -ne $ExpectedParent) -or
        ($directory.Name -notmatch '^\.TenchyShell\.(stage|backup)\.[0-9a-f]{32}$') -or
        ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "No se pudo verificar el directorio auxiliar de instalación '$Path'."
    }
    Remove-Item -LiteralPath $directory.FullName -Recurse -Force -Confirm:$false
}

function Install-ReleaseDirectory([string]$Source, [string]$Destination) {
    $destinationPath = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination))
    $separators = [char[]]@('\', '/')
    if ($destinationPath.TrimEnd($separators) -eq [IO.Path]::GetPathRoot($destinationPath).TrimEnd($separators)) {
        throw "El destino de instalación no puede ser una raíz del sistema."
    }
    $destinationPath = $destinationPath.TrimEnd($separators)
    $parent = [IO.Path]::GetDirectoryName($destinationPath)
    if ([string]::IsNullOrWhiteSpace($parent)) { throw "El destino de instalación no puede ser una raíz del sistema." }
    New-Item -ItemType Directory -Path $parent -Force | Out-Null

    $suffix = [Guid]::NewGuid().ToString("N")
    $stage = Join-Path $parent ".TenchyShell.stage.$suffix"
    $backup = Join-Path $parent ".TenchyShell.backup.$suffix"
    $originalMoved = $false
    $installed = $false

    try {
        New-Item -ItemType Directory -Path $stage | Out-Null
        if (Test-Path -LiteralPath $destinationPath) {
            $existing = Get-Item -LiteralPath $destinationPath -Force
            if (-not $existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "El destino '$destinationPath' no es un directorio de instalación ordinario."
            }

            # Preserve files already present in an installation, including
            # local customizations and files outside the current release.
            foreach ($entry in Get-ChildItem -LiteralPath $destinationPath -Force) {
                Copy-Item -LiteralPath $entry.FullName -Destination $stage -Recurse -Force
            }
        }
        foreach ($entry in Get-ChildItem -LiteralPath $Source -Force) {
            Copy-Item -LiteralPath $entry.FullName -Destination $stage -Recurse -Force
        }
        foreach ($requiredFile in @("TenchyShell.exe", "TenchyShell.example.toml")) {
            if (-not (Test-Path -LiteralPath (Join-Path $stage $requiredFile) -PathType Leaf)) {
                throw "La instalación preparada no contiene '$requiredFile'."
            }
        }

        # Staging and backup are siblings so activation is performed by a
        # directory rename, after all release files were copied successfully.
        if (Test-Path -LiteralPath $destinationPath) {
            $currentExecutable = Join-Path $destinationPath "TenchyShell.exe"
            if (Test-Path -LiteralPath $currentExecutable -PathType Leaf) {
                $running = @(Get-Process -Name TenchyShell -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $currentExecutable })
                if ($running.Count -gt 0) { throw "Cierra TenchyShell antes de actualizar la instalación '$destinationPath'." }
                try {
                    $probe = [IO.File]::Open($currentExecutable, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
                    $probe.Dispose()
                } catch { throw "La instalación está en uso o bloqueada. Cierra TenchyShell antes de actualizar: $($_.Exception.Message)" }
            }
            Move-Item -LiteralPath $destinationPath -Destination $backup
            $originalMoved = $true
        }
        Move-Item -LiteralPath $stage -Destination $destinationPath
        $installed = $true
    } catch {
        if ($originalMoved -and -not $installed) {
            try {
                if (Test-Path -LiteralPath $destinationPath) { throw "El destino reapareció durante la actualización." }
                Move-Item -LiteralPath $backup -Destination $destinationPath
            } catch {
                throw "Falló la actualización y no se pudo restaurar la instalación anterior. La copia de recuperación está en '$backup': $($_.Exception.Message)"
            }
        }
        throw
    } finally {
        try { Remove-PrivateInstallDirectory $stage $parent } catch { Write-Warning $_.Exception.Message }
        if ($installed -and $originalMoved) {
            try { Remove-PrivateInstallDirectory $backup $parent } catch { Write-Warning "La instalación está preparada; queda una copia de recuperación en '$backup': $($_.Exception.Message)" }
        }
    }
}

    if (-not $SkipDependencies) {
        Install-WingetDependency "Microsoft.WindowsTerminal" "Windows Terminal" "wt.exe"
        $arkePath = Join-Path $env:ProgramFiles "Arke\arke.exe"
        if (Test-Path -LiteralPath $arkePath -PathType Leaf) {
            Write-Host "Arke está disponible en '$arkePath'."
        } else {
            Write-Warning "No se encontró Arke en '$arkePath'. Instálalo o configura [file_manager] con otro gestor."
        }
    }

    if ($PSCmdlet.ShouldProcess($InstallDirectory, "Instalar TenchyShell")) {
        Install-ReleaseDirectory $SourceDirectory $InstallDirectory
    }

    if (-not (Test-Path -LiteralPath $userConfig -PathType Leaf)) {
        if ($PSCmdlet.ShouldProcess($userConfig, "Crear configuración inicial")) {
            New-Item -ItemType Directory -Path (Split-Path -Parent $userConfig) -Force | Out-Null
            Copy-Item -LiteralPath $templatePath -Destination $userConfig
        }
        Write-Host "Configuración inicial preparada en: $userConfig"
    } else {
        Write-Host "Se conserva la configuración existente: $userConfig"
    }

    # Los scripts de ejemplo se resuelven de forma relativa a config.toml.
    # Se copian únicamente si no existían para no modificar personalizaciones.
    if (Test-Path -LiteralPath $templateScripts -PathType Container) {
        $userScripts = Join-Path (Split-Path -Parent $userConfig) "scripts"
        foreach ($scriptFile in Get-ChildItem -LiteralPath $templateScripts -File) {
            $destination = Join-Path $userScripts $scriptFile.Name
            if (-not (Test-Path -LiteralPath $destination -PathType Leaf) -and
                $PSCmdlet.ShouldProcess($destination, "Copiar script de ejemplo")) {
                New-Item -ItemType Directory -Path $userScripts -Force | Out-Null
                Copy-Item -LiteralPath $scriptFile.FullName -Destination $destination
            }
        }
    }

    Write-Host "TenchyShell instalado en: $InstallDirectory"
    Write-Host "Verifica dependencias con: & '$InstallDirectory\\TenchyShell.exe' --check"
}
finally {
    if ($null -ne $temporaryDirectory -and (Test-Path -LiteralPath $temporaryDirectory)) {
        # La extracción sirve para validar un ZIP incluso con -WhatIf; esta
        # limpieza es interna y nunca debe quedar anulada por ShouldProcess.
        Remove-Item -LiteralPath $temporaryDirectory -Recurse -Force -WhatIf:$false -Confirm:$false
    }
}
