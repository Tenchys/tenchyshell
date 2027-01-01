[CmdletBinding()]
param(
    [string]$LiveDirectory = (Join-Path $env:LOCALAPPDATA "TenchyShell\benchmarks\live"),

    [string]$LogDirectory = (Join-Path $env:LOCALAPPDATA "TenchyShell\logs"),

    [string]$SessionId,

    [switch]$IncludeErrorMessages
)

$ErrorActionPreference = "Stop"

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

function Read-LogEntries([string]$Path) {
    # Las excepciones ocupan varias líneas y el identificador aparece al final.
    $header = '^(?<timestamp>\d{4}-\d{2}-\d{2}T[^\s]+) \[(?<level>[A-Z]+)\] (?<message>.*)$'
    $current = $null
    $message = [Text.StringBuilder]::new()
    $partial = $false
    Read-SharedLines $Path | ForEach-Object {
        if (-not $_.Complete) { $partial = $true; return }
        $match = [regex]::Match($_.Text, $header)
        if ($match.Success) {
            if ($null -ne $current) {
                [pscustomobject]@{ Timestamp = $current.Timestamp; Level = $current.Level; Message = $message.ToString() }
            }
            $current = [pscustomobject]@{ Timestamp = $match.Groups["timestamp"].Value; Level = $match.Groups["level"].Value }
            [void]$message.Clear()
            [void]$message.Append($match.Groups["message"].Value)
        } elseif ($null -ne $current) {
            [void]$message.AppendLine()
            [void]$message.Append($_.Text)
        }
    }
    if ($null -ne $current -and -not $partial) {
        [pscustomobject]@{ Timestamp = $current.Timestamp; Level = $current.Level; Message = $message.ToString() }
    }
}

function ConvertTo-Timestamp($Value) {
    if ($null -eq $Value) { return $null }
    try { return [DateTimeOffset]::Parse([string]$Value, [Globalization.CultureInfo]::InvariantCulture) }
    catch { return $null }
}

function Get-Percentile([double[]]$Values, [double]$Percentile) {
    if ($Values.Count -eq 0) { return $null }
    $ordered = @($Values | Sort-Object)
    if ($ordered.Count -eq 1) { return [double]$ordered[0] }
    $position = ($ordered.Count - 1) * $Percentile
    $lower = [Math]::Floor($position)
    $upper = [Math]::Ceiling($position)
    if ($lower -eq $upper) { return [double]$ordered[$lower] }
    return [double]($ordered[$lower] + (($ordered[$upper] - $ordered[$lower]) * ($position - $lower)))
}

function Format-Number($Value, [int]$Digits = 2) {
    if ($null -eq $Value) { return "N/D" }
    return ([Math]::Round([double]$Value, $Digits)).ToString("0." + ("#" * $Digits), [Globalization.CultureInfo]::InvariantCulture).TrimEnd('.')
}

function Format-Delta($Value, [string]$Unit = "") {
    if ($null -eq $Value) { return "N/D" }
    $number = Format-Number $Value
    if ([double]$Value -gt 0) { $number = "+$number" }
    return "$number$Unit"
}

function Get-SafeMetric($Details, [string]$Name) {
    if ($null -eq $Details) { return $null }
    $property = $Details.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) { return $null }
    try {
        $number = [double]$property.Value
        if ([double]::IsNaN($number) -or [double]::IsInfinity($number)) { return $null }
        return [Math]::Max([double]0, $number)
    } catch {
        return $null
    }
}

function Add-Anomaly([Collections.Generic.List[object]]$Target, $Timestamp, [string]$Source, [string]$Category, [string]$Message = "") {
    $Target.Add([pscustomobject]@{
        Timestamp = $Timestamp
        Source = $Source
        Category = $Category
        Message = $Message
    })
}

if (-not (Test-Path -LiteralPath $LiveDirectory -PathType Container)) {
    throw "No existe el directorio de telemetría: $LiveDirectory"
}

