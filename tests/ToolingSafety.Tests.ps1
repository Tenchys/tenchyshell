Describe "Benchmark process identity and readiness" {
    BeforeAll {
        $measurePath = Join-Path $PSScriptRoot "..\scripts\measure-performance.ps1"
        $orchestratorPath = Join-Path $PSScriptRoot "..\scripts\invoke-performance-benchmark.ps1"
        $script:wezTermNames = @("wezterm", "wezterm-gui")

        # Import only the pure functions, not either executable collector.
        foreach ($definition in @(
            @{ Path = $measurePath; Name = "Get-NormalizedProcessName" },
            @{ Path = $measurePath; Name = "Test-WorkflowIdentity" },
            @{ Path = $orchestratorPath; Name = "Test-BenchmarkReadyMarker" },
            @{ Path = $orchestratorPath; Name = "Read-SharedLines" },
            @{ Path = $orchestratorPath; Name = "Get-SessionTelemetry" },
            @{ Path = $orchestratorPath; Name = "Get-RunTelemetryIntegrity" },
            @{ Path = $orchestratorPath; Name = "Test-RunTelemetryUsable" }
        )) {
            $tokens = $null; $errors = $null
            $ast = [Management.Automation.Language.Parser]::ParseFile($definition.Path, [ref]$tokens, [ref]$errors)
            if ($errors.Count -ne 0) { throw ($errors -join "; ") }
            $function = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $definition.Name
            }, $true)
            . ([scriptblock]::Create($function.Extent.Text))
        }
    }

    BeforeEach {
        $startedAt = [datetime]::new(2026, 12, 23, 10, 0, 0, [DateTimeKind]::Utc)
        $candidate = [pscustomobject]@{
            ProcessId = 127
            SessionId = 4
            Name = "wezterm-gui.exe"
            CreationDate = $startedAt
            CommandLine = '"wezterm-gui.exe" start --class "TenchyShellBenchmark-unique" -- yazi.exe'
        }
    }

    It "recognizes only the original process with its exact workflow token" {
        Test-WorkflowIdentity $candidate 127 4 $startedAt "TenchyShellBenchmark-unique" | Should -BeTrue
        Test-WorkflowIdentity $candidate 126 4 $startedAt "TenchyShellBenchmark-unique" | Should -BeFalse
        Test-WorkflowIdentity $candidate 127 3 $startedAt "TenchyShellBenchmark-unique" | Should -BeFalse
        Test-WorkflowIdentity $candidate 127 4 ($startedAt.AddSeconds(-1)) "TenchyShellBenchmark-unique" | Should -BeFalse
        Test-WorkflowIdentity $candidate 127 4 $startedAt "TenchyShellBenchmark" | Should -BeFalse
        $candidate.CommandLine = "wezterm-gui start -- yazi.exe"
        Test-WorkflowIdentity $candidate 127 4 $startedAt "TenchyShellBenchmark-unique" | Should -BeFalse
    }

    It "requires the complete readiness marker of the requested run" {
        $stdoutPath = Join-Path $TestDrive "stdout.log"
        Set-Content -LiteralPath $stdoutPath -Value @(
            "TenchyShell iniciado. Presiona Ctrl+C para salir durante el desarrollo."
            "TenchyShell benchmark ready [sessionId=other]"
        )
        Test-BenchmarkReadyMarker $stdoutPath "actual" | Should -BeFalse
        Add-Content -LiteralPath $stdoutPath -Value "TenchyShell benchmark ready [sessionId=actual]"
        Test-BenchmarkReadyMarker $stdoutPath "actual" | Should -BeTrue
    }

    It "exports only the requested run across telemetry files" {
        $liveBenchmarkDirectory = Join-Path $TestDrive "live"
        New-Item -ItemType Directory -Path $liveBenchmarkDirectory | Out-Null
        Set-Content -LiteralPath (Join-Path $liveBenchmarkDirectory "live-a.jsonl") -Value @(
            '{"sessionId":"actual","name":"sample_a"}'
            '{"sessionId":"other","name":"secret"}'
        )
        Set-Content -LiteralPath (Join-Path $liveBenchmarkDirectory "live-b.jsonl") -Value @(
            '{"sessionId":"actual","name":"sample_b"}'
        )
        $destination = Join-Path $TestDrive "export.jsonl"
        $integrity = Get-SessionTelemetry "actual" $destination
        ($integrity.sessionIds -is [array]) | Should -BeTrue
        @($integrity.sessionIds).Count | Should -Be 1
        $integrity.sessionIds[0] | Should -Be "actual"
        $integrity.complete | Should -BeTrue
        $integrity.records | Should -Be 2
        $exported = @(Get-Content -LiteralPath $destination | ForEach-Object { $_ | ConvertFrom-Json })
        $exported.Count | Should -Be 2
        @($exported | Where-Object { $_.sessionId -ne "actual" }).Count | Should -Be 0
        @($exported.name) | Should -Contain "sample_a"
        @($exported.name) | Should -Contain "sample_b"
    }

    It "distinguishes suppressed telemetry from an expected incomplete export" {
        $liveBenchmarkDirectory = Join-Path $TestDrive "missing-live"
        $destination = Join-Path $TestDrive "unused.jsonl"
        $suppressed = Get-RunTelemetryIntegrity "actual" $destination -RecorderSuppressed
        $suppressed.applicable | Should -BeFalse
        $suppressed.status | Should -Be "not_applicable"
        Test-RunTelemetryUsable $suppressed | Should -BeTrue
        Test-Path -LiteralPath $destination | Should -BeFalse

        $expected = Get-RunTelemetryIntegrity "actual" $destination
        $expected.applicable | Should -BeTrue
        $expected.status | Should -Be "incomplete"
        ($expected.sessionIds -is [array]) | Should -BeTrue
        $expected.sessionIds.Count | Should -Be 0
        Test-RunTelemetryUsable $expected | Should -BeFalse
        Test-RunTelemetryUsable @{ applicable = $false; status = "not_applicable"; reason = "unknown" } | Should -BeFalse
    }

    It "exports complete records while reporting truncated and invalid source lines" {
        $liveBenchmarkDirectory = Join-Path $TestDrive "live-incomplete"
        New-Item -ItemType Directory -Path $liveBenchmarkDirectory | Out-Null
        $path = Join-Path $liveBenchmarkDirectory "live-20260905.jsonl"
        $writer = [IO.File]::Open($path, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
        try {
            $bytes = [Text.Encoding]::UTF8.GetBytes("{`"sessionId`":`"actual`",`"name`":`"a`"}`ninvalid`n{`"sessionId`":")
            $writer.Write($bytes, 0, $bytes.Length)
            $writer.Flush()
            $destination = Join-Path $TestDrive "partial.jsonl"
            $integrity = Get-SessionTelemetry "actual" $destination
            $integrity.records | Should -Be 1
            $integrity.invalidJsonLines | Should -Be 1
            $integrity.truncatedLines | Should -Be 1
            $integrity.sourceCoverageUncertain | Should -BeTrue
            $integrity.complete | Should -BeFalse
            $bytes = [Text.Encoding]::UTF8.GetBytes("`"actual`",`"name`":`"b`"}`n")
            $writer.Write($bytes, 0, $bytes.Length)
            $writer.Flush()
            $integrity = Get-SessionTelemetry "actual" $destination
            $integrity.records | Should -Be 2
            $integrity.truncatedLines | Should -Be 0
            @(Get-Content -LiteralPath $destination).Count | Should -Be 2
        }
        finally { $writer.Dispose() }
    }

    It "reports unreadable sources without discarding other records" {
        $liveBenchmarkDirectory = Join-Path $TestDrive "live-locked"
        New-Item -ItemType Directory -Path $liveBenchmarkDirectory | Out-Null
        $lockedPath = Join-Path $liveBenchmarkDirectory "live-locked.jsonl"
        [IO.File]::WriteAllText($lockedPath, '{"sessionId":"actual"}' + "`n")
        [IO.File]::WriteAllText((Join-Path $liveBenchmarkDirectory "live-other.jsonl"), '{"sessionId":"actual"}' + "`n")
        $lock = [IO.File]::Open($lockedPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        try {
            $integrity = Get-SessionTelemetry "actual" (Join-Path $TestDrive "locked-export.jsonl")
            $integrity.records | Should -Be 1
            $integrity.readErrors | Should -Be 1
            $integrity.complete | Should -BeFalse
        }
        finally { $lock.Dispose() }
    }
}

Describe "Benchmark inventory and promotion" {
    BeforeAll {
        $path = Join-Path $PSScriptRoot "..\scripts\invoke-performance-benchmark.ps1"
        $tokens = $null; $parseErrors = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$parseErrors)
        if ($parseErrors.Count) { throw ($parseErrors -join "; ") }
        foreach ($name in @("Get-LiveInventory", "Test-LiveInventoryEndpoint", "Test-LiveInventoryEqual", "Test-ReleaseIdentity", "Read-SharedLines",
            "Test-RunTelemetryUsable", "Test-PositiveInteger", "Test-SameInstant", "Select-SingleCapturePath",
            "Test-FiniteNonnegativeNumber", "Test-SampleAggregates", "Get-CaptureDecision", "Publish-CaptureAtomically", "Complete-CapturePublication",
            "Get-SessionProcessSnapshot", "Get-IdleWorkloadRoots", "Wait-Condition", "Start-IdleTools",
            "Close-OwnedToolsNormally", "Test-IdleWorkloadCommand")) {
            $definition = $ast.Find({ param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
            }, $true)
            if ($null -eq $definition) { throw "Missing function $name" }
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        function New-PromotionFixture {
            $directory = Join-Path $TestDrive ([guid]::NewGuid().ToString("N"))
            New-Item -ItemType Directory -Path $directory | Out-Null
            [IO.File]::WriteAllText((Join-Path $directory "tenchyshell.log"), "[sessionId=test] ready")
            [IO.File]::WriteAllText((Join-Path $directory "resource-analysis.json"), '{"runId":"test"}')
            $commit = "0123456789012345678901234567890123456789"
            $manifest = @{ schemaVersion = 1; product = "TenchyShell"; configuration = "Release"; runtime = "win-x64"; gitCommit = $commit; gitDirty = $false }
            $checkout = @{ commit = $commit; dirty = $false }
            $inventory = @{ method = "sha256_stream_v1"; scope = "live-*.jsonl_and_owner"; status = "absent"; fileCount = 0; bytes = 0; fingerprint = $null }
            $lifecycle = @{ runId = "test"; pid = 10; startedAt = "2026-01-01T00:00:00.0000000Z"; ready = $true; exited = $true; exitCode = 0; surfaceAbsent = $true; idleClosed = $true; recorderSuppressed = $true; errors = @() }
            $row = @{ id = 10; role = "Core"; startTime = $lifecycle.startedAt; cpuPercent = 1.0
                privateBytes = 10; workingSetBytes = 8; handles = 2; threads = 1; readBytesPerSecond = 2.0; writeBytesPerSecond = 3.0 }
            $totals = @{ processCount = 1; cpuPercent = 1.0; privateBytes = 10; workingSetBytes = 8
                handles = 2; threads = 1; readBytesPerSecond = 2.0; writeBytesPerSecond = 3.0 }
            $empty = @{ processCount = 0; cpuPercent = $null; privateBytes = 0; workingSetBytes = 0
                handles = 0; threads = 0; readBytesPerSecond = $null; writeBytesPerSecond = $null }
            $sample = @{ mainProcessId = 10; coreProcessCount = 1; capturedAt = "2026-01-01T00:00:00Z"
                contaminationDetected = $false; processes = @($row)
                observer = @{ processId = 99; privateBytes = 10; workingSetBytes = 10; samplingDurationMilliseconds = 1 }
                totalsByRole = @{ Core = $totals.Clone(); Auxiliary = $empty.Clone(); ShellSession = $totals.Clone()
                    Tool = $empty.Clone(); Total = $totals.Clone() } }
            $runs = @(foreach ($i in 1..5) { @{ repetition = $i; valid = $true; invalidReasons = @(); samples = @(foreach ($n in 1..30) { $sample }) } })
            $capture = @{ schemaVersion = 3; scenario = "TenchyShell"; phase = "Idle"; batchId = "batch"; official = $false
                valid = $true; invalidReasons = @(); settings = @{ repetitions = 5; samplesPerRepetition = 30 }
                processPolicy = @{ mainProcessId = 10; mainProcessStartedAt = $lifecycle.startedAt; sessionId = 1 }
                observer = @{ processId = 99; sessionId = 1; excludedFromAggregates = $true }
                environment = @{ gitCommit = $commit; gitDirty = $false }; runs = $runs }
            $artifacts = @{ telemetryIntegrity = @{ applicable = $false; status = "not_applicable"; reason = "automated_benchmark_recorder_suppressed" } }
            return @{ directory = $directory; capture = $capture; manifest = $manifest; checkout = $checkout
                before = $inventory; after = $inventory; lifecycle = $lifecycle; artifacts = $artifacts }
        }
        function Get-FixtureDecision($Fixture, [switch]$Smoke) {
            Get-CaptureDecision $Fixture.capture $Fixture.manifest $Fixture.checkout $Fixture.before $Fixture.after $Fixture.lifecycle $Fixture.artifacts $Fixture.directory "batch" -Smoke:$Smoke
        }
    }

    It "distinguishes absent, empty, equal and changed inventories without modifying files" {
        $directory = Join-Path $TestDrive "inventory"
        $absent = Get-LiveInventory $directory
        $absent.status | Should -Be "absent"
        (Test-Path $directory) | Should -BeFalse
        New-Item -ItemType Directory -Path $directory | Out-Null
        $empty = Get-LiveInventory $directory
        $empty.status | Should -Be "empty"
        Test-LiveInventoryEqual $absent $empty | Should -BeFalse
        $file = Join-Path $directory "live-a.jsonl"
        [IO.File]::WriteAllText($file, "abc")
        $date = [IO.File]::GetLastWriteTimeUtc($file)
        $first = Get-LiveInventory $directory
        Test-LiveInventoryEqual $first (Get-LiveInventory $directory) | Should -BeTrue
        [IO.File]::ReadAllText($file) | Should -Be "abc"
        [IO.File]::WriteAllText($file, "xyz")
        [IO.File]::SetLastWriteTimeUtc($file, $date)
        Test-LiveInventoryEqual $first (Get-LiveInventory $directory) | Should -BeFalse
        $changed = Get-LiveInventory $directory
        Remove-Item -LiteralPath $file
        Test-LiveInventoryEqual $changed (Get-LiveInventory $directory) | Should -BeFalse
    }

    It "fails closed for locked files and enumeration errors" {
        $directory = Join-Path $TestDrive "locked-inventory"
        New-Item -ItemType Directory -Path $directory | Out-Null
        $file = Join-Path $directory "live-a.jsonl.owner"
        [IO.File]::WriteAllText($file, "owner")
        $lock = [IO.File]::Open($file, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        try { (Get-LiveInventory $directory).status | Should -Be "indeterminate" }
        finally { $lock.Dispose() }
        Mock Get-ChildItem { throw "Enumeration failed" }
        $failed = Get-LiveInventory $directory
        $failed.status | Should -Be "indeterminate"
        Test-LiveInventoryEqual $failed $failed | Should -BeFalse
        [IO.File]::ReadAllText($file) | Should -Be "owner"
    }

    It "detects concurrent listing changes" {
        $directory = Join-Path $TestDrive "concurrent-inventory"
        New-Item -ItemType Directory -Path $directory | Out-Null
        [IO.File]::WriteAllText((Join-Path $directory "live-a.jsonl"), "abc")
        Mock Get-ChildItem {
            $items = @(Microsoft.PowerShell.Management\Get-ChildItem -LiteralPath $directory -Force -File)
            [IO.File]::WriteAllText((Join-Path $directory "live-b.jsonl"), "new")
            $items
        }
        (Get-LiveInventory $directory).status | Should -Be "indeterminate"
    }

    It "fails closed when process enumeration fails or no owned tree is known" {
        Mock Get-CimInstance { throw "CIM failed" }
        { Get-SessionProcessSnapshot } | Should -Throw
        Mock Get-IdleWorkloadRoots { @() }
        { Close-OwnedToolsNormally @() @{ ProcessIds = @() } } | Should -Throw
    }

    It "records the launch even when waiting for Yazi times out" {
        $idleWorkloadClass = "TenchyShellBenchmarkIdle-test"
        $state = @{ attempted = $false; launchPid = 0; launchStartedAt = $null }
        Mock Start-Process {
            $process = [pscustomobject]@{ Id = 123; StartTime = [datetime]::UtcNow }
            $process | Add-Member -MemberType ScriptMethod -Name Dispose -Value { }
            $process
        }
        Mock Wait-Condition { throw "Timeout" }
        { Start-IdleTools @(42) $state } | Should -Throw
        $state.attempted | Should -BeTrue
        $state.launchPid | Should -Be 123
    }

    It "rejects a reused Idle PID before attempting window input" {
        $benchmarkSessionId = 1
        $started = [datetime]::UtcNow
        $state = @{ ProcessIds = @(); launchPid = 123; launchStartedAt = $started.ToString("O") }
        Mock Get-IdleWorkloadRoots { @{ ProcessId = 123 } }
        Mock Get-Process {
            $process = [pscustomobject]@{ Handle = 1; HasExited = $false; SessionId = 1; StartTime = $started.AddSeconds(1) }
            $process | Add-Member -MemberType ScriptMethod -Name Dispose -Value { }
            $process
        }
        { Close-OwnedToolsNormally @() $state } | Should -Throw "*identidad de creación*"
        $state.ProcessIds.Count | Should -Be 0
        Should -Invoke Get-Process -Times 1 -Exactly
    }

    It "rejects a different root PID even when its command matches the workload class" {
        $state = @{ ProcessIds = @(); launchPid = 123; launchStartedAt = [datetime]::UtcNow.ToString("O") }
        Mock Get-IdleWorkloadRoots { @{ ProcessId = 456 } }
        Mock Get-Process { throw "Unexpected process access" }
        { Close-OwnedToolsNormally @() $state } | Should -Throw "*identidad de creación*"
        Should -Invoke Get-Process -Times 0 -Exactly
    }

    It "targets only the verified process window without global keyboard input" {
        $source = Get-Content -Raw -LiteralPath $path
        $source | Should -Not -Match 'keybd_event|SendInput|AttachThreadInput'
        $source | Should -Match 'GetProcessId\(process\) == expectedProcessId'
        $source | Should -Match 'GetProcessTimes\(process,.*creation == expectedCreation'
        $source | Should -Match 'GetWindowThreadProcessId\(window, out processId\).*processId == expectedProcessId'
        $source | Should -Match 'OwnsWindow\(window, expectedProcessId, process, expectedCreation\) &&\s*PostMessage\(window, 0x0010'
        $source | Should -Match 'OwnsWindow\(window, expectedProcessId, process, expectedCreation\) &&\s*PostMessage\(window, 0x0101'
    }

    It "matches only the exact workload class for this run" {
        $idleWorkloadClass = "TenchyShellBenchmarkIdle-test"
        Test-IdleWorkloadCommand 'wezterm-gui.exe start --class "TenchyShellBenchmarkIdle-test" -- yazi.exe' | Should -BeTrue
        Test-IdleWorkloadCommand 'wezterm-gui.exe start --class "TenchyShellBenchmarkIdle-other" -- yazi.exe' | Should -BeFalse
        Test-IdleWorkloadCommand 'wezterm-gui.exe start --class "TenchyShellBenchmarkIdle-test-extra" -- yazi.exe' | Should -BeFalse
    }

    It "promotes only a complete clean capture and allows a nonofficial smoke" {
        $f = New-PromotionFixture
        (Get-FixtureDecision $f).official | Should -BeTrue
        $f.capture.settings.repetitions = 1; $f.capture.settings.samplesPerRepetition = 7
        $f.capture.runs = @(@{ repetition = 1; valid = $true; invalidReasons = @(); samples = @($f.capture.runs[0].samples[0..6]) })
        $smoke = Get-FixtureDecision $f -Smoke
        $smoke.completed | Should -BeTrue
        $smoke.official | Should -BeFalse
    }

    It "rejects identity, lifecycle, capture and artifact failures" {
        foreach ($case in @("commit", "dirty", "unknown", "pid", "duplicate", "invalid", "timeout", "exit", "cleanup", "log", "analysis", "telemetry", "export", "suppression", "inventory", "direct")) {
            $f = New-PromotionFixture
            switch ($case) {
                commit { $f.checkout.commit = "different" }
                dirty { $f.checkout.dirty = $true }
                unknown { $f.checkout.dirty = $null }
                pid { $f.capture.processPolicy.mainProcessStartedAt = "reused" }
                duplicate { $f.capture.runs += $f.capture.runs[0] }
                invalid { $f.capture.runs[0].valid = $false }
                timeout { $f.lifecycle.exited = $false }
                exit { $f.lifecycle.exitCode = 1 }
                cleanup { $f.lifecycle.idleClosed = $false }
                log { [IO.File]::WriteAllText((Join-Path $f.directory "tenchyshell.log"), "other") }
                analysis { [IO.File]::WriteAllText((Join-Path $f.directory "resource-analysis.json"), "{") }
                telemetry { $f.artifacts.telemetryIntegrity = @{ applicable = $true; complete = $false; status = "incomplete" } }
                export {
                    $f.artifacts.telemetryIntegrity = @{ applicable = $true; complete = $true; status = "complete"; records = 1; sessionIds = @("test") }
                    [IO.File]::WriteAllText((Join-Path $f.directory "live-telemetry.jsonl"), '{"sessionId":"test"}')
                }
                suppression { $f.lifecycle.recorderSuppressed = $false }
                inventory { $f.after = @{ status = "indeterminate"; fileCount = 0; bytes = 0 } }
                direct { $f.lifecycle.errors = @("collector failed") }
            }
            $decision = Get-FixtureDecision $f
            $decision.official | Should -BeFalse -Because $case
            $decision.completed | Should -BeFalse -Because $case
        }
    }

    It "rejects incomplete sample evidence and malformed identifiers" {
        foreach ($case in @("observer", "totals", "start", "pid", "official", "observer_mismatch", "observer_in_rows",
            "observer_session", "observer_exclusion", "empty_totals", "wrong_sum", "missing_metric", "wrong_count")) {
            $f = New-PromotionFixture
            $sample = $f.capture.runs[0].samples[0]
            switch ($case) {
                observer { $sample.observer = $null }
                totals { $sample.totalsByRole = $null }
                start { $sample.processes[0].startTime = $null }
                pid { $f.capture.processPolicy.mainProcessId = "not-a-pid" }
                official { $f.capture.Remove("official") }
                observer_mismatch { $sample.observer.processId = 98 }
                observer_in_rows { $sample.processes[0].id = 99 }
                observer_session { $f.capture.observer.sessionId = 2 }
                observer_exclusion { $f.capture.observer.excludedFromAggregates = $false }
                empty_totals { $sample.totalsByRole.Total = @{} }
                wrong_sum { $sample.totalsByRole.ShellSession.privateBytes++ }
                missing_metric { $sample.totalsByRole.Tool.Remove("cpuPercent") }
                wrong_count { $sample.totalsByRole.Total.processCount = 0 }
            }
            (Get-FixtureDecision $f).official | Should -BeFalse -Because $case
        }
    }

    It "rejects two actual capture files" {
        $f = New-PromotionFixture
        $directory = $f.directory
        $original = $f.capture | ConvertTo-Json -Depth 20
        [IO.File]::WriteAllText((Join-Path $directory "a.json"), $original)
        [IO.File]::WriteAllText((Join-Path $directory "b.json"), $original)
        $files = @(Get-ChildItem -LiteralPath $directory -Filter "*.json" -File)
        try { $null = Select-SingleCapturePath $files }
        catch { $f.lifecycle.errors = @($_.Exception.Message) }
        @($f.lifecycle.errors).Count | Should -Be 1
        $f.lifecycle.errors[0] | Should -Match "exactamente un JSON"
        $decision = Complete-CapturePublication $null "" $f.manifest $f.checkout $f.before $f.after $f.lifecycle $f.artifacts $directory "batch" "Idle" ([datetime]::UtcNow)
        $decision.completed | Should -BeFalse
        (Get-Content -Raw (Join-Path $directory "Idle-run-status.json") | ConvertFrom-Json).completed | Should -BeFalse
        foreach ($file in $files) {
            (Get-Content -Raw -LiteralPath $file.FullName | ConvertFrom-Json).official | Should -BeFalse
        }
    }

    It "persists failed phase status and a nonofficial capture for malformed input" {
        $f = New-PromotionFixture
        $f.capture.Remove("official")
        $f.capture.processPolicy.mainProcessId = "bad"
        $path = Join-Path $f.directory "capture.json"
        $f.capture | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $path
        $capture = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $decision = Complete-CapturePublication $capture $path $f.manifest $f.checkout $f.before $f.after $f.lifecycle $f.artifacts $f.directory "batch" "Idle" ([datetime]::UtcNow)
        $decision.completed | Should -BeFalse
        (Get-Content -Raw $path | ConvertFrom-Json).official | Should -BeFalse
        $status = Get-Content -Raw (Join-Path $f.directory "Idle-run-status.json") | ConvertFrom-Json
        $status.completed | Should -BeFalse
        @($status.errors).Count | Should -BeGreaterThan 0
    }

    It "leaves the original nonofficial capture intact when replacement fails" {
        $path = Join-Path $TestDrive "original.json"
        [IO.File]::WriteAllText($path, '{"official":false}')
        $lock = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
        try { { Publish-CaptureAtomically $path @{ official = $true } } | Should -Throw }
        finally { $lock.Dispose() }
        ([IO.File]::ReadAllText($path) | ConvertFrom-Json).official | Should -BeFalse
        @(Get-ChildItem -LiteralPath $TestDrive -Filter ".capture-*.tmp").Count | Should -Be 0
    }

    It "marks phase failed when atomic publication cannot replace the capture" {
        $f = New-PromotionFixture
        $path = Join-Path $f.directory "capture.json"
        $f.capture | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $path
        $capture = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
        $lock = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
        try {
            { Complete-CapturePublication $capture $path $f.manifest $f.checkout $f.before $f.after $f.lifecycle $f.artifacts $f.directory "batch" "Idle" ([datetime]::UtcNow) } | Should -Throw
        } finally { $lock.Dispose() }
        (Get-Content -Raw -LiteralPath $path | ConvertFrom-Json).official | Should -BeFalse
        $status = Get-Content -Raw -LiteralPath (Join-Path $f.directory "Idle-run-status.json") | ConvertFrom-Json
        $status.completed | Should -BeFalse
        @($status.errors).Count | Should -BeGreaterThan 0
    }
}
