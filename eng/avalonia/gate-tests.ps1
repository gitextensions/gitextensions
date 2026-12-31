# parity-scaffolding: Keep the original test runs alongside a consolidated TRX for composition.
# Scope blame to the gate's dotnet test invocations. Dedicated headless children launch their own vstest.
$hangBlame = @('--blame-hang-timeout', '5m', '--blame-hang-dump-type', 'mini')

function Assert-NoTestHostAbort([string]$Log, [string]$ResultsDirectory) {
    # Parallel partitions share the results directory. Follow only this host's attachment ID,
    # including when Linux copied the results from a temporary directory on ext4.
    $pattern = '[\\/]([a-f0-9-]{36})[\\/](Sequence_[a-f0-9]{32}\.xml)\s*$'
    foreach ($line in Select-String -LiteralPath $Log -Pattern $pattern) {
        $attachment = $line.Matches[0].Groups
        $sequence = Join-Path $ResultsDirectory $attachment[1].Value $attachment[2].Value
        if (!(Test-Path -LiteralPath $sequence -PathType Leaf)) { continue }
        $tests = ([xml][IO.File]::ReadAllText($sequence)).TestSequence.Test
        $active = @($tests | Where-Object Completed -EQ 'False' | ForEach-Object Name)
        if ($active.Count) {
            throw "VSTest aborted during $($active -join ', '). See $sequence and the attachments beside it."
        }
    }
}

function Merge-TestResults([string]$Destination, [string[]]$Sources, [switch]$Retry) {
    $document = [xml][IO.File]::ReadAllText($Sources[0])
    $run = $document.TestRun
    $ids = @{}
    foreach ($test in $run.Results.UnitTestResult) {
        if (!$Retry -or $test.outcome -eq 'Failed') { $ids[$test.testId] = $test }
    }
    foreach ($source in $Sources[1..($Sources.Count - 1)]) {
        $next = ([xml][IO.File]::ReadAllText($source)).TestRun
        foreach ($test in $next.Results.UnitTestResult) {
            $copy = $document.ImportNode($test, $true)
            if ($Retry) {
                $old = $ids[$test.testId]
                if (!$old -or $old.outcome -ne 'Failed' -or $test.outcome -ne 'Passed') {
                    throw "Unexpected retry result for $($test.testName)"
                }
                $null = $run.Results.ReplaceChild($copy, $old)
                $ids.Remove($test.testId)
            }
            else {
                # NUnit can emit repeated cases within a host. No case may cross hosts.
                if ($ids.ContainsKey($test.testId)) { throw "Overlapping partition for $($test.testName)" }
                $null = $run.Results.AppendChild($copy)
            }
        }
        foreach ($section in 'TestDefinitions', 'TestEntries') {
            foreach ($item in $next.$section.ChildNodes) {
                $copy = $document.ImportNode($item, $true)
                if ($Retry) {
                    $key = if ($section -eq 'TestEntries') { 'testId' } else { 'id' }
                    $old = $run.$section.SelectSingleNode("*[@$key='$($item.$key)']")
                    $null = $run.$section.ReplaceChild($copy, $old)
                }
                else { $null = $run.$section.AppendChild($copy) }
            }
        }
        if ($next.Times.finish -gt $run.Times.finish) { $run.Times.finish = $next.Times.finish }
    }
    if ($Retry -and $ids.Count) { throw 'The retry omitted failed cases.' }
    $results = @($run.Results.UnitTestResult)
    $counters = $run.ResultSummary.Counters
    $counters.total = [string]$results.Count
    $counters.passed = [string]@($results | Where-Object outcome -EQ Passed).Count
    $counters.failed = [string]@($results | Where-Object outcome -EQ Failed).Count
    $counters.executed = [string]([int]$counters.passed + [int]$counters.failed)
    $run.ResultSummary.outcome = if ([int]$counters.failed) { 'Failed' } else { 'Completed' }
    $document.Save($Destination)
}

