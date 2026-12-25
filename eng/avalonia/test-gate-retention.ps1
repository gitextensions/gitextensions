#Requires -Version 7.0
# parity-scaffolding: Tests the gate's actual cleanup function without starting builds or desktop processes.
[CmdletBinding()]
param([string]$Gate = (Join-Path $PSScriptRoot 'gate.ps1'))

$ErrorActionPreference = 'Stop'
$ast = [Management.Automation.Language.Parser]::ParseFile($Gate, [ref]$null, [ref]$null)
foreach ($name in 'Remove-ExpiredGateLogs', 'Remove-RawCoverage', 'Complete-GateCoverage') {
    $definition = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    if (-not $definition) { throw "The production cleanup function $name was not found." }
    Invoke-Expression $definition.Extent.Text
}

function Assert-Retained([string]$Path, [string]$Contents) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Evidence removed: $Path" }
    if ([IO.File]::ReadAllText($Path) -cne $Contents) { throw "Evidence changed: $Path" }
}

function Write-FixtureFile([string]$Path, [string]$Contents) {
    $null = New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path, $Contents)
}

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('GateRetention-' + [guid]::NewGuid().ToString('N'))
$gateRoot = Join-Path $fixture 'gates'
try {
    $protected = [ordered]@{}
    foreach ($number in 1..7) {
        $run = Join-Path $gateRoot ('20261106-{0:d6}-batch' -f $number)
        $receipt = '{"status":"passed","tree":"unchanged"}'
        $protected[(Join-Path $run 'receipt.json')] = $receipt
        foreach ($relative in @(
            'windows-smoke/window.png', 'windows-smoke/plugins.json', 'windows-smoke/stderr.log',
            'linux-runtime/wayland/smoke.json', 'linux-runtime/wayland/window.png',
            'linux-runtime/x11/smoke.json', 'linux-runtime/x11/stderr.log',
            'inventory/report.json', 'evidence.log/proof.json', 'proof.json', 'linux.sh')) {
            $protected[(Join-Path $run $relative)] = "Evidence $number/$relative"
        }
        Write-FixtureFile (Join-Path $run 'focused.log') "Log $number"
        Write-FixtureFile (Join-Path $run 'focused.trx') '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestSettings><Deployment runDeploymentRoot="test-deployment" /></TestSettings></TestRun>'
        Write-FixtureFile (Join-Path $run 'test-deployment/In/result.txt') "Test result $number"
    }
    foreach ($name in '20261106-000000-failed', '20261106-000008-failed') {
        $run = Join-Path $gateRoot $name
        $protected[(Join-Path $run 'receipt.json')] = '{"status":"failed"}'
        $protected[(Join-Path $run 'focused.log')] = 'Retain failed log'
        $protected[(Join-Path $run 'focused.trx')] = 'Retain failed result'
    }
    $protected[(Join-Path $gateRoot 'unfinished/focused.log')] = 'Retain unfinished log'
    $protected[(Join-Path $fixture 'night-20261105/exit-accepted/plugins.json')] = 'Accepted Exit evidence'
    foreach ($entry in $protected.GetEnumerator()) { Write-FixtureFile $entry.Key $entry.Value }

    # Retain two passing runs; failed and unfinished runs never consume those slots.
    Remove-ExpiredGateLogs $gateRoot 2
    foreach ($entry in $protected.GetEnumerator()) { Assert-Retained $entry.Key $entry.Value }
    foreach ($number in 1..7) {
        $run = Join-Path $gateRoot ('20261106-{0:d6}-batch' -f $number)
        foreach ($relative in 'focused.log', 'focused.trx', 'test-deployment') {
            $exists = Test-Path -LiteralPath (Join-Path $run $relative)
            if ($exists -ne ($number -gt 5)) { throw "Wrong retention: $number/$relative" }
        }
    }

    # A result file cannot redirect recursive deletion outside its run or into runtime evidence.
    $old = Join-Path $gateRoot '20261106-000001-batch'
    foreach ($target in '../outside', 'windows-smoke', 'linux-runtime') {
        Write-FixtureFile (Join-Path $old 'unsafe.trx') "<TestRun><TestSettings><Deployment runDeploymentRoot=`"$target`" /></TestSettings></TestRun>"
        $protected[(Join-Path $gateRoot 'outside/proof.json')] = 'Outside test deployment'
        Write-FixtureFile (Join-Path $gateRoot 'outside/proof.json') 'Outside test deployment'
        Remove-ExpiredGateLogs $gateRoot 2
        foreach ($entry in $protected.GetEnumerator()) { Assert-Retained $entry.Key $entry.Value }
    }
    Remove-ExpiredGateLogs $gateRoot 2
    foreach ($entry in $protected.GetEnumerator()) { Assert-Retained $entry.Key $entry.Value }
    $oldExit = Join-Path $gateRoot '20261107-000001-exit'
    $newExit = Join-Path $gateRoot '20261107-000005-exit'
    $passed = '{"level":"Exit","status":"passed","platformCoverage":true,"tree":"head"}'
    foreach ($exitDir in $oldExit, $newExit) {
        Write-FixtureFile "$exitDir/receipt.json" $passed
        Write-FixtureFile "$exitDir/focused-1.trx" 'passing cases'
        Write-FixtureFile "$exitDir/focused-1-coverage.json" 'counters'
        Write-FixtureFile "$exitDir/flatpak-smoke/flatpak/routes/flatpak-coverage-51.jsonl" 'confined'
    }
    foreach ($kind in 'edit', 'batch', 'exit') {
        $current = Join-Path $gateRoot "20261107-000002-$kind"
        $status = if ($kind -eq 'exit') { 'failed' } else { 'passed' }
        Write-FixtureFile "$current/receipt.json" (@{level=$kind;status=$status} | ConvertTo-Json)
        Write-FixtureFile "$current/platform-summary.json" 'summary'
        Write-FixtureFile "$current/focused-coverage-33.jsonl" 'trace'
        Write-FixtureFile "$current/linux-coverage.xml" 'map'
        $hash = (Get-FileHash -LiteralPath "$current/linux-coverage.xml").Hash
        Complete-GateCoverage $current
        Complete-GateCoverage $current
        $deleted = (Get-Content -LiteralPath "$current/coverage-manifest.json" -Raw | ConvertFrom-Json).deleted
        if ($deleted.Count -ne 2 -or $deleted[1].path -ne 'linux-coverage.xml' -or $deleted[1].bytes -ne 3 -or
            $deleted[1].sha256 -cne $hash -or (Get-ChildItem -LiteralPath $current -Filter '*-coverage*')) { throw "Incorrect manifest for $kind" }
        Assert-Retained "$current/platform-summary.json" 'summary'
    }
    Write-FixtureFile "$newExit/platform-summary.json" '{"tree":"stale","components":[{}]}'
    try { Complete-GateCoverage $newExit; throw 'A stale summary replaced an Exit' }
    catch { if ($_ -notlike 'Missing or stale platform summary*') { throw } }
    Remove-ExpiredGateLogs $gateRoot 1
    Assert-Retained "$oldExit/focused-1.trx" 'passing cases'
    Assert-Retained "$oldExit/focused-1-coverage.json" 'counters'
    Write-FixtureFile "$newExit/platform-summary.json" '{"tree":"head","components":[{}]}'
    Complete-GateCoverage $newExit
    $deleted = (Get-Content -LiteralPath "$oldExit/coverage-manifest.json" -Raw | ConvertFrom-Json).deleted
    if ($deleted.Count -ne 2 -or $deleted.path -notcontains 'flatpak-smoke/flatpak/routes/flatpak-coverage-51.jsonl' -or
        (Get-ChildItem -LiteralPath $oldExit -Filter '*-coverage*' -Recurse)) { throw 'Incomplete Exit rotation' }
    Assert-Retained "$newExit/focused-1-coverage.json" 'counters'
    'PASS: coverage manifests and Exit rotation.'
    'PASS: old logs/results pruned; receipts, both runtime backends, plugin evidence, recent/failed/unfinished runs and accepted Exit retained; unsafe deployment roots ignored; cleanup idempotent.'
}
finally {
    $resolved = [IO.Path]::GetFullPath($fixture)
    $temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $resolved.StartsWith($temporaryRoot, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolved) -notmatch '^GateRetention-[0-9a-f]{32}$') {
        throw "Refusing unexpected fixture cleanup path: $resolved"
    }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