$liveFiles = @(Get-ChildItem -LiteralPath $LiveDirectory -File -Filter "live-*.jsonl" | Sort-Object Name)
if ($liveFiles.Count -eq 0) { throw "No se encontraron archivos JSONL en '$LiveDirectory'." }

# Puede haber varios archivos por día y sesión, así que el orden por nombre no
# identifica el último evento ni garantiza archivos contiguos por sesión.
if ([string]::IsNullOrWhiteSpace($SessionId)) {
    $latestRecord = $null
    foreach ($file in @($liveFiles | Sort-Object Name -Descending)) {
        Read-SharedLines $file.FullName | ForEach-Object {
            $entry = $_
            if (-not $entry.Complete) { return }
            $line = $entry.Text
            if ([string]::IsNullOrWhiteSpace($line)) { return }
            try { $record = $line | ConvertFrom-Json }
            catch { return }
            $timestamp = ConvertTo-Timestamp $record.timestamp
            if ($null -eq $timestamp -or [string]::IsNullOrWhiteSpace([string]$record.sessionId)) { return }
            if ($null -eq $latestRecord -or $timestamp -gt $latestRecord.Timestamp) {
                $latestRecord = [pscustomobject]@{ Timestamp = $timestamp; SessionId = [string]$record.sessionId }
            }
        }
    }
    if ($null -eq $latestRecord) { throw "No se encontraron sesiones válidas en '$LiveDirectory'." }
    $SessionId = $latestRecord.SessionId

    $filesToRead = [Collections.Generic.List[IO.FileInfo]]::new()
    foreach ($file in @($liveFiles | Sort-Object Name -Descending)) {
        $containsSession = $false
        Read-SharedLines $file.FullName | ForEach-Object {
            $entry = $_
            if (-not $entry.Complete -or $containsSession) { return }
            $line = $entry.Text
            if ([string]::IsNullOrWhiteSpace($line)) { return }
            try { $record = $line | ConvertFrom-Json }
            catch { return }
            if ([string]$record.sessionId -ceq $SessionId) { $containsSession = $true }
        }
        if ($containsSession) {
            $filesToRead.Add($file)
        }
    }
} else {
    $filesToRead = [Collections.Generic.List[IO.FileInfo]]::new()
    foreach ($file in $liveFiles) { $filesToRead.Add($file) }
}

$invalidJsonLines = 0
$pendingLines = 0
$samples = [Collections.Generic.List[object]]::new()
$eventCounts = @{}
$enumerationDurations = [Collections.Generic.List[double]]::new()
$anomalies = [Collections.Generic.List[object]]::new()
$fileLoggerMetrics = $null
$sessionFirst = $null
$sessionLast = $null