function Get-TimeoutSelection([string]$Trx) {
    # VSTest includes NUnit arguments in the fully qualified name. Match the individual cases.
    $run = ([xml][IO.File]::ReadAllText($trx)).TestRun
    $methods = @{}
    foreach ($definition in $run.TestDefinitions.UnitTest) { $methods[$definition.id] = $definition.TestMethod }
    foreach ($test in $run.Results.UnitTestResult) {
        if ($test.outcome -in 'Passed', 'NotExecuted') { continue }
        # A dedicated child host can crash inside an otherwise completed NUnit run.
        if ($test.outcome -ne 'Failed' -or
            $test.Output.InnerText -match 'stack\s*overflow|test\s*host.*(?:crash|abort)|test run (?:was )?aborted|fatal error' -or
            $test.Output.ErrorInfo.Message -notmatch '^\s*(?:(?:System\.)?TimeoutException\b|Test exceeded Timeout value of \d+ms\b|Timed out\b)') {
            throw "Non-timeout failure in $($test.testName). See $trx"
        }
        $method = $methods[$test.testId]
        $fullName = "$($method.className).$($method.name)"
        'FullyQualifiedName=' + ($fullName -replace '([\\()&|=!~])', '\$1')
    }
}

function Complete-TestRun([string]$Name, [int]$ExitCode, [int]$Expected, [scriptblock]$Repeat) {
    $trx = Join-Path $runDirectory "$Name.trx"
    $result = Read-Trx $trx $ExitCode
    if (!(Test-AssemblyCompleted $trx)) { throw "Incomplete test run $Name (exit $ExitCode)" }
    if ($result.failed -and $ExitCode -eq 1) {
        $filters = @(Get-TimeoutSelection $trx)
        $first = Join-Path $runDirectory "$Name-first.trx"
        Copy-Item -LiteralPath $trx -Destination $first
        $attempt = [ordered]@{ name = $Name; first = $result; second = $null }
        $record.retries += @($attempt)
        $retryCode = & $Repeat "$Name-retry" ($filters -join '|')
        $retry = Join-Path $runDirectory "$Name-retry.trx"
        $attempt.second = Read-Trx $retry $retryCode
        if (!(Test-AssemblyCompleted $retry)) { throw "Incomplete retry $Name (exit $retryCode)" }
        Assert-Tests $attempt.second $retryCode $result.failed
        Merge-TestResults $trx @($first, $retry) -Retry
        $ExitCode = 0
        $result = Read-Trx $trx $ExitCode
    }
    Assert-Tests $result $ExitCode $Expected
    return $result
}

