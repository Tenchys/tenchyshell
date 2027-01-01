param(
    [string]$BatchId = "",
    [switch]$SmokeTest,
    [ValidateRange(-1, 1800)]
    [int]$StabilizationSeconds = -1,
    [string]$RequiredUser = "serod",
    [switch]$PlanOnly
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$measureScript = Join-Path $PSScriptRoot "measure-performance.ps1"
$publishDirectory = Join-Path $repoRoot "publish\TenchyShell\Release\win-x64"
$shellExecutable = Join-Path $publishDirectory "TenchyShell.exe"
$withoutExplorerConfiguration = Join-Path $publishDirectory "TenchyShell.without-explorer.example.toml"
$releaseManifestPath = Join-Path $publishDirectory "benchmark-release.json"
$benchmarkRoot = Join-Path $env:LOCALAPPDATA "TenchyShell\benchmarks\diagnostic"
$liveBenchmarkDirectory = Join-Path $env:LOCALAPPDATA "TenchyShell\benchmarks\live"
$logPath = Join-Path $env:LOCALAPPDATA "TenchyShell\logs\tenchyshell.log"
$benchmarkSessionId = (Get-Process -Id $PID).SessionId
$toolNames = @("wezterm", "wezterm-gui", "yazi")
$voluntaryProcessNames = @("brave", "chrome", "firefox", "msedge", "opera", "dropbox", "onedrive")
$matrix = @(
    [pscustomobject]@{ Scenario = "TenchyShell"; Phase = "Idle" }
)

if (-not $SmokeTest -and [string]::IsNullOrWhiteSpace($BatchId)) { throw "El benchmark oficial requiere -BatchId." }
if (-not [string]::IsNullOrWhiteSpace($BatchId) -and $BatchId -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
    throw "BatchId solo admite letras ASCII, números, punto, guion y guion bajo (máximo 64 caracteres)."
}
if ($StabilizationSeconds -lt 0) { $StabilizationSeconds = if ($SmokeTest) { 0 } else { 300 } }

if (-not ("TenchyShellPerformanceOrchestratorInputV4" -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TenchyShellPerformanceOrchestratorInputV4
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string windowName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern uint GetProcessId(IntPtr process);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);

    private static bool OwnsWindow(IntPtr window, uint expectedProcessId, IntPtr process, long expectedCreation)
    {
        uint processId;
        long creation, exit, kernel, user;
        return window != IntPtr.Zero && expectedProcessId != 0 &&
            process != IntPtr.Zero && expectedCreation > 0 && GetProcessId(process) == expectedProcessId &&
            WaitForSingleObject(process, 0) == 0x102 &&
            GetProcessTimes(process, out creation, out exit, out kernel, out user) && creation == expectedCreation &&
            GetWindowThreadProcessId(window, out processId) != 0 && processId == expectedProcessId;
    }

    public static bool TryCloseWindow(IntPtr window, uint expectedProcessId, IntPtr process, long expectedCreation)
    {
        return OwnsWindow(window, expectedProcessId, process, expectedCreation) &&
            PostMessage(window, 0x0010, UIntPtr.Zero, IntPtr.Zero);
    }

    public static bool TrySendQuit(IntPtr window, uint expectedProcessId, IntPtr process, long expectedCreation)
    {
        const uint Q = 0x51;
        var scan = MapVirtualKey(Q, 0);
        if (scan == 0 || !OwnsWindow(window, expectedProcessId, process, expectedCreation)) return false;
        // Enviar únicamente a la ventana comprobada, sin generar entrada global.
        var down = new IntPtr(unchecked((int)(1u | (scan << 16))));
        var up = new IntPtr(unchecked((int)(0xC0000001u | (scan << 16))));
        if (!PostMessage(window, 0x0100, new UIntPtr(Q), down)) return false;
        return OwnsWindow(window, expectedProcessId, process, expectedCreation) &&
            PostMessage(window, 0x0101, new UIntPtr(Q), up);
    }

    public static bool IsShellSurfacePresent()
    {
        return FindWindow("Shell_TrayWnd", null) != IntPtr.Zero || GetShellWindow() != IntPtr.Zero;
    }
}
'@
}

function Get-ToolProcesses {
    return @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.SessionId -eq $benchmarkSessionId -and $toolNames -contains $_.ProcessName.ToLowerInvariant()
    })
}

function Get-SessionProcessIds {
    return @(Get-SessionProcessSnapshot |
        ForEach-Object { [int]$_.ProcessId })
}

function Get-SessionProcessSnapshot {
    $snapshot = @(Get-CimInstance Win32_Process -ErrorAction Stop |
        Where-Object { [int]$_.SessionId -eq $benchmarkSessionId })
    if (@($snapshot | Where-Object { [int]$_.ProcessId -eq $PID }).Count -ne 1) {
        throw "No se pudo confirmar la integridad de la consulta de procesos de la sesión."
    }
    return $snapshot
}