# Conservar sólo las muestras de la sesión y agregados de eventos.
foreach ($file in $filesToRead) {
    Read-SharedLines $file.FullName | ForEach-Object {
        $entry = $_
        if (-not $entry.Complete) { $pendingLines++; return }
        $line = $entry.Text
        if ([string]::IsNullOrWhiteSpace($line)) { return }
        try { $record = $line | ConvertFrom-Json }
        catch { $invalidJsonLines++; return }
        $timestamp = ConvertTo-Timestamp $record.timestamp
        $recordSessionId = [string]$record.sessionId
        if ($null -eq $timestamp -or [string]::IsNullOrWhiteSpace($recordSessionId)) { $invalidJsonLines++; return }
        if ($recordSessionId -cne $SessionId) { return }
        if ($null -eq $sessionFirst -or $timestamp -lt $sessionFirst) { $sessionFirst = $timestamp }
        if ($null -eq $sessionLast -or $timestamp -gt $sessionLast) { $sessionLast = $timestamp }
        if ([string]$record.type -eq "sample" -and $null -ne $record.process) {
            $samples.Add([pscustomobject]@{
                Timestamp = $timestamp
                PrivateBytes = [double]$record.process.privateBytes
                WorkingSetBytes = [double]$record.process.workingSetBytes
                Handles = [double]$record.process.handles
                Threads = [double]$record.process.threads
                TotalProcessorTimeMs = [double]$record.process.totalProcessorTimeMs
            })
            return
        }

        if ([string]$record.type -ne "event") { return }
        $name = [string]$record.name
        if ([string]::IsNullOrWhiteSpace($name)) { $name = "(sin nombre)" }
        if ($eventCounts.ContainsKey($name)) { $eventCounts[$name]++ } else { $eventCounts[$name] = 1 }

        if ($name -eq "workspace_window_enumeration" -and $null -ne $record.details.durationMs) {
            $enumerationDurations.Add([double]$record.details.durationMs)
        }

        if ($name -eq "file_logger_metrics") {
            # El evento es un agregado de sesión. Si una fuente lo publica más
            # de una vez, el último registro representa el estado más reciente.
            if ($null -eq $fileLoggerMetrics -or $timestamp -ge $fileLoggerMetrics.Timestamp) {
                $fileLoggerMetrics = [pscustomobject]@{
                    Timestamp = $timestamp
                    LogCalls = Get-SafeMetric $record.details "logCalls"
                    WriteFailures = Get-SafeMetric $record.details "writeFailures"
                    MaintenanceCalls = Get-SafeMetric $record.details "maintenanceCalls"
                    ArchiveScans = Get-SafeMetric $record.details "archiveScans"
                    ArchiveFilesSeen = Get-SafeMetric $record.details "archiveFilesSeen"
                    ArchiveFilesDeleted = Get-SafeMetric $record.details "archiveFilesDeleted"
                    RotationsByDay = Get-SafeMetric $record.details "rotationsByDay"
                    RotationsBySize = Get-SafeMetric $record.details "rotationsBySize"
                    ContentionCount = Get-SafeMetric $record.details "contentionCount"
                    ContentionWaitMilliseconds = Get-SafeMetric $record.details "contentionWaitMilliseconds"
                    WriteDurationP95Milliseconds = Get-SafeMetric $record.details "writeDurationP95Milliseconds"
                    MaintenanceDurationP95Milliseconds = Get-SafeMetric $record.details "maintenanceDurationP95Milliseconds"
                    BytesWritten = Get-SafeMetric $record.details "bytesWritten"
                    ArchiveCountAtEnd = Get-SafeMetric $record.details "archiveCountAtEnd"
                }
            }
        }

        $isAnomaly = $name -in @("fatal_error", "explorer_recovery_blocked", "explorer_recovery_failed", "window_focus_attach_failed")
        if ($name -eq "window_focus_result" -and $null -ne $record.details.focused -and -not [bool]$record.details.focused) { $isAnomaly = $true }
        if ($name -eq "window_switcher_confirmation") {
            $failure = [string]$record.details.failure
            if ((-not [string]::IsNullOrWhiteSpace($failure) -and $failure -ne "None") -or ($null -ne $record.details.focused -and -not [bool]$record.details.focused)) {
                $isAnomaly = $true
            }
        }
        if ($isAnomaly) { Add-Anomaly $anomalies $timestamp "telemetría" $name }
    }
}

if ($null -eq $sessionFirst) { throw "No se encontró la sesión '$SessionId' en '$LiveDirectory'." }
$sessionBounds = [pscustomobject]@{ First = $sessionFirst; Last = $sessionLast }

$samples = @($samples | Sort-Object Timestamp)
$sampleIntervals = [Collections.Generic.List[double]]::new()
for ($index = 1; $index -lt $samples.Count; $index++) {
    $sampleIntervals.Add(($samples[$index].Timestamp - $samples[$index - 1].Timestamp).TotalSeconds)
}