function ConvertTo-WslPath([string]$Path) {
    return '/mnt/' + $Path.Substring(0, 1).ToLowerInvariant() + $Path.Substring(2).Replace('\', '/')
}

function Invoke-Dotnet([string]$Log, [string[]]$Arguments) {
    & dotnet @Arguments *> $Log
    return $LASTEXITCODE
}

function Read-Trx([string]$Path, [int]$ExitCode) {
    if (-not (Test-Path -LiteralPath $Path)) { throw "no test results (exit $ExitCode); expected $Path" }
    $results = @(([xml](Get-Content -LiteralPath $Path -Raw)).TestRun.Results.UnitTestResult | Where-Object { $_ })
    $passed = @($results | Where-Object outcome -EQ 'Passed').Count
    $skipped = @($results | Where-Object outcome -EQ 'NotExecuted').Count
    $failed = @($results | Where-Object { $_.outcome -notin 'Passed', 'NotExecuted' })
    return [pscustomobject]@{
        total = $results.Count
        passed = $passed
        skipped = $skipped
        failed = $failed.Count
        failedNames = @($failed |  ForEach-Object testName)
    }
}

function Assert-Tests($Result, [int]$ExitCode, [int]$Expected) {
    if ($Result.failed) { throw "$($Result.failed) failed: $($Result.failedNames -join ', ')" }
    if ($ExitCode -ne 0) { throw "test host exited $ExitCode with no failed case; the run may have aborted" }
    if ($Result.total -eq 0) { throw 'the filter selected no tests' }
    if ($Expected -gt 0 -and $Result.total -ne $Expected) { throw "expected $Expected cases, ran $($Result.total)" }
}

function Test-AssemblyCompleted([string]$Trx) {
    if (-not (Test-Path -LiteralPath $Trx)) { return $false }
    try {
        $run = [xml][IO.File]::ReadAllText($Trx)
        $summary = $run.SelectSingleNode('//*[local-name()="ResultSummary"]')
        $runErrors = @($run.SelectNodes('//*[local-name()="RunInfo"]') | Where-Object outcome -in 'Error', 'Aborted')
        return $null -ne $summary -and $summary.outcome -in 'Passed', 'Completed', 'Failed' -and
            $null -eq $summary.SelectSingleNode('./*[local-name()="ErrorInfo"]') -and $runErrors.Count -eq 0
    }
    catch { return $false }
}

# Multiline commands reach WSL as an owned LF script: Windows argument reparsing corrupts them otherwise.
function Invoke-WslScript([string]$Name, [string]$Body) {
    # A CR after a Bash export becomes part of its value, so normalize generated wrappers.
    $Body = $Body.Replace("`r`n", "`n")
    $script = Join-Path $runDirectory "$Name.sh"
    [IO.File]::WriteAllText($script, "#!/usr/bin/env bash`nset -euo pipefail`nexport GITEXTENSIONS_GATE_BLAME='$hangBlame'`n$Body`n", [Text.UTF8Encoding]::new($false))
    # A login shell, because dotnet is only on PATH through the user's profile.
    $log = Join-Path $runDirectory "$Name.log"
    & wsl.exe -d Ubuntu -- bash -l (ConvertTo-WslPath $script) *> $log
    $exitCode = $LASTEXITCODE
    if ($exitCode) {
        $results = if ($Name -in 'flatpak', 'flatpak-routes') { Join-Path $runDirectory 'flatpak-smoke/flatpak/routes' } else { $runDirectory }
        Assert-NoTestHostAbort $log $results
    }
    return $exitCode
}

function Assert-PlatformCoverage([string]$Prefix) {
    foreach ($extension in '.xml', '.json') {
        if ((Get-Item -LiteralPath ($Prefix + $extension)).Length -eq 0) {
            throw "Empty Coverlet evidence at $Prefix$extension"
        }
    }
    if (!(Get-ChildItem -Path "$Prefix-*.jsonl" -File | Where-Object Length)) {
        throw "Missing NUnit counter records at $Prefix"
    }
}

function Invoke-WindowsHost([string]$Name, [string]$Project, [string]$TestFilter, [switch]$Avalonia, [switch]$Coverage) {
    $adapterArguments = @('--', 'NUnit.AssemblySelectLimit=100000')
    $log = Join-Path $runDirectory "$Name.log"
    $arguments = @('test', $Project, '--no-build', '--no-restore', '--filter', $TestFilter, '--logger', "trx;LogFileName=$Name.trx", '--results-directory', $runDirectory)
    $arguments += $hangBlame
    if ($Avalonia) { $arguments += '-p:BuildAvalonia=true' }
    if ($Coverage) {
        $adapterArguments += 'NUnit.NumberOfTestWorkers=0'
        $prefix = Join-Path $runDirectory "$Name-coverage"
        $arguments += @("-p:PlatformCoverage=$prefix", '--environment', "GE_PLATFORM_COVERAGE=$prefix")
    }
    $testTemp = [IO.Directory]::CreateTempSubdirectory('ge-')
    $testTempParent = $testTemp.Parent.FullName
    $originalTemp = $env:TEMP
    $originalTmp = $env:TMP
    try {
        $env:TEMP = $testTemp.FullName
        $env:TMP = $testTemp.FullName
        $exitCode = Invoke-Dotnet $log ($arguments + $adapterArguments)
        if ($exitCode) { Assert-NoTestHostAbort $log $runDirectory }
        if ($Coverage -and !$exitCode) { Assert-PlatformCoverage $prefix }
    }
    finally {
        $env:TEMP = $originalTemp
        $env:TMP = $originalTmp
        if (Test-Path -LiteralPath $testTemp.FullName) {
            $target = Get-Item -LiteralPath $testTemp.FullName -Force
            if ($target -isnot [IO.DirectoryInfo] -or $target.FullName -ne $testTemp.FullName -or
                $target.Parent.FullName -ne $testTempParent -or
                ($target.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "cannot clean the temporary test directory $($testTemp.FullName)"
            }

            Remove-Item -LiteralPath $target.FullName -Recurse -Force
        }
    }

    return $exitCode
}

function Invoke-LinuxHost([string]$Name, [string]$TestFilter, [string]$Mode, [switch]$Coverage) {
    $quoted = "'" + $TestFilter.Replace("'", "'\''") + "'"
    Invoke-WslScript $Name @"
export GITEXTENSIONS_DEBUG_FAIL_FAST=1
export GITEXTENSIONS_GATE_RESULTS='$(ConvertTo-WslPath $runDirectory)'
export GITEXTENSIONS_GATE_TRX='$Name.trx'
export GE_COLLECT_PLATFORM_COVERAGE='$([int]$Coverage.IsPresent)'
bash '$(ConvertTo-WslPath $repo)/eng/avalonia/wsl-gate.sh' $Mode $quoted
"@
}

function Invoke-LinuxToolHost([string]$Name, [string]$Project, [string]$Selection) {
    $options = if ($Selection) { "--no-build --filter '" + $Selection.Replace("'", "'\''") + "'" }
    Invoke-WslScript $Name @"
output=`$(mktemp -d "`$HOME/src/ge-tests.XXXXXXXX")
trap 'cp -a "`$output/." "$(ConvertTo-WslPath $runDirectory)/" && rm -r -- "`$output"' EXIT
bash '$(ConvertTo-WslPath $repo)/eng/avalonia/wsl-gate.sh' test-project '$Project' $options -m:1 -v:minimal --logger 'trx;LogFileName=$Name.trx' --results-directory "`$output" $hangBlame -- NUnit.AssemblySelectLimit=100000
"@
}

function Assert-ConfinedRoutes([string]$AppId, [string]$TestFilter) {
    $routes = Join-Path $runDirectory 'flatpak-smoke/flatpak/routes'
    Assert-PlatformCoverage (Join-Path $routes 'flatpak-coverage')
    if ((Get-Content -LiteralPath (Join-Path $routes 'app-id.txt') -Raw).Trim() -cne $AppId) {
        throw "The route tests did not run inside $AppId"
    }
    $result = Read-Trx (Join-Path $routes 'flatpak.trx') 0
    Assert-Tests $result 0 0
    $run = ([xml](Get-Content -LiteralPath (Join-Path $routes 'flatpak.trx') -Raw)).TestRun
    $cases = $run.Results.UnitTestResult
    if ($TestFilter) {
        # Mandatory smoke cases alone cannot satisfy a requested route.
        $passedIds = @($cases | Where-Object outcome -EQ 'Passed' | ForEach-Object testId)
        $names = @($run.TestDefinitions.UnitTest | Where-Object { $_.id -in $passedIds } |
            ForEach-Object { "$($_.TestMethod.className).$($_.TestMethod.name)" })
        foreach ($token in ($TestFilter -split '\|' -replace '^FullyQualifiedName~')) {
            if (!($names -like "*$token*")) { throw "No passing packaged Flatpak route for $token" }
        }
    }
    $required = @{
        FormProcess_should_honor_the_Flatpak_terminal_setting = 2
        Flatpak_checklist_should_accept_bundled_Git_without_an_override = 1
        PowerShell_script_should_use_the_selected_transport = 2
        GitUICommands_should_uninstall_only_its_own_configured_editor = 5
        Gource_plugin_should_reject_invalid_repository_and_reset_missing_settings_only_when_confirmed = 1
        Flatpak_script_routes_should = 4
        StartShell_should_apply_the_Flatpak_shell_setting = 3
        Find_large_files_form_should_generate_native_history_rewrite_scripts = 1
    }
    foreach ($prefix in $required.Keys) {
        $passed = @($cases | Where-Object { $_.testName.StartsWith($prefix) -and $_.outcome -eq 'Passed' })
        if ($passed.Count -lt $required[$prefix]) { throw "Missing packaged Flatpak route for $prefix" }
    }
    return $result
}

function Invoke-FlatpakRoutes([string]$TestFilter) {
    $runtimeEvidence = ConvertTo-WslPath (Join-Path $runDirectory 'flatpak-smoke')
    $exitCode = Invoke-WslScript 'flatpak-routes' @"
export GITEXTENSIONS_RUNTIME_EVIDENCE=`$(mktemp -d)
trap 'cp -a "`$GITEXTENSIONS_RUNTIME_EVIDENCE" "$runtimeEvidence" && rm -r -- "`$GITEXTENSIONS_RUNTIME_EVIDENCE"' EXIT
bash '$(ConvertTo-WslPath $repo)/eng/avalonia/wsl-gate.sh' flatpak-routes '$TestFilter'
"@
    if ($exitCode -ne 0) { throw "Flatpak routes failed (exit $exitCode)" }
    Assert-ConfinedRoutes 'com.github.gitextensions.GitExtensions.Avalonia.P83Smoke' $TestFilter
}