function Test-IdleWorkloadCommand([string]$CommandLine) {
    if ([string]::IsNullOrWhiteSpace($CommandLine) -or [string]::IsNullOrWhiteSpace($idleWorkloadClass)) { return $false }
    $token = [regex]::Escape($idleWorkloadClass)
    return $CommandLine -match ('(?:^|\s)--class\s+(?:"' + $token + '"|''' + $token + '''|' + $token + ')(?=\s|$)')
}

function Get-IdleWorkloadRoots([int[]]$ProtectedIds) {
    $protected = [Collections.Generic.HashSet[int]]::new()
    foreach ($id in @($ProtectedIds)) { [void]$protected.Add([int]$id) }
    return @(Get-SessionProcessSnapshot | Where-Object {
        -not $protected.Contains([int]$_.ProcessId) -and
        @("wezterm", "wezterm-gui") -contains ([IO.Path]::GetFileNameWithoutExtension([string]$_.Name).ToLowerInvariant()) -and
        (Test-IdleWorkloadCommand ([string]$_.CommandLine))
    })
}

function Get-ProcessTreeIds([int[]]$RootIds, [int[]]$ProtectedIds) {
    $protected = [Collections.Generic.HashSet[int]]::new()
    foreach ($id in @($ProtectedIds)) { [void]$protected.Add([int]$id) }
    $ids = [Collections.Generic.HashSet[int]]::new()
    foreach ($id in @($RootIds)) {
        if ([int]$id -gt 0 -and -not $protected.Contains([int]$id)) { [void]$ids.Add([int]$id) }
    }

    $snapshot = @(Get-SessionProcessSnapshot)
    $changed = $true
    while ($changed) {
        $changed = $false
        foreach ($process in $snapshot) {
            $processId = [int]$process.ProcessId
            $parentId = [int]$process.ParentProcessId
            if (-not $protected.Contains($processId) -and $ids.Contains($parentId) -and $ids.Add($processId)) {
                $changed = $true
            }
        }
    }
    return @($ids)
}

function Get-RemainingProcessDetails([int[]]$ProcessIds) {
    $ids = [Collections.Generic.HashSet[int]]::new()
    foreach ($id in @($ProcessIds)) { [void]$ids.Add([int]$id) }
    return @(Get-SessionProcessSnapshot | Where-Object { $ids.Contains([int]$_.ProcessId) } |
        Sort-Object ProcessId |
        ForEach-Object {
            $command = [string]$_.CommandLine
            if ($command.Length -gt 180) { $command = $command.Substring(0, 180) + "..." }
            "$($_.Name)[$($_.ProcessId)] parent[$($_.ParentProcessId)] command=[$command]"
        })
}

function Get-TenchyShellProcesses {
    return @(Get-Process -Name TenchyShell -ErrorAction SilentlyContinue | Where-Object SessionId -eq $benchmarkSessionId)
}

function Test-DesktopShellSurfaceAbsent {
    return -not [TenchyShellPerformanceOrchestratorInputV4]::IsShellSurfacePresent()
}

function Wait-Condition([scriptblock]$Condition, [int]$TimeoutSeconds, [string]$FailureMessage) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw $FailureMessage
}

function Test-BenchmarkReadyMarker([string]$StandardOutputPath, [string]$RunId) {
    $readyMarker = "TenchyShell benchmark ready [sessionId=$RunId]"
    return @(Get-Content -LiteralPath $StandardOutputPath -ErrorAction SilentlyContinue) -ccontains $readyMarker
}

function Wait-TenchyShellReady([Diagnostics.Process]$Process, [string]$StandardOutputPath, [string]$RunId, [int]$TimeoutSeconds = 35) {
    Wait-Condition {
        if ($Process.HasExited) { throw "TenchyShell terminó antes de completar el arranque (código $($Process.ExitCode))." }
        if ($Process.SessionId -ne $benchmarkSessionId -or $Process.ProcessName -ne "TenchyShell") {
            throw "El proceso iniciado no corresponde a TenchyShell en la sesión del benchmark."
        }
        $ready = Test-BenchmarkReadyMarker $StandardOutputPath $RunId
        $explorerProcesses = @(Get-Process -Name explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $benchmarkSessionId)
        $ready -and -not $Process.HasExited -and $explorerProcesses.Count -eq 0 -and (Test-DesktopShellSurfaceAbsent)
    } $TimeoutSeconds "TenchyShell no confirmó el arranque completo de esta captura sin Explorer."
}

function Get-CaptureSettings([string]$Phase) {
    if ($SmokeTest) {
        return [ordered]@{ Repetitions = 1; SamplesPerRepetition = 7; IntervalMilliseconds = 1000; WarmupSeconds = 0; InterRepetitionSeconds = 0; WorkflowLaunchSecond = 1; WorkflowCloseSecond = 3; WorkflowVerifyClosedSecond = 5; StressActionSeconds = @(1, 2, 3, 4, 5) }
    }
    return [ordered]@{ Repetitions = 5; SamplesPerRepetition = 30; IntervalMilliseconds = 1000; WarmupSeconds = 10; InterRepetitionSeconds = 15; WorkflowLaunchSecond = 5; WorkflowCloseSecond = 20; WorkflowVerifyClosedSecond = 25; StressActionSeconds = @(5, 10, 15, 20, 25) }
}

function Get-CollectorDurationSeconds($Settings) {
    $measurement = [double]$Settings.Repetitions * [double]$Settings.SamplesPerRepetition * [double]$Settings.IntervalMilliseconds / 1000
    $rests = [Math]::Max(0, [int]$Settings.Repetitions - 1) * [int]$Settings.InterRepetitionSeconds
    return [int][Math]::Ceiling([int]$Settings.WarmupSeconds + $measurement + $rests)
}

function Read-ReleaseManifest {
    foreach ($path in @($shellExecutable, $withoutExplorerConfiguration, $releaseManifestPath, $measureScript)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Falta el artefacto requerido: $path" }
    }
    $manifest = Get-Content -LiteralPath $releaseManifestPath -Raw | ConvertFrom-Json
    if ($manifest.schemaVersion -ne 1 -or $manifest.product -cne "TenchyShell" -or $manifest.configuration -cne "Release" -or $manifest.runtime -cne "win-x64") { throw "benchmark-release.json no describe una publicación Release win-x64 compatible." }
    return $manifest
}

function Get-CheckoutIdentity([string]$Root) {
    $commit = $null; $dirty = $null
    try {
        $safeRoot = $Root.Replace('\', '/')
        $value = & git -c "safe.directory=$safeRoot" -C $Root rev-parse HEAD 2>$null
        if ($LASTEXITCODE -eq 0 -and $value -match '^[0-9a-fA-F]{40}$') { $commit = [string]$value }
        $status = @(& git -c "safe.directory=$safeRoot" -C $Root status --porcelain 2>$null)
        if ($LASTEXITCODE -eq 0) { $dirty = $status.Count -gt 0 }
    } catch { }
    return @{ commit = $commit; dirty = $dirty }
}

function Test-ReleaseIdentity($Manifest, $Checkout) {
    return $Manifest.schemaVersion -eq 1 -and $Manifest.product -ceq "TenchyShell" -and
        $Manifest.configuration -ceq "Release" -and $Manifest.runtime -ceq "win-x64" -and
        $Manifest.gitCommit -is [string] -and $Manifest.gitCommit -match '^[0-9a-fA-F]{40}$' -and
        $Manifest.gitDirty -is [bool] -and -not $Manifest.gitDirty -and
        $Checkout.dirty -is [bool] -and -not $Checkout.dirty -and
        $Checkout.commit -ceq $Manifest.gitCommit
}

function Get-LiveInventory([string]$Directory) {
    $started = [datetime]::UtcNow.ToString("O")
    $result = @{ method = "sha256_stream_v1"; scope = "live-*.jsonl_and_owner"; startedAt = $started
        completedAt = $null; status = "indeterminate"; fileCount = 0; bytes = 0L; fingerprint = $null }
    try {
        try { $item = Get-Item -LiteralPath $Directory -Force -ErrorAction Stop }
        catch [System.Management.Automation.ItemNotFoundException] {
            $result.status = "absent"
            return $result
        }
        if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Directorio no verificable." }
        $listFiles = {
            @(Get-ChildItem -LiteralPath $Directory -Force -File -ErrorAction Stop |
                Where-Object { $_.Name -clike 'live-*.jsonl' -or $_.Name -clike 'live-*.jsonl.owner' } |
                Sort-Object -Property Name -CaseSensitive)
        }
        $files = @(& $listFiles)
        $entries = [Collections.Generic.List[string]]::new()
        $metadata = [Collections.Generic.List[string]]::new()
        foreach ($file in $files) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Archivo no verificable." }
            $before = "$($file.Name)|$($file.Length)|$($file.LastWriteTimeUtc.Ticks)"
            $stream = [IO.File]::Open($file.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
            $sha = [Security.Cryptography.SHA256]::Create()
            try {
                if ($stream.Length -ne $file.Length) { throw "Longitud cambiante." }
                $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "")
                if ($stream.Position -ne $file.Length) { throw "Lectura incompleta." }
            } finally { $sha.Dispose(); $stream.Dispose() }
            $fresh = Get-Item -LiteralPath $file.FullName -Force -ErrorAction Stop
            if ($before -cne "$($fresh.Name)|$($fresh.Length)|$($fresh.LastWriteTimeUtc.Ticks)") { throw "Archivo cambiante." }
            $metadata.Add($before)
            $entries.Add("$($file.Name)|$($file.Length)|$hash")
            $result.bytes += $file.Length
        }
        $after = @(& $listFiles | ForEach-Object { "$($_.Name)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" })
        if (($metadata -join "`n") -cne ($after -join "`n")) { throw "Listado cambiante." }
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $result.fingerprint = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($entries -join "`n")))).Replace("-", "") }
        finally { $sha.Dispose() }
        $result.fileCount = $files.Count
        $result.status = if ($files.Count -eq 0) { "empty" } else { "complete" }
    } catch { $result.status = "indeterminate"; $result.fingerprint = $null }
    finally { $result.completedAt = [datetime]::UtcNow.ToString("O") }
    return $result
}

function Test-LiveInventoryEndpoint($Endpoint) {
    if ($null -eq $Endpoint -or $Endpoint.method -cne "sha256_stream_v1" -or
        $Endpoint.scope -cne "live-*.jsonl_and_owner" -or $Endpoint.status -isnot [string] -or
        $Endpoint.status -cnotin @("absent", "empty", "complete") -or
        ($Endpoint.fileCount -isnot [int] -and $Endpoint.fileCount -isnot [long]) -or
        ($Endpoint.bytes -isnot [int] -and $Endpoint.bytes -isnot [long]) -or
        $Endpoint.fileCount -lt 0 -or $Endpoint.bytes -lt 0) { return $false }
    if ($Endpoint.status -ceq "absent") {
        return $Endpoint.fileCount -eq 0 -and $Endpoint.bytes -eq 0 -and $null -eq $Endpoint.fingerprint
    }
    if ($Endpoint.fingerprint -isnot [string] -or $Endpoint.fingerprint -notmatch '^[0-9a-fA-F]{64}$') { return $false }
    if ($Endpoint.status -ceq "empty") {
        return $Endpoint.fileCount -eq 0 -and $Endpoint.bytes -eq 0 -and
            $Endpoint.fingerprint -eq "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855"
    }
    return $Endpoint.fileCount -gt 0
}

function Test-LiveInventoryEqual($Before, $After) {
    if (-not (Test-LiveInventoryEndpoint $Before) -or -not (Test-LiveInventoryEndpoint $After) -or
        $After.status -cne $Before.status -or $Before.fileCount -ne $After.fileCount -or $Before.bytes -ne $After.bytes) { return $false }
    if ($Before.status -eq "absent") { return $true }
    return -not [string]::IsNullOrEmpty($Before.fingerprint) -and $Before.fingerprint -ceq $After.fingerprint
}

function Start-IdleTools {
    param([int[]]$ProtectedIds = @(), [hashtable]$WorkloadState)
    if (@($ProtectedIds).Count -eq 0) { $ProtectedIds = @(Get-SessionProcessIds) }
    $WorkloadState.attempted = $true
    $launcher = Start-Process -FilePath "wezterm-gui.exe" -ArgumentList @("start", "--always-new-process", "--class", $idleWorkloadClass, "--", "yazi.exe") -PassThru
    $WorkloadState.launchPid = $launcher.Id
    try { $WorkloadState.launchStartedAt = $launcher.StartTime.ToUniversalTime().ToString("O") } catch { }
    finally { $launcher.Dispose() }
    Wait-Condition {
        $tools = @(Get-ToolProcesses | Where-Object { $_.Id -notin $ProtectedIds })
        @($tools | Where-Object ProcessName -eq "yazi").Count -ge 1 -and @($tools | Where-Object { $_.ProcessName -in @("wezterm", "wezterm-gui") }).Count -ge 1
    } 15 "No aparecieron WezTerm y Yazi dentro del tiempo esperado."
    return $ProtectedIds
}

function Close-OwnedToolsNormally([int[]]$ProtectedIds, [hashtable]$WorkloadState) {
    $roots = @(Get-IdleWorkloadRoots $ProtectedIds)
    if ($roots.Count -eq 0) {
        # La llamada puede producirse por segunda vez, después de que la raíz
        # haya salido. Solo se conserva el árbol capturado en la primera pasada;
        # nunca se infiere propiedad por el nombre de un proceso.
        $knownIds = @($WorkloadState.ProcessIds)
        if ($knownIds.Count -eq 0) { throw "No se encontró la raíz Idle ni un árbol registrado; no se puede confirmar la limpieza." }
        $targetState = $WorkloadState
        $targetState.ProcessIds = @(Get-ProcessTreeIds $targetState.ProcessIds $ProtectedIds)
        $remaining = @(Get-RemainingProcessDetails $targetState.ProcessIds)
        if ($remaining.Count -eq 0) { return }
        $details = $remaining -join "; "
        throw "Se encontraron procesos del workload Idle sin raíz WezTerm; no se forzó ningún proceso. Restantes: $details"
    }
    if ($roots.Count -ne 1) { throw "Se esperaba una ventana propia de WezTerm y se encontraron $($roots.Count) procesos raíz." }

    $rootId = [int]$roots[0].ProcessId
    if ($rootId -le 0 -or $rootId -ne [int]$WorkloadState.launchPid -or
        $rootId -in $ProtectedIds -or [string]::IsNullOrWhiteSpace([string]$WorkloadState.launchStartedAt)) {
        throw "No se puede verificar la identidad de creación de la raíz Idle; no se solicitó su cierre."
    }
    $rootProcess = Get-Process -Id $rootId -ErrorAction SilentlyContinue
    if ($null -eq $rootProcess) { throw "La raíz Idle ya no está disponible." }
    try {
        # Mantener abierto el handle del proceso impide reutilizar su PID durante la solicitud.
        $processHandle = $rootProcess.Handle
        if ($rootProcess.HasExited -or $rootProcess.SessionId -ne $benchmarkSessionId -or
            $rootProcess.StartTime.ToUniversalTime().ToString("O") -cne [string]$WorkloadState.launchStartedAt) {
            throw "La identidad de creación de la raíz Idle cambió; no se solicitó su cierre."
        }
        $creation = $rootProcess.StartTime.ToUniversalTime().ToFileTimeUtc()
        # Usar un contenedor mutable permite ampliar el conjunto si un proceso del
        # árbol crea un descendiente mientras esperamos su salida.
        $WorkloadState.ProcessIds = @(Get-ProcessTreeIds @($rootId) $ProtectedIds)
        $targetState = @{ Ids = $WorkloadState.ProcessIds }
        $rootProcess.Refresh()
        $window = $rootProcess.MainWindowHandle
        if ($rootProcess.HasExited -or $window -eq [IntPtr]::Zero) {
            throw "La ventana de WezTerm del workload Idle no está disponible."
        }
        $quitSent = [TenchyShellPerformanceOrchestratorInputV4]::TrySendQuit($window, [uint32]$rootId, $processHandle, $creation)
        if (-not $quitSent) {
            Write-Warning "No se pudo enviar la salida a Yazi; se solicitará el cierre cooperativo si se confirma la identidad."
            if ($rootProcess.HasExited -or -not [TenchyShellPerformanceOrchestratorInputV4]::TryCloseWindow($window, [uint32]$rootId, $processHandle, $creation)) {
                throw "No se pudo verificar ni cerrar cooperativamente la ventana de prueba."
            }
        } else {
            Write-Host "Salida normal de Yazi solicitada mediante Win32 en la ventana dirigida."
        }
    }
    finally { $rootProcess.Dispose() }

    try {
        Wait-Condition {
            $targetState.Ids = @(Get-ProcessTreeIds $targetState.Ids $ProtectedIds)
            $WorkloadState.ProcessIds = $targetState.Ids
            @(Get-RemainingProcessDetails $targetState.Ids).Count -eq 0
        } 10 "WezTerm/Yazi no terminó normalmente."
    } catch {
        $remaining = @(Get-RemainingProcessDetails $targetState.Ids)
        $details = if ($remaining.Count -eq 0) { "ninguno (el árbol terminó tras el timeout)" } else { $remaining -join "; " }
        throw "WezTerm/Yazi no terminó normalmente dentro del plazo; no se forzó ningún proceso. Restantes: $details"
    }
    if (@(Get-IdleWorkloadRoots $ProtectedIds).Count -ne 0 -or
        @(Get-RemainingProcessDetails $WorkloadState.ProcessIds).Count -ne 0) {
        throw "Persisten procesos del workload Idle después del cierre cooperativo."
    }
}

function Read-SharedLines([string]$Path) {
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    $reader = $null
    try {
        $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8, $true)
        $buffer = [char[]]::new(4096)
        $line = [Text.StringBuilder]::new()
        while (($count = $reader.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $chunk = [string]::new($buffer, 0, $count)
            $start = 0
            while (($end = $chunk.IndexOf("`n", $start)) -ge 0) {
                [void]$line.Append($chunk.Substring($start, $end - $start))
                [pscustomobject]@{ Text = $line.ToString().TrimEnd("`r"); Complete = $true }
                [void]$line.Clear()
                $start = $end + 1
            }
            [void]$line.Append($chunk.Substring($start))
        }
        if ($line.Length -gt 0) { [pscustomobject]@{ Text = $line.ToString(); Complete = $false } }
    }
    finally {
        if ($null -ne $reader) { $reader.Dispose() }
        $stream.Dispose()
    }
}

function Get-SessionTelemetry([string]$RunId, [string]$Destination) {
    $recordCount = 0
    $invalidJsonLines = 0
    $truncatedLines = 0
    $readErrors = 0
    $writer = $null
    $writeFailed = $false
    try {
        $files = @()
        try {
            $files = @(Get-ChildItem -LiteralPath $liveBenchmarkDirectory -Filter "live-*.jsonl" -File -ErrorAction Stop)
            if ($files.Count -eq 0) { $readErrors++ }
        } catch { $readErrors++ }
        foreach ($file in $files) {
            try {
                Read-SharedLines $file.FullName | ForEach-Object {
                    $entry = $_
                    if (-not $entry.Complete) { $truncatedLines++; return }
                    if ([string]::IsNullOrWhiteSpace($entry.Text)) { return }
                    try { $record = $entry.Text | ConvertFrom-Json -ErrorAction Stop }
                    catch { $invalidJsonLines++; return }
                    if ([string]::IsNullOrWhiteSpace([string]$record.sessionId)) { $invalidJsonLines++; return }
                    if ([string]$record.sessionId -cne $RunId) { return }
                    try {
                        if ($null -eq $writer) {
                            $writer = [IO.StreamWriter]::new($Destination, $false, [Text.UTF8Encoding]::new($false))
                        }
                        $writer.WriteLine($entry.Text)
                    }
                    catch { $writeFailed = $true; throw }
                    $recordCount++
                }
            } catch {
                if ($writeFailed) { throw }
                $readErrors++
            }
        }
    }
    finally { if ($null -ne $writer) { $writer.Dispose() } }
    $uncertain = $readErrors -gt 0 -or $truncatedLines -gt 0 -or $invalidJsonLines -gt 0
    return [ordered]@{
        applicable = $true
        status = if (-not $uncertain -and $recordCount -gt 0) { "complete" } else { "incomplete" }
        sessionIds = @(if ($recordCount -gt 0) { $RunId })
        records = $recordCount; invalidJsonLines = $invalidJsonLines
        truncatedLines = $truncatedLines; readErrors = $readErrors
        sourceCoverageUncertain = $uncertain; complete = (-not $uncertain -and $recordCount -gt 0)
    }
}

function Get-RunTelemetryIntegrity([string]$RunId, [string]$Destination, [switch]$RecorderSuppressed) {
    if ($RecorderSuppressed) {
        # --automated-benchmark suprime el recorder live por diseño.
        return [ordered]@{
            applicable = $false; status = "not_applicable"
            reason = "automated_benchmark_recorder_suppressed"
            sessionIds = @(); records = $null; complete = $null
            invalidJsonLines = $null; truncatedLines = $null; readErrors = $null
            sourceCoverageUncertain = $null
        }
    }
    return Get-SessionTelemetry $RunId $Destination
}

function Test-RunTelemetryUsable($Integrity) {
    if ($null -eq $Integrity) { return $false }
    if ($Integrity.applicable -isnot [bool]) { return $false }
    if (-not $Integrity.applicable) {
        return $Integrity.status -ceq "not_applicable" -and $Integrity.reason -ceq "automated_benchmark_recorder_suppressed"
    }
    return $Integrity.complete -is [bool] -and $Integrity.complete -and $Integrity.status -ceq "complete"
}

function Get-ResourceAnalysis([string]$CapturePath, [string]$RunId) {
    $capture = Get-Content -LiteralPath $CapturePath -Raw | ConvertFrom-Json
    $rows = [Collections.Generic.List[object]]::new()
    foreach ($run in @($capture.runs)) {
        foreach ($sample in @($run.samples)) {
            foreach ($process in @($sample.processes)) {
                [void]$rows.Add([pscustomobject]@{ id = [int]$process.id; name = [string]$process.name; capturedAt = [datetime]$sample.capturedAt; privateBytes = [long]$process.privateBytes; workingSetBytes = [long]$process.workingSetBytes; handles = [int]$process.handles; threads = [int]$process.threads; cpuPercent = if ($null -eq $process.cpuPercent) { $null } else { [double]$process.cpuPercent } })
            }
        }
    }
    $deltas = foreach ($group in @($rows | Group-Object id)) {
        $series = @($group.Group | Sort-Object capturedAt)
        if ($series.Count -lt 2) { continue }
        $first = $series[0]; $last = $series[$series.Count - 1]; $increasingIntervals = 0
        for ($index = 1; $index -lt $series.Count; $index++) {
            if ($series[$index].privateBytes -gt $series[$index - 1].privateBytes -or $series[$index].handles -gt $series[$index - 1].handles -or $series[$index].threads -gt $series[$index - 1].threads) { $increasingIntervals++ }
        }
        [ordered]@{
            pid = [int]$last.id; process = $last.name; samples = $series.Count
            first = [ordered]@{ privateBytes = $first.privateBytes; workingSetBytes = $first.workingSetBytes; handles = $first.handles; threads = $first.threads }
            last = [ordered]@{ privateBytes = $last.privateBytes; workingSetBytes = $last.workingSetBytes; handles = $last.handles; threads = $last.threads }
            delta = [ordered]@{ privateBytes = $last.privateBytes - $first.privateBytes; workingSetBytes = $last.workingSetBytes - $first.workingSetBytes; handles = $last.handles - $first.handles; threads = $last.threads - $first.threads; cpuPercent = if ($null -eq $last.cpuPercent -or $null -eq $first.cpuPercent) { $null } else { $last.cpuPercent - $first.cpuPercent } }
            increasingIntervals = $increasingIntervals
            suspicious = $increasingIntervals -ge 3 -and (($last.privateBytes - $first.privateBytes) -ge 1MB -or ($last.handles - $first.handles) -ge 10 -or ($last.threads - $first.threads) -ge 2)
        }
    }
    return [ordered]@{ runId = $RunId; generatedAt = (Get-Date).ToUniversalTime().ToString("O"); method = "deltas inicial-final y crecimiento sostenido por proceso"; processes = @($deltas); suspects = @($deltas | Where-Object suspicious) }
}

function Copy-RunArtifacts([string]$RunDirectory, [datetime]$StartedAt, [string]$RunId, [string]$CapturePath, [switch]$RecorderSuppressed) {
    Copy-SessionLog $RunDirectory $RunId
    $telemetryPath = Join-Path $RunDirectory "live-telemetry.jsonl"
    $telemetry = Get-RunTelemetryIntegrity $RunId $telemetryPath -RecorderSuppressed:$RecorderSuppressed
    $analysisPath = Join-Path $RunDirectory "resource-analysis.json"
    Get-ResourceAnalysis $CapturePath $RunId | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $analysisPath -Encoding utf8
    return [ordered]@{ runId = $RunId; sessionIds = @($telemetry.sessionIds); telemetryIntegrity = $telemetry; log = if (Test-Path -LiteralPath (Join-Path $RunDirectory "tenchyshell.log")) { "tenchyshell.log" } else { $null }; telemetry = if (Test-Path -LiteralPath $telemetryPath) { "live-telemetry.jsonl" } else { $null }; analysis = "resource-analysis.json" }
}

function Copy-SessionLog([string]$RunDirectory, [string]$RunId) {
    if (-not (Test-Path -LiteralPath $logPath -PathType Leaf)) { return }
    $marker = "[sessionId=$RunId]"
    $lines = @(Get-Content -LiteralPath $logPath -ErrorAction SilentlyContinue | Where-Object { $_.IndexOf($marker, [StringComparison]::Ordinal) -ge 0 })
    if ($lines.Count -gt 0) { $lines | Set-Content -LiteralPath (Join-Path $RunDirectory "tenchyshell.log") -Encoding utf8 }
}

function Test-PositiveInteger($Value) {
    return ($Value -is [int] -or $Value -is [long]) -and $Value -gt 0 -and $Value -le [int]::MaxValue
}

function Test-SameInstant($First, $Second) {
    try {
        if ($null -eq $First -or $null -eq $Second) { return $false }
        return ([datetime]$First).ToUniversalTime().Ticks -eq ([datetime]$Second).ToUniversalTime().Ticks
    } catch { return $false }
}

function Test-FiniteNonnegativeNumber($Value) {
    if ($Value -isnot [int] -and $Value -isnot [long] -and $Value -isnot [double] -and
        $Value -isnot [decimal] -and $Value -isnot [single]) { return $false }
    $number = [double]$Value
    return -not [double]::IsNaN($number) -and -not [double]::IsInfinity($number) -and $number -ge 0
}

function Test-SampleAggregates($Sample, $Capture) {
    $observer = $Capture.observer
    if ($null -eq $observer -or $observer.excludedFromAggregates -isnot [bool] -or -not $observer.excludedFromAggregates -or
        -not (Test-PositiveInteger $observer.processId) -or
        -not (Test-FiniteNonnegativeNumber $observer.sessionId) -or
        -not (Test-FiniteNonnegativeNumber $Capture.processPolicy.sessionId) -or
        $observer.sessionId -ne $Capture.processPolicy.sessionId -or
        $null -eq $Sample.observer -or -not (Test-PositiveInteger $Sample.observer.processId) -or
        $Sample.observer.processId -ne $observer.processId -or
        -not (Test-FiniteNonnegativeNumber $Sample.observer.privateBytes) -or
        -not (Test-FiniteNonnegativeNumber $Sample.observer.workingSetBytes) -or
        -not (Test-FiniteNonnegativeNumber $Sample.observer.samplingDurationMilliseconds)) { return $false }
    $rows = @($Sample.processes)
    foreach ($row in $rows) {
        if ($null -eq $row -or -not (Test-PositiveInteger $row.id) -or $row.id -eq $observer.processId -or
            $row.role -notin @("Core", "Auxiliary", "Tool")) { return $false }
    }
    $definitions = [ordered]@{ Core = @("Core"); Auxiliary = @("Auxiliary")
        ShellSession = @("Core", "Auxiliary"); Tool = @("Tool"); Total = @("Core", "Auxiliary", "Tool") }
    $properties = @("cpuPercent", "privateBytes", "workingSetBytes", "handles", "threads", "readBytesPerSecond", "writeBytesPerSecond")
    foreach ($role in $definitions.Keys) {
        $actual = $Sample.totalsByRole.$role
        $members = @($rows | Where-Object { $_.role -in $definitions[$role] })
        if ($null -eq $actual -or -not (Test-FiniteNonnegativeNumber $actual.processCount) -or
            $actual.processCount -ne $members.Count) { return $false }
        foreach ($property in $properties) {
            if ($actual -is [Collections.IDictionary]) {
                if (-not $actual.Contains($property)) { return $false }
            } elseif ($null -eq $actual.PSObject.Properties[$property]) { return $false }
            $values = @($members | ForEach-Object { $_.$property } | Where-Object { $null -ne $_ })
            $expected = 0.0
            foreach ($value in $values) {
                if (-not (Test-FiniteNonnegativeNumber $value)) { return $false }
                $expected += [double]$value
            }
            $nullable = $property -in @("cpuPercent", "readBytesPerSecond", "writeBytesPerSecond")
            $observed = $actual.$property
            if ($values.Count -eq 0 -and $nullable) {
                if ($null -ne $observed) { return $false }
            } elseif (-not (Test-FiniteNonnegativeNumber $observed) -or [Math]::Abs([double]$observed - $expected) -gt 0.000001) {
                return $false
            }
        }
    }
    return $true
}

function Select-SingleCapturePath($Files) {
    $paths = @($Files)
    if ($paths.Count -ne 1) { throw "El recolector debía crear exactamente un JSON y creó $($paths.Count)." }
    return $paths[0].FullName
}

function Get-CaptureDecision($Capture, $Manifest, $Checkout, $Before, $After, $Lifecycle, $Artifacts, [string]$RunDirectory, [string]$ExpectedBatch, [switch]$Smoke) {
    $problems = [Collections.Generic.List[string]]::new()
    foreach ($problem in @($Lifecycle.errors)) { if ($problem) { $problems.Add([string]$problem) } }
    $unchanged = Test-LiveInventoryEqual $Before $After
    if (-not $unchanged) { $problems.Add("No se pudo confirmar la igualdad de los inventarios live.") }
    if (-not $Smoke -and -not (Test-ReleaseIdentity $Manifest $Checkout)) { $problems.Add("La identidad Release y el checkout limpio no coinciden.") }
    if ($null -eq $Capture) { $problems.Add("No hay una captura única legible.") }
    else {
        if ($Capture.official -isnot [bool] -or $Capture.official) { $problems.Add("El recolector debe entregar una captura no oficial.") }
        if ($Capture.schemaVersion -ne 3 -or $Capture.scenario -cne "TenchyShell" -or $Capture.phase -cne "Idle" -or
            [string]$Capture.batchId -cne $ExpectedBatch) { $problems.Add("La captura no corresponde al esquema, escenario, fase o lote.") }
        if (-not (Test-PositiveInteger $Capture.processPolicy.mainProcessId) -or
            -not (Test-PositiveInteger $Lifecycle.pid) -or $Capture.processPolicy.mainProcessId -ne $Lifecycle.pid -or
            -not (Test-SameInstant $Capture.processPolicy.mainProcessStartedAt $Lifecycle.startedAt)) {
            $problems.Add("La identidad del proceso principal no coincide.")
        }
        $expectedRuns = if ($Smoke) { 1 } else { 5 }
        $expectedSamples = if ($Smoke) { 7 } else { 30 }
        if ($Capture.valid -isnot [bool] -or -not $Capture.valid -or @($Capture.invalidReasons).Count -gt 0 -or
            $Capture.settings.repetitions -ne $expectedRuns -or $Capture.settings.samplesPerRepetition -ne $expectedSamples -or
            @($Capture.runs).Count -ne $expectedRuns) { $problems.Add("La captura o sus ajustes son inválidos.") }
        $index = 0
        foreach ($run in @($Capture.runs)) {
            $index++
            if ($run.repetition -ne $index -or $run.valid -isnot [bool] -or -not $run.valid -or
                @($run.invalidReasons).Count -gt 0 -or @($run.samples).Count -ne $expectedSamples) {
                $problems.Add("Repetición $index inválida o incompleta.")
            }
            foreach ($sample in @($run.samples)) {
                $core = @($sample.processes | Where-Object { $_.role -eq "Core" })
                $roles = @("Core", "Auxiliary", "ShellSession", "Tool", "Total")
                $missingRoles = @($roles | Where-Object { $null -eq $sample.totalsByRole.$_ })
                if (-not (Test-PositiveInteger $sample.mainProcessId) -or $sample.mainProcessId -ne $Lifecycle.pid -or
                    $sample.coreProcessCount -ne 1 -or $null -eq $sample.totalsByRole.Core -or
                    $sample.totalsByRole.Core.processCount -ne 1 -or $missingRoles.Count -ne 0 -or
                    $core.Count -ne 1 -or -not (Test-PositiveInteger $core[0].id) -or $core[0].id -ne $Lifecycle.pid -or
                    -not (Test-SameInstant $core[0].startTime $Lifecycle.startedAt) -or
                    -not (Test-SampleAggregates $sample $Capture) -or $null -eq $sample.capturedAt -or
                    $sample.contaminationDetected -isnot [bool] -or $sample.contaminationDetected) {
                    $problems.Add("La repetición $index contiene una muestra incompleta o contaminada.")
                    break
                }
            }
        }
        if (-not $Smoke -and ($Capture.environment.gitCommit -cne $Manifest.gitCommit -or
            $Capture.environment.gitDirty -isnot [bool] -or $Capture.environment.gitDirty)) { $problems.Add("La identidad del entorno no coincide.") }
    }
    if (-not $Lifecycle.ready -or -not $Lifecycle.exited -or $Lifecycle.exitCode -ne 0 -or
        -not $Lifecycle.surfaceAbsent -or -not $Lifecycle.idleClosed) { $problems.Add("El ciclo de vida o la limpieza no se completaron.") }
    if ($null -eq $Artifacts -or -not (Test-RunTelemetryUsable $Artifacts.telemetryIntegrity)) {
        $problems.Add("La exportación de telemetría no está completa.")
    } elseif (-not $Artifacts.telemetryIntegrity.applicable) {
        if ($Lifecycle.recorderSuppressed -isnot [bool] -or -not $Lifecycle.recorderSuppressed) {
            $problems.Add("La supresión del recorder no está confirmada.")
        }
    } else {
        try {
            $exportPath = Join-Path $RunDirectory "live-telemetry.jsonl"
            $count = 0
            foreach ($entry in (Read-SharedLines $exportPath)) {
                if (-not $entry.Complete -or [string]::IsNullOrWhiteSpace($entry.Text)) { throw "Registro vacío o truncado." }
                $record = $entry.Text | ConvertFrom-Json -ErrorAction Stop
                if ($record.sessionId -cne $Lifecycle.runId) { throw "RunId distinto." }
                $count++
            }
            if ($count -le 0 -or $count -ne $Artifacts.telemetryIntegrity.records -or
                @($Artifacts.telemetryIntegrity.sessionIds).Count -ne 1 -or
                $Artifacts.telemetryIntegrity.sessionIds[0] -cne $Lifecycle.runId) { throw "Exportación incompleta." }
        } catch { $problems.Add("La exportación de telemetría es ilegible o incompleta.") }
    }
    foreach ($name in @("tenchyshell.log", "resource-analysis.json")) {
        try {
            $path = Join-Path $RunDirectory $name
            $content = [IO.File]::ReadAllText($path)
            if ([string]::IsNullOrWhiteSpace($content)) { throw "Vacío" }
            if ($name -eq "resource-analysis.json" -and ($content | ConvertFrom-Json).runId -cne $Lifecycle.runId) { throw "RunId distinto" }
            if ($name -eq "tenchyshell.log" -and -not $content.Contains("[sessionId=$($Lifecycle.runId)]")) { throw "RunId distinto" }
        } catch { $problems.Add("Artefacto ausente o ilegible: $name") }
    }
    $completed = $problems.Count -eq 0
    return @{
        completed = $completed; official = ($completed -and -not $Smoke)
        orchestration = [ordered]@{ mode = "Automated"; version = 2; evidenceVersion = 1; releaseGitCommit = $Manifest.gitCommit
            shellLifecycleManaged = [bool]$Lifecycle.ready; idleToolManaged = [bool]$Lifecycle.idleClosed
            liveTelemetryUnchanged = $unchanged; completed = $completed; errors = @($problems) }
    }
}

function Publish-CaptureAtomically([string]$Path, $Capture) {
    $temporary = Join-Path (Split-Path -Parent $Path) (".capture-" + [guid]::NewGuid().ToString("N") + ".tmp")
    try {
        $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $bytes = [Text.UTF8Encoding]::new($false).GetBytes(($Capture | ConvertTo-Json -Depth 20))
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush($true)
        } finally { $stream.Dispose() }
        $null = [IO.File]::ReadAllText($temporary) | ConvertFrom-Json
        [IO.File]::Replace($temporary, $Path, [System.Management.Automation.Language.NullString]::Value)
    } finally {
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
}

function Complete-CapturePublication($Capture, [string]$CapturePath, $Manifest, $Checkout, $Before, $After,
    $Lifecycle, $Artifacts, [string]$RunDirectory, [string]$ExpectedBatch, [string]$Phase,
    [datetime]$StartedAt, [switch]$Smoke) {
    try {
        $decision = Get-CaptureDecision $Capture $Manifest $Checkout $Before $After $Lifecycle $Artifacts $RunDirectory $ExpectedBatch -Smoke:$Smoke
        if ($null -ne $Artifacts) {
            $Artifacts["liveInventory"] = @{ before = $Before; after = $After; unchanged = $decision.orchestration.liveTelemetryUnchanged }
            $Artifacts["cleanupAttempted"] = [bool]$Lifecycle.cleanupAttempted
            $Artifacts["cleanupCompleted"] = [bool]$Lifecycle.cleanupCompleted
            $Artifacts["cleanupError"] = $Lifecycle.cleanupError
            $Artifacts["remainingProcesses"] = @($Lifecycle.remainingProcesses)
            $Artifacts["officialUsable"] = $decision.official
        }
    } catch {
        $decision = @{ completed = $false; official = $false; orchestration = @{
            errors = @("No se pudo validar la captura: $($_.Exception.Message)") } }
    }
    $statusPath = Join-Path $RunDirectory "$Phase-run-status.json"
    $status = [ordered]@{ runId = $Lifecycle.runId; phase = $Phase; startedAt = $StartedAt.ToUniversalTime().ToString("O")
        completedAt = [datetime]::UtcNow.ToString("O"); shellSurfaceAbsentAtEnd = $Lifecycle.surfaceAbsent
        completed = $decision.completed; errors = @($decision.orchestration.errors)
        cleanupAttempted = [bool]$Lifecycle.cleanupAttempted; cleanupCompleted = [bool]$Lifecycle.cleanupCompleted
        cleanupError = $Lifecycle.cleanupError; remainingProcesses = @($Lifecycle.remainingProcesses)
        idleLaunchAttempted = $Lifecycle.idleLaunchAttempted; idleLaunchPid = $Lifecycle.idleLaunchPid
        manualRecoveryRequired = $true }
    $status | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $statusPath -Encoding utf8
    if ($null -ne $Capture -and -not [string]::IsNullOrWhiteSpace($CapturePath)) {
        try {
            $Capture | Add-Member -NotePropertyName official -NotePropertyValue ([bool]$decision.official) -Force
            if ($null -ne $Artifacts -and -not (Test-RunTelemetryUsable $Artifacts.telemetryIntegrity)) {
                $Capture | Add-Member -NotePropertyName valid -NotePropertyValue $false -Force
                $Capture | Add-Member -NotePropertyName invalidReasons -NotePropertyValue (@($Capture.invalidReasons) + "Exportación de telemetría incompleta.") -Force
            }
            $Capture | Add-Member -NotePropertyName orchestration -NotePropertyValue $decision.orchestration -Force
            if ($null -ne $Artifacts) { $Capture | Add-Member -NotePropertyName diagnostic -NotePropertyValue $Artifacts -Force }
            Publish-CaptureAtomically $CapturePath $Capture
        } catch {
            $status.completed = $false; $status.errors = @($status.errors) + "Falló la publicación atómica: $($_.Exception.Message)"
            $status | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $statusPath -Encoding utf8
            throw
        }
    }
    return $decision
}

function Invoke-DiagnosticCapture([string]$Phase, $Manifest, [string]$RunDirectory, [string]$RunId) {
    $settings = Get-CaptureSettings $Phase
    $shellExitAfterSeconds = [Math]::Min(3600, $StabilizationSeconds + (Get-CollectorDurationSeconds $settings) + 60)
    $shellProcess = $null; $idleInitialIds = @(); $idleWorkloadState = @{ ProcessIds = @(); attempted = $false; launchPid = 0; launchStartedAt = $null }; $idleStarted = $false; $cleanupAttempted = $false; $cleanupCompleted = $false; $cleanupError = $null; $cleanupRemaining = @(); $capturePath = $null; $beforeCapturePaths = @(); $artifacts = $null
    $errors = [Collections.Generic.List[string]]::new(); $startedAt = [datetime]::UtcNow
    $beforeLive = $null; $afterLive = $null; $data = $null
    $lifecycle = @{ runId = $RunId; pid = 0; startedAt = $null; ready = $false; exited = $false; recorderSuppressed = $false
        exitCode = $null; surfaceAbsent = $false; idleClosed = $false; errors = @() }
    $stdoutPath = Join-Path $RunDirectory "$Phase-stdout.log"; $stderrPath = Join-Path $RunDirectory "$Phase-stderr.log"
    $measureOutputDirectory = Join-Path $RunDirectory "capture"
    New-Item -ItemType Directory -Path $measureOutputDirectory -Force | Out-Null
    try {
        $tools = Get-ToolProcesses; $excludedProcessIds = @($tools.Id)
        if ($tools.Count -gt 0) {
            if ($SmokeTest) { Write-Warning "El smoke test excluirá procesos WezTerm/Yazi ya abiertos: $($tools.ProcessName -join ', ')." }
            else { throw "La captura oficial debe comenzar sin WezTerm/Yazi; encontrados: $($tools.ProcessName -join ', ')." }
        }
        $voluntary = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $benchmarkSessionId -and $voluntaryProcessNames -contains $_.ProcessName.ToLowerInvariant() })
        if ($voluntary.Count -gt 0) {
            $names = @($voluntary.ProcessName | Sort-Object -Unique) -join ', '
            if ($SmokeTest) { Write-Warning "El smoke test continuará con aplicaciones abiertas: $names." } else { throw "Cierra aplicaciones voluntarias antes de medir: $names." }
        }
        if (@(Get-TenchyShellProcesses).Count -gt 0) { throw "Ya existe una instancia de TenchyShell." }
        $checkoutBefore = Get-CheckoutIdentity $repoRoot
        if (-not $SmokeTest -and -not (Test-ReleaseIdentity $Manifest $checkoutBefore)) {
            throw "La publicación requiere un checkout limpio y un commit coincidente."
        }
        $beforeLive = Get-LiveInventory $liveBenchmarkDirectory
        & $shellExecutable --check $withoutExplorerConfiguration
        if ($LASTEXITCODE -ne 0) { throw "La publicación no superó --check." }
        $shellProcess = Start-Process -FilePath $shellExecutable -ArgumentList @("--automated-benchmark", "--without-explorer", "--session-id", $RunId, "--exit-after-seconds", $shellExitAfterSeconds, ('"' + $withoutExplorerConfiguration + '"')) -WindowStyle Hidden -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath -PassThru
        $lifecycle.recorderSuppressed = $true
        $lifecycle.pid = $shellProcess.Id
        $lifecycle.startedAt = $shellProcess.StartTime.ToUniversalTime().ToString("O")
        Wait-TenchyShellReady $shellProcess $stdoutPath $RunId 35
        $lifecycle.ready = $true
        if (-not (Test-DesktopShellSurfaceAbsent)) { throw "Se detectó una superficie de shell activa durante la captura." }
        if ($Phase -eq "Idle") {
            # Capturar todos los PIDs de la sesión antes de crear el workload evita
            # que una limpieza de emergencia toque procesos preexistentes, aunque
            # no sean WezTerm/Yazi (por ejemplo, OpenConsole.exe).
            $idleInitialIds = @(Get-SessionProcessIds)
            $idleStarted = $true
            [void](Start-IdleTools $idleInitialIds $idleWorkloadState)
        }
        if ($StabilizationSeconds -gt 0) { Write-Host "Estabilización automática: $StabilizationSeconds segundos. No interactúes con el equipo."; Start-Sleep -Seconds $StabilizationSeconds }
        $beforeCapturePaths = @(Get-ChildItem -LiteralPath $measureOutputDirectory -Recurse -Filter "*.json" -File | Select-Object -ExpandProperty FullName)
        $measureArguments = @{
            Scenario = "TenchyShell"; Phase = $Phase; MainProcessId = [int]$shellProcess.Id; ExcludedProcessIds = $excludedProcessIds
            Repetitions = $settings.Repetitions; SamplesPerRepetition = $settings.SamplesPerRepetition; IntervalMilliseconds = $settings.IntervalMilliseconds
            WarmupSeconds = $settings.WarmupSeconds; InterRepetitionSeconds = $settings.InterRepetitionSeconds; WorkflowLaunchSecond = $settings.WorkflowLaunchSecond
            WorkflowCloseSecond = $settings.WorkflowCloseSecond; WorkflowVerifyClosedSecond = $settings.WorkflowVerifyClosedSecond; StressActionSeconds = $settings.StressActionSeconds
            OutputDirectory = $measureOutputDirectory
        }
        if (-not [string]::IsNullOrWhiteSpace($BatchId)) { $measureArguments.BatchId = $BatchId }
        if ($SmokeTest) { $measureArguments.SmokeTest = $true; $measureArguments.AllowExistingToolsForSmoke = $true; if ($Phase -eq "TenchyShellStress") { $measureArguments.ManualStressActions = $true } }
        try { & $measureScript @measureArguments } catch { $errors.Add($_.Exception.Message) }
        $captureFiles = @(Get-ChildItem -LiteralPath $measureOutputDirectory -Recurse -Filter "*.json" -File | Where-Object { $_.FullName -notin $beforeCapturePaths })
        $capturePath = Select-SingleCapturePath $captureFiles
    } catch { $errors.Add($_.Exception.Message) }
    finally {
        if ($idleStarted -and -not $cleanupAttempted) {
            $cleanupAttempted = $true
            try {
                Close-OwnedToolsNormally $idleInitialIds $idleWorkloadState
                $cleanupCompleted = $true
            } catch {
                $cleanupError = $_.Exception.Message
                try { $cleanupRemaining = @(Get-RemainingProcessDetails $idleWorkloadState.ProcessIds) }
                catch { $errors.Add("No se pudieron verificar los procesos restantes: $($_.Exception.Message)") }
                $errors.Add("Limpieza incompleta del workload Idle: $cleanupError")
            }
        }
        if ($null -ne $shellProcess) {
            try {
                $lifecycle.exited = $shellProcess.WaitForExit([Math]::Min(120000, ($shellExitAfterSeconds + 15) * 1000))
                if ($lifecycle.exited) { $lifecycle.exitCode = $shellProcess.ExitCode }
                else { $errors.Add("Timeout: TenchyShell no terminó; no se forzó ningún proceso.") }
            } catch { $errors.Add($_.Exception.Message) }
            finally { $shellProcess.Dispose() }
        }
        try { $lifecycle.surfaceAbsent = Test-DesktopShellSurfaceAbsent } catch { $errors.Add($_.Exception.Message) }
        $lifecycle.idleClosed = $cleanupAttempted -and $cleanupCompleted -and $cleanupRemaining.Count -eq 0
        if ($null -ne $capturePath) {
            try {
                $artifacts = Copy-RunArtifacts $RunDirectory $startedAt $RunId $capturePath -RecorderSuppressed
                $data = Get-Content -LiteralPath $capturePath -Raw | ConvertFrom-Json
            } catch { $errors.Add($_.Exception.Message) }
        }
        if ($null -ne $beforeLive) { $afterLive = Get-LiveInventory $liveBenchmarkDirectory }
    }
    $lifecycle.errors = @($errors)
    $lifecycle.cleanupAttempted = $cleanupAttempted
    $lifecycle.cleanupCompleted = $cleanupCompleted
    $lifecycle.cleanupError = $cleanupError
    $lifecycle.remainingProcesses = @($cleanupRemaining)
    $lifecycle.idleLaunchAttempted = $idleWorkloadState.attempted
    $lifecycle.idleLaunchPid = $idleWorkloadState.launchPid
    $checkout = Get-CheckoutIdentity $repoRoot
    $decision = Complete-CapturePublication $data $capturePath $Manifest $checkout $beforeLive $afterLive $lifecycle $artifacts $RunDirectory $BatchId $Phase $startedAt -Smoke:$SmokeTest
    if (-not $decision.completed) { throw "Captura diagnóstica incompleta: $($decision.orchestration.errors -join ' | ')" }
    Write-Host "Captura completada: TenchyShell / $Phase. Resultados: $RunDirectory"
}

if ($PlanOnly) {
    if ($SmokeTest) { $matrix | Select-Object Scenario, Phase } else { [pscustomobject]@{ Scenario = "TenchyShell"; Phase = "Idle" } }
    exit 0
}
if (-not [string]::IsNullOrWhiteSpace($RequiredUser) -and $env:USERNAME -ne $RequiredUser) { throw "Este benchmark está reservado al usuario '$RequiredUser'; sesión actual: '$env:USERNAME'." }
$manifest = Read-ReleaseManifest
$runId = "$(Get-Date -Format yyyyMMdd-HHmmss)-$([Guid]::NewGuid().ToString('N'))"
$idleWorkloadClass = "TenchyShellBenchmarkIdle-$runId"
$runDirectory = Join-Path $benchmarkRoot $runId
New-Item -ItemType Directory -Path $runDirectory -Force | Out-Null
[ordered]@{ runId = $runId; batchId = $BatchId; warning = "La recuperación posterior es manual; este benchmark no inicia ni restaura la superficie de shell del sistema."; startedAt = (Get-Date).ToUniversalTime().ToString("O"); manifestCommit = [string]$manifest.gitCommit } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runDirectory "run.json") -Encoding utf8
Write-Warning "Este benchmark dejará la sesión sin Explorer y no lo restaurará. Ejecuta únicamente en una VM o usuario secundario; la recuperación posterior es manual."
if ($SmokeTest) { foreach ($capture in $matrix) { Invoke-DiagnosticCapture $capture.Phase $manifest $runDirectory $runId } } else { Invoke-DiagnosticCapture "Idle" $manifest $runDirectory $runId }
Write-Warning "La sesión termina sin recuperación automática. Si necesitas recuperar Windows, usa manualmente el hotkey configurado o tu procedimiento de VM/usuario secundario."
Write-Host "Benchmark diagnóstico completo. Resultados: $runDirectory"