$logErrorCount = 0
$unattributedLogCount = 0
if (Test-Path -LiteralPath $LogDirectory -PathType Container) {
    foreach ($logFile in @(Get-ChildItem -LiteralPath $LogDirectory -File -Filter "*.log")) {
        Read-LogEntries $logFile.FullName | ForEach-Object {
            $entry = $_
            if ($entry.Level -notin @("WARN", "ERROR", "FATAL", "CRITICAL")) { return }
            $timestamp = ConvertTo-Timestamp $entry.Timestamp
            if ($null -eq $timestamp -or $timestamp -lt $sessionBounds.First -or $timestamp -gt $sessionBounds.Last) { return }
            $rawMessage = $entry.Message
            $sessionMatch = [regex]::Match($rawMessage, '\s\[sessionId=(?<id>[^\]]+)\]$')
            if (-not $sessionMatch.Success) { $unattributedLogCount++; return }
            if ($sessionMatch.Groups["id"].Value -cne $SessionId) { return }
            $logErrorCount++
            $message = if ($IncludeErrorMessages) { $rawMessage.Substring(0, $sessionMatch.Index).Trim() } else { "" }
            Add-Anomaly $anomalies $timestamp "log" $entry.Level $message
        }
    }
}

Write-Output "TenchyShell — resumen de telemetría local"
Write-Output "Sesión: $SessionId"
Write-Output "Periodo: $($sessionBounds.First.ToString('O')) → $($sessionBounds.Last.ToString('O')) ($([Math]::Round(($sessionBounds.Last - $sessionBounds.First).TotalMinutes, 1)) min)"
Write-Output "JSONL: $($filesToRead.Count) archivo(s); líneas inválidas ignoradas: $invalidJsonLines; pendientes: $pendingLines"
Write-Output ""
Write-Output "Recursos"

if ($samples.Count -eq 0) {
    Write-Output "Sin muestras de proceso en esta sesión."
} else {
    $first = $samples[0]
    $last = $samples[-1]
    $elapsedMs = ($last.Timestamp - $first.Timestamp).TotalMilliseconds
    $cpuDeltaMs = $last.TotalProcessorTimeMs - $first.TotalProcessorTimeMs
    $cpuPercent = if ($elapsedMs -gt 0) { ($cpuDeltaMs / $elapsedMs) * 100.0 } else { $null }
    Write-Output "Muestras: $($samples.Count); primera: $($first.Timestamp.ToString('O')); última: $($last.Timestamp.ToString('O'))"
    Write-Output ("Memoria privada (MiB): {0} → {1} ({2})" -f (Format-Number ($first.PrivateBytes / 1MB)), (Format-Number ($last.PrivateBytes / 1MB)), (Format-Delta (($last.PrivateBytes - $first.PrivateBytes) / 1MB) " MiB"))
    Write-Output ("Working set (MiB): {0} → {1} ({2})" -f (Format-Number ($first.WorkingSetBytes / 1MB)), (Format-Number ($last.WorkingSetBytes / 1MB)), (Format-Delta (($last.WorkingSetBytes - $first.WorkingSetBytes) / 1MB) " MiB"))
    Write-Output ("Handles: {0} → {1} ({2})" -f (Format-Number $first.Handles 0), (Format-Number $last.Handles 0), (Format-Delta ($last.Handles - $first.Handles)))
    Write-Output ("Hilos: {0} → {1} ({2})" -f (Format-Number $first.Threads 0), (Format-Number $last.Threads 0), (Format-Delta ($last.Threads - $first.Threads)))
    Write-Output ("CPU acumulada: {0} ms ({1}); CPU promedio: {2}%" -f (Format-Number $cpuDeltaMs), (Format-Delta $cpuDeltaMs " ms"), (Format-Number $cpuPercent))
    if ($sampleIntervals.Count -gt 0) {
        $gapsOverMinute = @($sampleIntervals | Where-Object { $_ -gt 60 }).Count
        Write-Output ("Cadencia: mediana {0} s; máximo {1} s; huecos >60 s: {2}" -f (Format-Number (Get-Percentile $sampleIntervals.ToArray() 0.5)), (Format-Number (($sampleIntervals | Measure-Object -Maximum).Maximum)), $gapsOverMinute)
    }
}

