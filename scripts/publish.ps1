[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot "src\TenchyShell.App\TenchyShell.App.csproj"
$output = Join-Path $repoRoot "publish\TenchyShell\$Configuration\win-x64"

dotnet publish $project `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    --output $output
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish terminó con código $LASTEXITCODE; no se generará un manifiesto de benchmark."
}

# En el repositorio el TOML vive bajo config/. En la publicación es un
# hermano de scripts/; el instalador conserva esta última distribución.
$exampleConfiguration = Get-Content -LiteralPath (Join-Path $repoRoot "config\TenchyShell.example.toml") -Raw
$exampleConfiguration.Replace('"../scripts/mouse-battery.example.ps1"', '"scripts/mouse-battery.example.ps1"') |
    Set-Content -LiteralPath (Join-Path $output "TenchyShell.example.toml") -Encoding utf8 -NoNewline
Copy-Item (Join-Path $repoRoot "config\TenchyShell.without-explorer.example.toml") (Join-Path $output "TenchyShell.without-explorer.example.toml") -Force
New-Item -ItemType Directory -Path (Join-Path $output "scripts") -Force | Out-Null
Copy-Item (Join-Path $repoRoot "scripts\mouse-battery.example.ps1") (Join-Path $output "scripts\mouse-battery.example.ps1") -Force
Copy-Item (Join-Path $repoRoot "scripts\summarize-live-telemetry.ps1") (Join-Path $output "scripts\summarize-live-telemetry.ps1") -Force

$assetsOutput = Join-Path $output "Assets"
New-Item -ItemType Directory -Path $assetsOutput -Force | Out-Null
Copy-Item (Join-Path $repoRoot "assert\ChatGPT Image 8 sept 2026, 12_10_28 a.m.png") (Join-Path $assetsOutput "TenchyShellSplash.png") -Force

$gitCommit = $null
$gitDirty = $null
$safeRepoRoot = $repoRoot.Replace('\', '/')
try {
    $value = & git -c "safe.directory=$safeRepoRoot" -C $repoRoot rev-parse HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $value -match '^[0-9a-fA-F]{40}$') { $gitCommit = [string]$value }
    $status = @(& git -c "safe.directory=$safeRepoRoot" -C $repoRoot status --porcelain 2>$null)
    if ($LASTEXITCODE -eq 0) { $gitDirty = $status.Count -gt 0 }
} catch {
    # Una publicación fuera del checkout sigue siendo válida para uso normal,
    # pero el orquestador oficial rechazará un manifiesto sin commit.
}
[ordered]@{
    schemaVersion = 1
    product = "TenchyShell"
    configuration = $Configuration
    runtime = "win-x64"
    publishedAt = (Get-Date).ToUniversalTime().ToString("O")
    gitCommit = $gitCommit
    gitDirty = $gitDirty
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output "benchmark-release.json") -Encoding utf8

Write-Host "Publicación lista en: $output"
Write-Host "Comprobación: $output\TenchyShell.exe --check $output\TenchyShell.example.toml"