Write-Output ""
Write-Output "Actividad agregada"
if ($eventCounts.Count -eq 0) {
    Write-Output "Sin eventos en esta sesión."
} else {
    foreach ($event in @($eventCounts.GetEnumerator() | Sort-Object -Property @{ Expression = { $_.Value }; Descending = $true }, @{ Expression = { $_.Key }; Descending = $false })) {
        Write-Output ("{0}: {1}" -f $event.Key, $event.Value)
    }
}
if ($enumerationDurations.Count -gt 0) {
    $durations = $enumerationDurations.ToArray()
    Write-Output ("Enumeración de ventanas (ms): muestras {0}; mediana {1}; P95 {2}; máximo {3}" -f $durations.Count, (Format-Number (Get-Percentile $durations 0.5)), (Format-Number (Get-Percentile $durations 0.95)), (Format-Number (($durations | Measure-Object -Maximum).Maximum)))
}

Write-Output ""
Write-Output "Logger de archivos"
if ($null -eq $fileLoggerMetrics) {
    Write-Output "Sin métricas file_logger_metrics en esta sesión."
} else {
    $maintenancePerLogCall = if ($fileLoggerMetrics.LogCalls -gt 0 -and $null -ne $fileLoggerMetrics.MaintenanceCalls) {
        $fileLoggerMetrics.MaintenanceCalls / $fileLoggerMetrics.LogCalls
    } else { $null }
    Write-Output ("Llamadas de log: {0}; fallos de escritura: {1}; bytes escritos: {2}" -f (Format-Number $fileLoggerMetrics.LogCalls 0), (Format-Number $fileLoggerMetrics.WriteFailures 0), (Format-Number $fileLoggerMetrics.BytesWritten 0))
    Write-Output ("Mantenimientos: {0}; por llamada: {1}; enumeraciones de archivados: {2}" -f (Format-Number $fileLoggerMetrics.MaintenanceCalls 0), (Format-Number $maintenancePerLogCall 4), (Format-Number $fileLoggerMetrics.ArchiveScans 0))
    Write-Output ("Archivos archivados vistos: {0}; eliminados: {1}; al final: {2}" -f (Format-Number $fileLoggerMetrics.ArchiveFilesSeen 0), (Format-Number $fileLoggerMetrics.ArchiveFilesDeleted 0), (Format-Number $fileLoggerMetrics.ArchiveCountAtEnd 0))
    Write-Output ("Rotaciones por día: {0}; por tamaño: {1}" -f (Format-Number $fileLoggerMetrics.RotationsByDay 0), (Format-Number $fileLoggerMetrics.RotationsBySize 0))
    Write-Output ("Contención: {0}; espera acumulada: {1} ms" -f (Format-Number $fileLoggerMetrics.ContentionCount 0), (Format-Number $fileLoggerMetrics.ContentionWaitMilliseconds 2))
    Write-Output ("P95 escritura: {0} ms; P95 mantenimiento: {1} ms" -f (Format-Number $fileLoggerMetrics.WriteDurationP95Milliseconds 2), (Format-Number $fileLoggerMetrics.MaintenanceDurationP95Milliseconds 2))
}

Write-Output ""
Write-Output "Anomalías"
Write-Output "Errores WARN/ERROR/FATAL/CRITICAL en logs: $logErrorCount"
Write-Output "Incidencias de log sin atribución: $unattributedLogCount"
if ($anomalies.Count -eq 0) {
    Write-Output "No se detectaron anomalías de telemetría ni errores de logs en el periodo."
} else {
    foreach ($anomaly in @($anomalies | Sort-Object Timestamp -Descending | Select-Object -First 10)) {
        $suffix = if ($IncludeErrorMessages -and -not [string]::IsNullOrWhiteSpace($anomaly.Message)) { ": $($anomaly.Message)" } else { "" }
        Write-Output ("{0} [{1}] {2}{3}" -f $anomaly.Timestamp.ToString('O'), $anomaly.Source, $anomaly.Category, $suffix)
    }
    if ($anomalies.Count -gt 10) { Write-Output "Se muestran 10 de $($anomalies.Count) anomalías." }
}
