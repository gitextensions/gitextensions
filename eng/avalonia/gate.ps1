#Requires -Version 7.0
# parity-scaffolding: single verification entry point for Avalonia port work until the parity gate closes.

<#
.SYNOPSIS
    Runs the Avalonia port verification gate and records one JSON receipt per run.

.DESCRIPTION
    Edit   Windows incremental build of the test project plus the focused tests.
    Batch  What a commit needs: guards, the WinForms solution only when a changed path can affect
           it, the Avalonia solution, focused and construction tests, inventory tests and the
           reviewed sweep, then the native-ext4 Linux build and focused tests.
    Exit   Everything forced with nothing reused: the whole test assembly on both systems, the
           Linux inventory compared with Windows, and the runtime smokes.
    CommentOnly (Batch) proves the complete HEAD delta before building Windows and running the
           reviewed inventory. All tests and Linux are skipped with reasons in the receipt.

    The Linux mirror can build and test while Windows runs. Windows solutions share intermediate
    paths and stay sequential, as do the desktop smokes. A Batch leg is reused
    when no path it depends on changed since it last passed with the same filter, so a retry costs
    only what the fix can affect. A receipt names the git tree it verified; -Verify checks that a
    passing receipt covers the current tree.

.EXAMPLE
    pwsh eng/avalonia/gate.ps1 -Level Edit -Filter 'FullyQualifiedName~FormBrowseTests'

.EXAMPLE
    pwsh eng/avalonia/gate.ps1 -Level Batch -Filter 'FullyQualifiedName~FormBrowseTests'

.EXAMPLE
    pwsh eng/avalonia/gate.ps1 -Verify

.EXAMPLE
    pwsh eng/avalonia/gate.ps1 -Level Batch -CommentOnly
#>
[CmdletBinding()]
param(
    [ValidateSet('Edit', 'Batch', 'Exit')]
    [string]$Level = 'Batch',

    # dotnet test filter for the focused tests. Omit for a tooling-only Batch with -ToolTestProject.
    # Edit -Only flatpak-routes adds FullyQualifiedName~... alternatives to the required packaged
    # smoke cases. Run after a matching Linux build. Without a filter this runs all packaged routes.
    [string]$Filter,

    # Collect line and per-test hit evidence for platform routes in the UI test assembly.
    [switch]$PlatformCoverage,

    # Prove the complete HEAD delta first, then build Windows and measure inventory without tests.
    [switch]$CommentOnly,

    # When positive, a focused leg must execute exactly this many cases.
    [int]$ExpectedCases = 0,

    # Optionally benchmark complementary name filters on a focused selection.
    [ValidatePattern('^[A-Za-z0-9_.]+$')]
    [string]$WindowsPartition,

    # The background fetch plugin polls for git.exe machine-wide. Keep the two isolated hosts
    # and their separate coverage files, but avoid running Git from a second host during that wait.
    [switch]$SerialWindowsPartitions,

    # Standalone tooling is in neither solution. Build and test these projects on both systems.
    [string[]]$ToolTestProject = @(),

    # Changes since this ref decide whether the WinForms solution can be affected.
    [string]$Base = 'HEAD',

    # Run only these legs. Such a run never satisfies -Verify.
    [ValidateSet('winforms', 'edit-build', 'avalonia-build', 'focused', 'construction', 'tool-tests', 'linux-tool-tests', 'inventory', 'linux', 'linux-inventory', 'windows-smoke', 'linux-runtime', 'flatpak', 'flatpak-routes')]
    [string[]]$Only,

    # Print the legs and why, and run nothing.
    [switch]$PlanOnly,

    # Check that a passing Batch or Exit receipt covers the current tree.
    [switch]$Verify,

    # Run every leg instead of reusing earlier passes.
    [switch]$NoReuse,

    # Permit changes to the read-only original sources. They must also enter the permanent delta.
    [switch]$AllowProtected,

    # Preserve existing run logs, results, test deployments, and the previous reviewed inventory.
    [switch]$KeepEvidence,

    # Run desktop smokes on a private Windows desktop and a disposable Linux display.
    [switch]$PrivateRuntime,

    # The executable name or its absolute path inside WSL.
    [string]$PrivateLinuxXvfb = 'Xvfb',

    # Include the confined smoke in the Exit receipt.
    [switch]$IncludeFlatpak,

    # Remove the Windows test and application build outputs, then exit.
    [switch]$CleanOutputs
)

$ErrorActionPreference = 'Stop'

if ($IncludeFlatpak -and $Level -ne 'Exit') {
    throw '-IncludeFlatpak requires the Exit gate.'
}
if ($PrivateRuntime -and ($PrivateLinuxXvfb -notmatch '^[a-zA-Z0-9_./-]+$')) {
    throw 'Specify an Xvfb executable name or absolute WSL path.'
}

if ($CommentOnly -and ($Level -ne 'Batch' -or $Only -or $ToolTestProject.Count -or $Filter)) {
    throw '-CommentOnly requires Batch with no -Only, -ToolTestProject or -Filter.'
}

$repo = (git -C $PSScriptRoot rev-parse --show-toplevel).Trim().Replace('/', '\')
Set-Location -LiteralPath $repo

$gateRoot = Join-Path $repo 'eng\avalonia\parity-evidence\gates'
$testProject = 'tests/app/UnitTests/GitUI.Avalonia.Tests/GitUI.Avalonia.Tests.csproj'
$inventoryProject = 'eng/tools/ParityInventory.Tests'
$inventoryDll = 'artifacts/Debug/bin/ParityInventory/net10.0/ParityInventory.dll'
$constructionFilter = 'FullyQualifiedName~PreviewabilityTests.Every_AXAML_view_should_construct|FullyQualifiedName~PreviewabilityTests.Non_window_AXAML_views|FullyQualifiedName~PreviewabilityTests.Every_AXAML_control_type'
$wholeAssemblyFilter = 'Category!=VisualParityCapture'
$buildArguments = @('-m:1', '-nr:false', '-p:CreateHardLinksForCopyLocalIfPossible=true', '-v:minimal')
$testHelpers = Join-Path $PSScriptRoot 'gate-tests.ps1'
. $testHelpers

# Paths that can never reach the WinForms solution. Anything else, unknown paths included, builds it.
$cannotAffectWinForms = '^(src/app/GitUI\.Avalonia/|src/app/GitExtensions\.Avalonia/|src/app/GitExtensions\.Platform/|src/app/GitExtensions\.Shims\.WinForms/|tests/app/UnitTests/GitUI\.Avalonia\.Tests/|eng/avalonia/|eng/tools/|GitExtensions\.Avalonia\.slnx$)'
# Paths that cannot change what the Avalonia build and its tests do. These standalone tools have no product consumers.
$cannotAffectProduct = '^eng/avalonia/(portmap\.json|parity-ledger\.json|framework-adaptations\.json|[^/]+\.(md|ps1))$|^eng/tools/(?:ParityFix|ParityInventory)(?:\.Tests)?/'
# Paths that cannot change the source inventory. The portmap, ledger and adaptations can.
$cannotAffectInventory = '^eng/avalonia/[^/]+\.(md|ps1)$|^eng/tools/ParityFix(?:\.Tests)?/'
$readOnlyOriginals = '^(src/app/GitUI/|src/app/GitExtensions/|src/app/BugReporter/|externals/(?!Git\.hub\.Portable/|Directory\.Build\.))'
$anyPath = '^$'
$warnBelowGb = 15
# A Linux build alone grew the Windows pagefile by 3.9 GB on a 15 GB machine, on top of its output.
$refuseBelowGb = 6
$keepPassingLogs = 5

foreach ($project in $ToolTestProject) {
    if ($project -notmatch '^eng/tools/[A-Za-z0-9_./-]+\.csproj$' -or $project.Split('/') -contains '..' -or -not (Test-Path -LiteralPath $project)) {
        throw "-ToolTestProject needs an existing repository-relative eng/tools/*.csproj path: $project"
    }
}
if (@($Only | Where-Object { $_ -in 'tool-tests', 'linux-tool-tests' }).Count -and -not $ToolTestProject.Count) {
    throw 'Tool test legs require -ToolTestProject.'
}

function Get-FreeGb {
    return [math]::Round((Get-PSDrive -Name $repo.Substring(0, 1)).Free / 1GB, 1)
}

# Only the gate's two coverage output locations are eligible. Persist hashes before deletion.
function Remove-RawCoverage([string]$RunDirectory) {
    $run = Get-Item -LiteralPath $RunDirectory
    if ($run.LinkType -or $run.Name -notmatch '^\d{8}-\d{6}-(edit|batch|exit)$') { throw "Unexpected gate run: $run" }
    $directories = @($run)
    $folder = $run
    foreach ($part in 'flatpak-smoke', 'flatpak', 'routes') {
        $path = Join-Path $folder.FullName $part
        if (!(Test-Path -LiteralPath $path -PathType Container)) { break }
        $folder = Get-Item -LiteralPath $path
        if ($folder.LinkType) { throw "Linked coverage directory: $path" }
        if ($part -eq 'routes') { $directories += $folder }
    }
    $files = @(foreach ($directory in $directories) {
        Get-ChildItem -LiteralPath $directory.FullName -File | Where-Object {
            !$_.LinkType -and $_.Name -match '^(focused(-[12])?|linux|flatpak)-coverage(-[0-9]+\.jsonl|\.(xml|json))$'
        }
    })
    if (!$files.Count) { return }

    $manifest = Join-Path $run.FullName 'coverage-manifest.json'
    $entries = [ordered]@{}
    if (Test-Path -LiteralPath $manifest) {
        foreach ($entry in (Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).deleted) {
            $entries[$entry.path] = $entry
        }
    }
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($run.FullName, $file.FullName).Replace('\', '/')
        $entries[$relative] = [ordered]@{
            path = $relative
            bytes = $file.Length
            sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
    }
    [ordered]@{
        note = "Raw Coverlet files removed on $(Get-Date -Format yyyy-MM-dd) under the gate coverage retention policy."
        deleted = @($entries.Values)
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$manifest.tmp" -Encoding utf8
    [IO.File]::Move("$manifest.tmp", $manifest, $true)
    foreach ($file in $files) { Remove-Item -LiteralPath $file.FullName }
}

function Complete-GateCoverage([string]$RunDirectory) {
    $run = Get-Item -LiteralPath $RunDirectory
    $receipt = Get-Content -LiteralPath (Join-Path $run.FullName 'receipt.json') -Raw | ConvertFrom-Json
    if ($receipt.level -ne 'Exit' -or $receipt.partial -or $receipt.status -ne 'passed') {
        Remove-RawCoverage $run.FullName
        return
    }
    if (!$receipt.platformCoverage) { return }
    $summary = Get-Content -LiteralPath (Join-Path $run.FullName 'platform-summary.json') -Raw | ConvertFrom-Json
    if (!$summary.components.Count -or !$receipt.tree -or $summary.tree -ne $receipt.tree) {
        throw "Missing or stale platform summary for $run"
    }
    foreach ($old in Get-ChildItem -LiteralPath $run.Parent.FullName -Directory -Filter '*-exit') {
        if ($old.LinkType -or $old.Name -ge $run.Name -or $old.Name -notmatch '^\d{8}-\d{6}-exit$') { continue }
        $path = Join-Path $old.FullName 'receipt.json'
        if (!(Test-Path -LiteralPath $path)) { continue }
        $prior = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        if ($prior.status -eq 'passed' -and !$prior.partial -and $prior.platformCoverage) {
            Remove-RawCoverage $old.FullName
        }
    }
}

function Remove-ExpiredGateLogs([string]$GateRoot, [int]$KeepPassingLogs) {
    $passingRuns = @(Get-ChildItem -LiteralPath $gateRoot -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'receipt.json') } |
        Sort-Object Name -Descending |
        Where-Object { (Get-Content -LiteralPath (Join-Path $_.FullName 'receipt.json') -Raw | ConvertFrom-Json).status -eq 'passed' })
    foreach ($old in @($passingRuns | Select-Object -Skip $keepPassingLogs)) {
        # platform-coverage.py joins the retained Exit counters to these passing cases.
        if ($old.Name -like '*-exit' -and (Get-ChildItem -LiteralPath $old.FullName -File -Filter '*-coverage.json')) { continue }
        $files = @(Get-ChildItem -LiteralPath $old.FullName -File)
        foreach ($result in @($files | Where-Object Extension -eq '.trx')) {
            try { $document = [xml][IO.File]::ReadAllText($result.FullName) }
            catch { continue } # An unreadable result cannot identify a deployment directory safely.
            foreach ($deployment in $document.SelectNodes('//*[local-name()="Deployment"]/@runDeploymentRoot')) {
                if ([string]::IsNullOrWhiteSpace($deployment.Value)) { continue }
                try { $target = [IO.Path]::GetFullPath((Join-Path $old.FullName $deployment.Value)) }
                catch { continue }
                # Only a named test deployment directly inside this run can be removed recursively.
                if ([IO.Path]::GetDirectoryName($target) -ne $old.FullName -or
                    [IO.Path]::GetFileName($target) -in 'windows-smoke', 'linux-runtime') { continue }
                if (Test-Path -LiteralPath $target -PathType Container) {
                    Remove-Item -LiteralPath $target -Recurse -Force
                }
            }
        }
        $files | Where-Object { $_.Extension -in '.log', '.trx' } | Remove-Item
    }
}

# Hashes the whole working tree, untracked files included, without touching the real index.
function Get-WorkTree {
    $index = New-TemporaryFile
    try {
        Copy-Item -LiteralPath ((git rev-parse --git-path index).Trim()) -Destination $index.FullName -Force
        $env:GIT_INDEX_FILE = $index.FullName
        git add -A -- . 2>$null
        return (git write-tree).Trim()
    }
    finally {
        Remove-Item Env:GIT_INDEX_FILE -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $index.FullName -ErrorAction SilentlyContinue
    }
}

function Get-ChangedPaths([string]$From, [string]$To) {
    $paths = @(git diff --name-only --no-renames $From $To 2>$null)
    if ($LASTEXITCODE -ne 0) { return $null }
    return , $paths
}

function Get-PriorRuns {
    if (-not (Test-Path -LiteralPath $gateRoot)) { return @() }
    return @(Get-ChildItem -LiteralPath $gateRoot -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'receipt.json') } |
        Sort-Object Name -Descending |
        Select-Object -First 40 |
        ForEach-Object { Get-Content -LiteralPath (Join-Path $_.FullName 'receipt.json') -Raw | ConvertFrom-Json })
}

function Assert-CleanBuild([string]$Log, [int]$ExitCode) {
    $warnings = @(Select-String -LiteralPath $Log -Pattern ':\s+warning\s+[A-Z]+\d+\s*:' | Select-Object -First 10)
    if ($ExitCode -ne 0) { throw "build failed (exit $ExitCode); see $Log" }
    if ($warnings.Count) { throw "build has warnings, for example: $($warnings[0].Line.Trim())" }
}

function Assert-CommentOnlyProof([string]$Log, [string]$Report) {
    $exitCode = Invoke-Dotnet $Log @($proofDll, 'prove', '--report', $Report)
    if ($exitCode -ne 0) { throw "comment-only proof failed (exit $exitCode); see $Log" }
    $proof = Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json
    if (-not $proof.Passed) { throw "comment-only proof refused the working tree; see $Report" }
}

function Get-CommentOnlyLegs {
    $reason = 'comment-only: repository-wide proof replaces test and Linux legs'
    @{ Name = 'comment-proof'; Ignored = $anyPath }
    @{ Name = 'winforms'; Ignored = $cannotAffectWinForms; Skip = $skipWinForms }
    @{ Name = 'avalonia-build'; Ignored = $cannotAffectProduct }
    foreach ($name in 'focused', 'construction', 'tool-tests', 'inventory-tests') {
        @{ Name = $name; Ignored = $anyPath; Skip = $reason }
    }
    @{ Name = 'inventory'; Ignored = $cannotAffectInventory }
    foreach ($name in 'linux', 'linux-tool-tests') {
        @{ Name = $name; Ignored = $anyPath; Skip = $reason }
    }
}

function Get-ApplicationPopups([datetime]$Since) {
    # Windows logs each hard-error dialog as System event 26, for example a child git.exe that could
    # not start (0xc0000142). The dialog does not block the tests, so record it instead of relying on
    # someone seeing it. The log is machine-wide: an entry can come from an unrelated process.
    try {
        $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 26; StartTime = $Since } -ErrorAction Stop)
    }
    catch {
        return @()
    }

    return @($events | Sort-Object TimeCreated | ForEach-Object {
        [pscustomobject]@{ time = $_.TimeCreated.ToUniversalTime().ToString('o'); message = ($_.Message -replace '\s+', ' ').Trim() }
    })
}

function Invoke-WindowsTests([string]$Name, [string]$Project, [string]$TestFilter, [int]$Expected = 0, [switch]$Avalonia) {
    $testStart = Get-Date

    $partition = if ($Name -eq 'focused') {
        if ($WindowsPartition) { $WindowsPartition } elseif ($Level -eq 'Exit') { 'Form' }
    }
    if ($partition) {
        $filters = @("($TestFilter)&FullyQualifiedName~$partition", "($TestFilter)&FullyQualifiedName!~$partition")
        if ($SerialWindowsPartitions) {
            $first = Invoke-WindowsHost 'focused-1' $Project $filters[0] -Avalonia -Coverage:$PlatformCoverage
            $path = Join-Path $runDirectory 'focused-1.trx'
            if (!(Test-AssemblyCompleted $path)) { throw "Incomplete Windows partition $path (exit $first)" }
            # A child host abort can also surface as a failed parent assertion. Stop before starting the second host.
            if ($first -ne 0 -and ($first -ne 1 -or !(Get-TimeoutSelection $path))) {
                throw "Windows partition failed without a recoverable timeout: $path (exit $first)"
            }
            $second = Invoke-WindowsHost 'focused-2' $Project $filters[1] -Avalonia -Coverage:$PlatformCoverage
        }
        else {
            $job = Start-Job -WorkingDirectory $repo -ScriptBlock {
                $ErrorActionPreference = 'Stop'
                $runDirectory = $using:runDirectory
                . $using:testHelpers
                Invoke-WindowsHost 'focused-1' $using:Project ($using:filters)[0] -Avalonia -Coverage:$using:PlatformCoverage
            }
            try { $second = Invoke-WindowsHost 'focused-2' $Project $filters[1] -Avalonia -Coverage:$PlatformCoverage }
            finally { $first = Receive-Job $job -Wait -AutoRemoveJob -ErrorAction Stop }
        }
        $paths = @()
        $record.partitions = foreach ($i in 0, 1) {
            $path = Join-Path $runDirectory "focused-$($i + 1).trx"
            $paths += $path
            $code = @($first, $second)[$i]
            $part = Read-Trx $path $code
            if (!$part.total -or !(Test-AssemblyCompleted $path) -or $code -ne [int]($part.failed -gt 0)) {
                throw "Incomplete Windows partition $path (exit $code)"
            }
            [ordered]@{ filter = $filters[$i]; total = $part.total; passed = $part.passed; skipped = $part.skipped; failed = $part.failed }
        }
        Merge-TestResults (Join-Path $runDirectory "$Name.trx") $paths
        $exitCode = [Math]::Max([int]$first, [int]$second)
    }
    else {
        $exitCode = Invoke-WindowsHost $Name $Project $TestFilter -Avalonia:$Avalonia -Coverage:($PlatformCoverage -and $Name -eq 'focused')
    }
    $result = Complete-TestRun $Name $exitCode $Expected {
        param($retryName, $selection)
        Invoke-WindowsHost $retryName $Project $selection -Avalonia:$Avalonia
    }
    $popups = @(Get-ApplicationPopups $testStart)
    if ($popups.Count) {
        $popups | ConvertTo-Json -Depth 3 -AsArray | Set-Content -LiteralPath (Join-Path $runDirectory "$Name-application-popups.json") -Encoding utf8
        Write-Warning "$($popups.Count) Windows application popup(s) during $Name, first at $($popups[0].time): $($popups[0].message)"
    }

    $result | Add-Member -NotePropertyName applicationPopups -NotePropertyValue $popups
    return $result
}

function Read-InventorySummary([string]$Inventory) {
    $summary = (Get-Content -LiteralPath $Inventory -Raw | ConvertFrom-Json).summary
    return [pscustomobject]@{
        findingCount = $summary.findingCount
        dependentFindingCount = $summary.dependentFindingCount
        mappingCount = $summary.mappingCount
        analyzedTypeCount = $summary.analyzedTypeCount
    }
}

function Assert-FlatpakCredentialEvidence([string]$Directory) {
    $resultsPath = Join-Path $Directory 'results.txt'
    $expected = @(
        'bundled ssh host-reject=passed trust=passed encrypted-key=passed known-host-cancel=passed'
        'legacy-store removed=passed'
        'bundled silent-probe=passed prompt-stderr=passed'
        'bundled consent-declined=passed consent-granted=passed configured-miss=passed'
        'bundled helper=passed fallback=passed builtin=passed fetch=passed forget=passed cancel=128'
        'host silent-probe=passed prompt-stderr=passed'
        'host consent-declined=passed consent-granted=passed configured-miss=passed'
        'host helper=passed fallback=passed builtin=passed fetch=passed forget=passed cancel=128'
        'no-host-permission bundled=passed builtin=passed'
        'no-portal requested-again=passed disk=unchanged')
    if (-not (Test-Path -LiteralPath $resultsPath -PathType Leaf) -or
        ((@(Get-Content -LiteralPath $resultsPath) -join '|') -cne ($expected -join '|'))) {
        throw "Incomplete Flatpak credential smoke evidence: $resultsPath"
    }
}

$legActions = @{
    'comment-proof' = {
        $log = Join-Path $runDirectory 'comment-proof-build.log'
        Assert-CleanBuild $log (Invoke-Dotnet $log (@('build', 'eng/tools/ParityFix/ParityFix.csproj') + $buildArguments))
        $proofDll = 'artifacts/Debug/bin/ParityFix/net10.0/ParityFix.dll'
        Assert-CommentOnlyProof (Join-Path $runDirectory 'comment-proof.log') (Join-Path $runDirectory 'comment-proof.json')
    }
    'winforms' = {
        $log = Join-Path $runDirectory 'winforms.log'
        Assert-CleanBuild $log (Invoke-Dotnet $log (@('build', 'GitExtensions.slnx') + $buildArguments))
    }
    'edit-build' = {
        $log = Join-Path $runDirectory 'edit-build.log'
        Assert-CleanBuild $log (Invoke-Dotnet $log (@('build', $testProject, '-p:BuildAvalonia=true') + $buildArguments))
    }
    'avalonia-build' = {
        $log = Join-Path $runDirectory 'avalonia-build.log'
        Assert-CleanBuild $log (Invoke-Dotnet $log (@('build', 'GitExtensions.Avalonia.slnx', '-p:BuildAvalonia=true') + $buildArguments))
    }
    'focused' = {
        $testFilter = if ($Level -eq 'Exit') { $wholeAssemblyFilter } else { $Filter }
        Invoke-WindowsTests 'focused' $testProject $testFilter -Expected $ExpectedCases -Avalonia
    }
    'construction' = {
        # Its own process: another fixture's initialized services can hide a constructor's bootstrap dependency.
        Invoke-WindowsTests 'construction' $testProject $constructionFilter -Avalonia
    }
    'tool-tests' = {
        $results = foreach ($project in $ToolTestProject) {
            $name = 'tool-' + [IO.Path]::GetFileNameWithoutExtension($project)
            $log = Join-Path $runDirectory "$name-build.log"
            Assert-CleanBuild $log (Invoke-Dotnet $log (@('build', $project) + $buildArguments))
            Invoke-WindowsTests $name $project 'FullyQualifiedName~.'
        }
        [pscustomobject]@{ total = ($results.total | Measure-Object -Sum).Sum; passed = ($results.passed | Measure-Object -Sum).Sum; skipped = ($results.skipped | Measure-Object -Sum).Sum; failed = 0 }
    }
    'linux-tool-tests' = {
        $results = foreach ($project in $ToolTestProject) {
            $name = 'linux-tool-' + [IO.Path]::GetFileNameWithoutExtension($project)
            $exitCode = Invoke-LinuxToolHost $name $project
            if (Select-String -LiteralPath (Join-Path $runDirectory "$name.log") -Pattern ':\s+warning\s+[A-Z]+\d+\s*:' -Quiet) {
                throw "Linux tool build has warnings in $name.log"
            }
            Complete-TestRun $name $exitCode 0 {
                param($retryName, $selection)
                Invoke-LinuxToolHost $retryName $project $selection
            }
        }
        [pscustomobject]@{ total = ($results.total | Measure-Object -Sum).Sum; passed = ($results.passed | Measure-Object -Sum).Sum; skipped = ($results.skipped | Measure-Object -Sum).Sum; failed = 0 }
    }
    'inventory' = {
        $log = Join-Path $runDirectory 'inventory-build.log'
        $project = if ($CommentOnly) { 'eng/tools/ParityInventory/ParityInventory.csproj' } else { $inventoryProject }
        Assert-CleanBuild $log (Invoke-Dotnet $log (@('build', $project) + $buildArguments))
        $tests = if ($CommentOnly) { [pscustomobject]@{} } else {
            Invoke-WindowsTests 'inventory-tests' $inventoryProject 'FullyQualifiedName~GitExtensions.ParityInventory.Tests'
        }
        $latest = Join-Path $gateRoot 'latest-inventory'
        if (Test-Path -LiteralPath $latest) {
            if ($KeepEvidence) {
                $inventoryDirectory = Get-Item -LiteralPath $latest
                $currentRunDirectory = Get-Item -LiteralPath $runDirectory
                $previousInventory = Join-Path $currentRunDirectory.FullName 'previous-inventory'
                if ($inventoryDirectory.Parent.FullName -ne $gateRoot -or
                    $currentRunDirectory.Parent.FullName -ne $gateRoot -or
                    (Test-Path -LiteralPath $previousInventory)) {
                    throw "cannot preserve the previous inventory at $previousInventory"
                }
                Move-Item -LiteralPath $inventoryDirectory.FullName -Destination $previousInventory
            } else {
                Remove-Item -LiteralPath $latest -Recurse
            }
        }
        $null = New-Item -ItemType Directory -Path $latest
        $output = Join-Path $latest 'current-inventory.json'
        $exitCode = Invoke-Dotnet (Join-Path $runDirectory 'inventory-sweep.log') @(
            $inventoryDll, 'sweep', '--portmap', 'eng/avalonia/portmap.json', '--original-root', 'src/app/GitUI',
            '--twin-root', 'src/app/GitUI.Avalonia', '--translations', 'src/app/GitUI/Translation/English.xlf',
            '--analyzed-commit', $head, '--output', $output, '--framework-adaptations', 'eng/avalonia/framework-adaptations.json')
        if ($exitCode -ne 0) { throw "inventory sweep failed (exit $exitCode); a stale or drifted adaptation also fails it" }
        & (Join-Path $PSScriptRoot 'parity-dashboard.ps1') -Inventory $output *> (Join-Path $runDirectory 'dashboard.log')
        $inventory = Read-InventorySummary $output
        $tests | Add-Member -NotePropertyName inventory -NotePropertyValue $inventory
        $tests
    }
    'linux' = {
        $hostResult = Receive-Job $linuxJob -Wait -AutoRemoveJob -ErrorAction Stop
        $exitCode = $hostResult.exitCode
        if ($PlatformCoverage -and !$exitCode) { Assert-PlatformCoverage (Join-Path $runDirectory 'linux-coverage') }
        $record.seconds = [math]::Round($hostResult.seconds)
        $log = Join-Path $runDirectory 'linux-focused.log'
        $warnings = @(Select-String -LiteralPath $log -Pattern ':\s+warning\s+[A-Z]+\d+\s*:' | Select-Object -First 1)
        if ($warnings.Count) { throw "Linux build has warnings, for example: $($warnings[0].Line.Trim())" }
        Complete-TestRun 'linux-focused' $exitCode $ExpectedCases {
            param($name, $selection)
            Invoke-LinuxHost $name $selection 'retry'
        }
    }
    'linux-inventory' = {
        $windows = Join-Path $gateRoot 'latest-inventory'
        if (-not (Test-Path -LiteralPath (Join-Path $windows 'current-inventory.json'))) { throw 'run the inventory leg first' }
        $output = Join-Path $runDirectory 'linux-inventory'
        $exitCode = Invoke-WslScript 'linux-inventory' @"
export inventory=`$(mktemp -d)
trap 'cp -a "`$inventory" "$(ConvertTo-WslPath $output)" && rm -r -- "`$inventory"' EXIT
bash '$(ConvertTo-WslPath $repo)/eng/avalonia/wsl-gate.sh' run bash -c 'dotnet build $inventoryProject -m:1 -v:minimal && dotnet $inventoryDll sweep --portmap eng/avalonia/portmap.json --original-root src/app/GitUI --twin-root src/app/GitUI.Avalonia --translations src/app/GitUI/Translation/English.xlf --analyzed-commit $head --output "`$inventory/current-inventory.json" --framework-adaptations eng/avalonia/framework-adaptations.json'
"@
        if ($exitCode -ne 0) { throw "Linux inventory failed (exit $exitCode)" }
        $difference = @(Compare-Object `
            @(Get-ChildItem -LiteralPath $windows -Recurse -File | ForEach-Object { '{0} {1}' -f [IO.Path]::GetRelativePath($windows, $_.FullName), (Get-FileHash -LiteralPath $_.FullName).Hash }) `
            @(Get-ChildItem -LiteralPath $output -Recurse -File | ForEach-Object { '{0} {1}' -f [IO.Path]::GetRelativePath($output, $_.FullName), (Get-FileHash -LiteralPath $_.FullName).Hash }))
        if ($difference.Count) { throw "Linux and Windows inventories differ in $($difference.Count) file entries" }
    }
    'windows-smoke' = {
        $smokeScript = Join-Path $PSScriptRoot 'windows-runtime-smoke.ps1'
        $evidence = Join-Path $runDirectory 'windows-smoke'
        $log = Join-Path $runDirectory 'windows-smoke.log'
        if ($PrivateRuntime) {
            $literal = { param($path) "'" + $path.Replace("'", "''") + "'" }
            $script = 'try {{ & {0} -BrowseWindow -CheckPlugins -PrivateDesktop -EvidenceDirectory {1} *> {2} }} catch {{ ($_ | Out-String) | Add-Content -LiteralPath {2}; exit 1 }}' -f
                (& $literal $smokeScript), (& $literal $evidence), (& $literal $log)
            $status = & (Join-Path $PSScriptRoot 'Invoke-PrivateDesktop.ps1') -Command ([scriptblock]::Create($script)) -TimeoutSeconds 300
            if ($status -ne 0) { throw "Private Windows runtime smoke failed (exit $status). See $log" }
        }
        else {
            & $smokeScript -BrowseWindow -CheckPlugins -EvidenceDirectory $evidence *> $log
        }
    }
    'linux-runtime' = {
        $privateLinuxRuntime = if ($PrivateRuntime) { "export GITEXTENSIONS_PRIVATE_XVFB='$PrivateLinuxXvfb'" }
        $runtimeEvidence = ConvertTo-WslPath (Join-Path $runDirectory 'linux-runtime')
        $exitCode = Invoke-WslScript 'linux-runtime' @"
export GITEXTENSIONS_RUNTIME_EVIDENCE=`$(mktemp -d)
trap 'cp -a "`$GITEXTENSIONS_RUNTIME_EVIDENCE" "$runtimeEvidence" && rm -r -- "`$GITEXTENSIONS_RUNTIME_EVIDENCE"' EXIT
$privateLinuxRuntime
bash '$(ConvertTo-WslPath $repo)/eng/avalonia/wsl-gate.sh' runtime
"@
        if ($exitCode -ne 0) { throw "Linux runtime smoke failed (exit $exitCode)" }
        foreach ($backend in 'wayland', 'x11') {
            $manifestPath = Join-Path $runDirectory "linux-runtime/$backend/smoke.json"
            if (-not (Test-Path -LiteralPath $manifestPath)) { throw "Linux runtime evidence is missing: $manifestPath" }
            $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
            if ($manifest.backend -ne $backend -or $manifest.screenshotSha256 -cnotmatch '^[0-9a-f]{64}$') {
                throw "Invalid Linux $backend runtime manifest: $manifestPath"
            }
        }
    }
    'flatpak-routes' = {
        Invoke-FlatpakRoutes $leg.TestFilter
    }
    'flatpak' = {
        $runtimeEvidence = ConvertTo-WslPath (Join-Path $runDirectory 'flatpak-smoke')
        $privateLinuxRuntime = if ($PrivateRuntime) { "export GITEXTENSIONS_PRIVATE_XVFB='$PrivateLinuxXvfb'" }
        $exitCode = Invoke-WslScript 'flatpak' @"
export GITEXTENSIONS_RUNTIME_EVIDENCE=`$(mktemp -d)
trap 'cp -a "`$GITEXTENSIONS_RUNTIME_EVIDENCE" "$runtimeEvidence" && rm -r -- "`$GITEXTENSIONS_RUNTIME_EVIDENCE"' EXIT
$privateLinuxRuntime
export GE_COLLECT_PLATFORM_COVERAGE='$([int]$PlatformCoverage.IsPresent)'
bash '$(ConvertTo-WslPath $repo)/eng/avalonia/wsl-gate.sh' flatpak
"@
        if ($exitCode -ne 0) { throw "Flatpak smoke failed (exit $exitCode)" }
        $manifestPath = Join-Path $runDirectory 'flatpak-smoke/flatpak/smoke.json'
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        if ($manifest.screenshotSha256 -cnotmatch '^[0-9a-f]{64}$') {
            throw "Invalid Flatpak runtime manifest: $manifestPath"
        }
        if ($PrivateRuntime -and $manifest.x11Fallback -cne 'passed') {
            throw "The Flatpak X11-only start was not proven: $manifestPath"
        }
        Assert-FlatpakCredentialEvidence (Join-Path $runDirectory 'flatpak-smoke/flatpak/credentials')
        Assert-ConfinedRoutes $manifest.appId
    }
}

if ($CleanOutputs) {
    foreach ($relative in 'artifacts\Debug\bin\tests', 'artifacts\Debug\bin\GitExtensions.Avalonia') {
        $target = Join-Path $repo $relative
        if (Test-Path -LiteralPath $target) {
            Remove-Item -LiteralPath $target -Recurse
            "removed $relative"
        }
    }
    "free: $(Get-FreeGb) GB"
    exit 0
}

$tree = Get-WorkTree
$head = (git rev-parse HEAD).Trim()

if ($Verify) {
    $passing = @(Get-PriorRuns | Where-Object {
        $_.status -eq 'passed' -and $_.level -in 'Batch', 'Exit' -and -not $_.partial -and
            (-not $_.commentOnly -or @($_.legs | Where-Object { $_.name -eq 'comment-proof' -and $_.status -eq 'passed' -and -not $_.reusedFrom }).Count -eq 1)
    })
    $exact = @($passing | Where-Object tree -EQ $tree)
    if ($exact.Count) {
        "verified: $($exact[0].level) run $($exact[0].id) passed for this exact tree ($tree)"
        exit 0
    }
    foreach ($run in $passing) {
        $changed = Get-ChangedPaths $run.tree $tree
        if ($null -ne $changed) {
            "NOT VERIFIED: the latest passing run $($run.id) covers another tree. Changed since then:"
            $changed | Select-Object -First 20 | ForEach-Object { "  $_" }
            'Run the Batch gate again; legs these paths cannot affect are reused.'
            exit 1
        }
    }
    'NOT VERIFIED: no passing Batch or Exit receipt exists.'
    exit 1
}

$changedSinceBase = Get-ChangedPaths $Base $tree
if ($null -eq $changedSinceBase) { throw "cannot compare against -Base $Base" }
$winFormsReasons = @($changedSinceBase | Where-Object { $_ -notmatch $cannotAffectWinForms })

$focusedFilter = if ($Level -eq 'Exit') { $wholeAssemblyFilter } else { $Filter }
$skipWinForms = if ($Level -eq 'Batch' -and -not $winFormsReasons.Count) { "none of the $($changedSinceBase.Count) changed paths can affect it" } else { $null }
$skipProduct = if ($Level -eq 'Batch' -and -not $NoReuse -and -not $Filter -and $ToolTestProject.Count -and $changedSinceBase.Count `
    -and -not @($changedSinceBase | Where-Object { $_ -notmatch $cannotAffectProduct }).Count) {
    "none of the $($changedSinceBase.Count) changed paths can affect the application tests"
} else { $null }
$legs = if ($CommentOnly) { Get-CommentOnlyLegs } else { switch ($Level) {
    'Edit' {
        @{ Name = 'edit-build'; Ignored = $anyPath }
        @{ Name = 'focused'; Ignored = $cannotAffectProduct; TestFilter = $focusedFilter }
        if ($ToolTestProject.Count) { @{ Name = 'tool-tests'; Ignored = $anyPath; TestFilter = ($ToolTestProject -join '|') } }
    }
    default {
        @{ Name = 'winforms'; Ignored = $cannotAffectWinForms; Skip = $skipWinForms }
        @{ Name = 'avalonia-build'; Ignored = $cannotAffectProduct; Skip = $skipProduct }
        @{ Name = 'focused'; Ignored = $cannotAffectProduct; TestFilter = $focusedFilter; Skip = $skipProduct }
        @{ Name = 'construction'; Ignored = $cannotAffectProduct; Skip = $skipProduct }
        if ($ToolTestProject.Count) { @{ Name = 'tool-tests'; Ignored = $anyPath; TestFilter = ($ToolTestProject -join '|') } }
        @{ Name = 'inventory'; Ignored = $cannotAffectInventory }
        @{ Name = 'linux'; Ignored = $cannotAffectProduct; TestFilter = $focusedFilter; Skip = $skipProduct }
        if ($ToolTestProject.Count) { @{ Name = 'linux-tool-tests'; Ignored = $anyPath; TestFilter = ($ToolTestProject -join '|') } }
        if ($Level -eq 'Exit') {
            @{ Name = 'linux-inventory'; Ignored = $anyPath }
            @{ Name = 'windows-smoke'; Ignored = $anyPath }
            @{ Name = 'linux-runtime'; Ignored = $anyPath }
            if ($IncludeFlatpak) { @{ Name = 'flatpak'; Ignored = $anyPath } }
        }
    }
} }
$legs = @($legs | ForEach-Object { [pscustomobject]$_ })
if ($Only) {
    $legs = @($Only | Select-Object -Unique | ForEach-Object {
        $name = $_
        $existing = @($legs | Where-Object Name -EQ $name)
        if ($existing.Count) { $existing[0] | Add-Member -NotePropertyName Skip -NotePropertyValue $null -Force -PassThru }
        elseif ($name -eq 'flatpak-routes' -and $Level -eq 'Edit' -and $Filter) {
            if ($Filter -notmatch '\AFullyQualifiedName~[\w.]+(\|FullyQualifiedName~[\w.]+)*\z') {
                throw 'Use FullyQualifiedName~method or a | separated list for focused Flatpak routes.'
            }
            [pscustomobject]@{ Name = $name; Ignored = $anyPath; TestFilter = $Filter; Skip = $null }
        }
        else { [pscustomobject]@{ Name = $name; Ignored = $anyPath; TestFilter = if ($name -in 'focused', 'linux') { $focusedFilter } else { $null }; Skip = $null } }
    })
}
$needsFilter = @($legs | Where-Object { $_.Name -in 'focused', 'linux' -and -not $_.Skip }).Count -gt 0
if ($needsFilter -and [string]::IsNullOrWhiteSpace($focusedFilter)) { throw 'This level needs -Filter with a focused dotnet test filter.' }

# Marks each leg to run, skip or reuse.
$priorRuns = Get-PriorRuns
$retryFlatpak = $null
if ($Level -eq 'Exit' -and $IncludeFlatpak -and -not $Only -and -not $NoReuse -and $env:GITEXTENSIONS_RETRY_FLATPAK_EXIT) {
    $retryFlatpak = $priorRuns | Where-Object {
        $_.id -eq $env:GITEXTENSIONS_RETRY_FLATPAK_EXIT -and $_.level -eq 'Exit' -and
        $_.status -eq 'failed' -and -not $_.partial -and -not $_.commentOnly
    } | Select-Object -First 1
    if (-not $retryFlatpak -or @($retryFlatpak.legs | Where-Object status -NE 'passed').Count -ne 1 -or
        -not @($retryFlatpak.legs | Where-Object { $_.name -eq 'flatpak' -and $_.status -eq 'failed' }).Count) {
        throw 'A Flatpak retry needs a full Exit receipt in which only the Flatpak leg failed.'
    }

    $retryChanges = Get-ChangedPaths $retryFlatpak.tree $tree
    if ($null -eq $retryChanges -or @($retryChanges | Where-Object { $_ -notmatch '^eng/avalonia/(gate\.ps1$|flatpak/)' }).Count) {
        throw 'A Flatpak retry can reuse evidence only when changes are limited to the Flatpak harness and gate.'
    }
}

foreach ($leg in $legs) {
    $leg | Add-Member -NotePropertyName Reused -NotePropertyValue $null -Force
    if (-not $leg.PSObject.Properties['Skip']) { $leg | Add-Member -NotePropertyName Skip -NotePropertyValue $null -Force }
    if (-not $leg.PSObject.Properties['TestFilter']) { $leg | Add-Member -NotePropertyName TestFilter -NotePropertyValue $null -Force }
    if ($retryFlatpak -and $leg.Name -ne 'flatpak') {
        $prior = @($retryFlatpak.legs | Where-Object { $_.name -eq $leg.Name -and $_.status -eq 'passed' -and $_.filter -eq $leg.TestFilter })
        if ($prior.Count -ne 1) { throw "The Exit retry has no matching passed $($leg.Name) leg." }
        $leg.Reused = [pscustomobject]@{ run = $retryFlatpak.id; result = $prior[0] }
        continue
    }

    if ($WindowsPartition -and $leg.Name -eq 'focused') { continue }
    if ($PlatformCoverage -and $leg.Name -in 'linux', 'focused', 'inventory') { continue }
    if ($leg.Skip -or $CommentOnly -or $NoReuse -or $Only -or $Level -ne 'Batch') { continue }
    foreach ($run in $priorRuns) {
        if ($run.commentOnly) { continue }
        $prior = @($run.legs | Where-Object { $_.name -eq $leg.Name -and $_.status -eq 'passed' -and $_.filter -eq $leg.TestFilter })
        if (-not $prior.Count) { continue }
        $changed = Get-ChangedPaths $run.tree $tree
        if ($null -eq $changed) { continue }
        if (-not @($changed | Where-Object { $_ -notmatch $leg.Ignored }).Count) {
            $leg.Reused = [pscustomobject]@{ run = $run.id; result = $prior[0] }
            break
        }
    }
}

if ($PlanOnly) {
    "plan: $Level on tree $tree, $($changedSinceBase.Count) paths changed since $Base"
    foreach ($leg in $legs) {
        $action = if ($leg.Skip) { "skip   ($($leg.Skip))" } elseif ($leg.Reused) { "reuse  (passed in $($leg.Reused.run))" } else { 'run' }
        '  {0,-16} {1}' -f $leg.Name, $action
    }
    if ($winFormsReasons.Count) { "  winforms inputs changed, for example: $($winFormsReasons[0])" }
    exit 0
}

# Guards. Disk only matters when a leg will really run.
$free = Get-FreeGb
if (@($legs | Where-Object { -not $_.Skip -and -not $_.Reused }).Count) {
    if ($free -lt $refuseBelowGb) { throw "only $free GB free; a build can fill the disk. Free space or run -CleanOutputs." }
    if ($free -lt $warnBelowGb) { Write-Warning "only $free GB free" }
}
$liveHosts = @(Get-CimInstance Win32_Process -Filter "Name='testhost.exe' OR Name='vstest.console.exe' OR Name='dotnet.exe'" |
    Where-Object { $_.CommandLine -and $_.CommandLine -match 'testhost|vstest\.console' -and $_.CommandLine -like "*$repo*" })
if ($liveHosts.Count) { throw "a test host from this repository is still running (PID $($liveHosts.ProcessId -join ', ')); a retry would look hung. Stop it first." }
if ($Level -ne 'Edit') {
    $tracked = @(git ls-files -- AGENTS.md PLAN.md CLAUDE.md port-rules)
    if ($tracked.Count) { throw "local-only documents became tracked: $($tracked -join ', ')" }
    $protected = @($changedSinceBase | Where-Object { $_ -match $readOnlyOriginals })
    if ($protected.Count -and -not $AllowProtected) { throw "read-only original sources changed: $($protected -join ', ')" }
}

$null = New-Item -ItemType Directory -Path $gateRoot -Force
$lockPath = Join-Path $gateRoot 'gate.lock'
if (Test-Path -LiteralPath $lockPath) {
    $owner = (Get-Content -LiteralPath $lockPath -Raw).Trim()
    if ($owner -and (Get-Process -Id $owner -ErrorAction SilentlyContinue)) { throw "another gate is running (PID $owner)." }
    Remove-Item -LiteralPath $lockPath
}
$lock = [IO.File]::Open($lockPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
$lockBytes = [Text.Encoding]::ASCII.GetBytes("$PID")
$lock.Write($lockBytes, 0, $lockBytes.Length)
$lock.Flush()

$id = '{0}-{1}' -f (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss'), $Level.ToLowerInvariant()
$runDirectory = Join-Path $gateRoot $id
$null = New-Item -ItemType Directory -Path $runDirectory
$started = Get-Date
$timer = [Diagnostics.Stopwatch]::StartNew()
$records = [Collections.Generic.List[object]]::new()
$status = 'passed'
$oldFailFast = $env:GITEXTENSIONS_DEBUG_FAIL_FAST
$env:GITEXTENSIONS_DEBUG_FAIL_FAST = '1'

$linuxJob = $null
try {
    if ($legs | Where-Object { $_.Name -eq 'linux' -and !$_.Skip -and !$_.Reused }) {
        $linuxStart = $timer.Elapsed
        $linuxJob = Start-Job -WorkingDirectory $repo -ScriptBlock {
            $ErrorActionPreference = 'Stop'
            $repo = $using:repo
            $runDirectory = $using:runDirectory
            . $using:testHelpers
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $code = Invoke-LinuxHost 'linux-focused' $using:focusedFilter 'gate' -Coverage:$using:PlatformCoverage
            [pscustomobject]@{ exitCode = $code; seconds = $clock.Elapsed.TotalSeconds }
        }
        '[start] Linux build and tests'
    }
    foreach ($leg in $legs) {
        $record = [ordered]@{ name = $leg.Name; filter = $leg.TestFilter; status = ''; seconds = 0 }
        if ($status -ne 'passed' -and !($leg.Name -eq 'linux' -and $linuxJob)) {
            $record.status = 'notRun'
        }
        elseif ($leg.Skip) {
            $record.status = 'skipped'
            $record.reason = $leg.Skip
            '[skip] {0,-16} {1}' -f $leg.Name, $leg.Skip
        }
        elseif ($leg.Reused) {
            $record.status = 'passed'
            $record.reusedFrom = $leg.Reused.run
            foreach ($key in 'total', 'passed', 'skipped', 'failed', 'inventory', 'applicationPopups', 'retries', 'partitions') {
                if ($leg.Reused.result.PSObject.Properties[$key]) { $record[$key] = $leg.Reused.result.$key }
            }
            '[reuse] {0,-15} passed in {1}' -f $leg.Name, $leg.Reused.run
        }
        else {
            $legStart = if ($leg.Name -eq 'linux') { $linuxStart } else { $timer.Elapsed }
            try {
                $result = & $legActions[$leg.Name] | Select-Object -Last 1
                if ($result -and $result.PSObject.Properties['total']) {
                    foreach ($key in 'total', 'passed', 'skipped', 'failed') { $record[$key] = $result.$key }
                }
                if ($result -and $result.PSObject.Properties['inventory']) { $record.inventory = $result.inventory }
                if ($result -and $result.PSObject.Properties['applicationPopups'] -and $result.applicationPopups.Count) { $record.applicationPopups = $result.applicationPopups }
                $record.status = 'passed'
            }
            catch {
                $record.status = 'failed'
                $record.error = "$_"
                $status = 'failed'
            }
            if (!$record.seconds -or $record.retries) {
                $record.seconds = [math]::Round(($timer.Elapsed - $legStart).TotalSeconds)
            }
            $detail = if ($record.Contains('total')) { "$($record.passed) passed, $($record.skipped) skipped" } else { '' }
            if ($record.Contains('inventory')) { $detail += ", inventory $($record.inventory.findingCount)+$($record.inventory.dependentFindingCount)" }
            if ($record.status -eq 'failed') { $detail = $record.error }
            '[{0}] {1,-16} {2,5}s  {3}' -f $(if ($record.status -eq 'passed') { 'ok' } else { 'FAIL' }), $leg.Name, $record.seconds, $detail
        }
        $records.Add([pscustomobject]$record)
    }

    $notRun = @('native captures and paired comparison', 'manual side-by-side walk', 'IDE preview')
    if (-not @($records | Where-Object { $_.name -eq 'flatpak' -and $_.status -eq 'passed' }).Count) {
        $notRun += 'passing Flatpak smoke (use -IncludeFlatpak on an Exit gate)'
    }
    if ($CommentOnly) { $notRun += 'all test legs and Linux: comment-only mode requires proof, Windows build and inventory instead' }
    if ($Level -ne 'Exit') { $notRun += @('runtime smokes', 'Linux inventory comparison') }
    foreach ($assemblyLeg in @(@{ Name = 'focused'; Platform = 'Windows'; Trx = 'focused.trx' }, @{ Name = 'linux'; Platform = 'Linux'; Trx = 'linux-focused.trx' })) {
        $wholeAssemblyRan = @($records | Where-Object {
            $_.name -eq $assemblyLeg.Name -and $_.filter -eq $wholeAssemblyFilter -and
                ($_.status -eq 'passed' -or
                    ($_.status -eq 'failed' -and (Test-AssemblyCompleted (Join-Path $runDirectory $assemblyLeg.Trx))))
        }).Count -gt 0
        if (-not $wholeAssemblyRan) { $notRun += "$($assemblyLeg.Platform) whole test assembly" }
    }
    if ((Get-WorkTree) -ne $tree) {
        $status = 'failed'
        Write-Warning 'The working tree changed during the gate; this receipt cannot verify the final tree.'
    }
    $receipt = [pscustomobject]@{
        schema = 1
        id = $id
        level = $Level
        platformCoverage = [bool]$PlatformCoverage
        serialWindowsPartitions = [bool]$SerialWindowsPartitions
        commentOnly = [bool]$CommentOnly
        partial = [bool]$Only
        status = $status
        head = $head
        tree = $tree
        base = $Base
        filter = $Filter
        toolTestProjects = $ToolTestProject
        changedPaths = $changedSinceBase.Count
        startedUtc = $started.ToUniversalTime().ToString('o')
        seconds = [math]::Round($timer.Elapsed.TotalSeconds)
        freeGb = Get-FreeGb
        legs = $records
        notRun = $notRun
    }
    $receiptPath = Join-Path $runDirectory 'receipt.json'
    $receipt | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $receiptPath -Encoding utf8
    if ($PlatformCoverage -and $status -eq 'passed' -and !$Only -and $Level -ne 'Edit' -and !$retryFlatpak -and !$skipProduct -and !$CommentOnly) {
        try {
            $relative = "eng/avalonia/parity-evidence/gates/$id"
            $composition = "$relative/platform-composition.json"
            dotnet $inventoryDll compose --repository . --ledger eng/avalonia/parity-ledger.json --families eng/avalonia/control-families.json `
                --inventory eng/avalonia/parity-evidence/gates/latest-inventory/current-inventory.json --report $composition
            if ($LASTEXITCODE) { throw 'Platform composition failed.' }
            python eng/avalonia/platform-coverage.py $composition "$relative/receipt.json" "$relative/platform-summary.json"
            if ($LASTEXITCODE) { throw 'Platform coverage summary failed.' }
        }
        catch {
            $status = $receipt.status = 'failed'
            $receipt | Add-Member -NotePropertyName coverageError -NotePropertyValue "$_"
            Write-Warning "$_"
        }
        $receipt.seconds = [math]::Round($timer.Elapsed.TotalSeconds)
        $receipt | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $receiptPath -Encoding utf8
    }
    if (!$retryFlatpak) { Complete-GateCoverage $runDirectory }

    # Receipts and retained evidence stay forever; prune old successful logs/results.
    if (!$KeepEvidence) {
        Remove-ExpiredGateLogs $gateRoot $keepPassingLogs
    }
}
finally {
    if ($linuxJob -and (Get-Job -Id $linuxJob.Id -ErrorAction SilentlyContinue)) {
        $null = $linuxJob | Wait-Job | Remove-Job
    }
    $env:GITEXTENSIONS_DEBUG_FAIL_FAST = $oldFailFast
    $lock.Dispose()
    Remove-Item -LiteralPath $lockPath -ErrorAction SilentlyContinue
}

$total = [math]::Round($timer.Elapsed.TotalMinutes, 1)
"$($status.ToUpperInvariant()) $Level tree $tree in $total min, $(Get-FreeGb) GB free; receipt: eng/avalonia/parity-evidence/gates/$id/receipt.json"
if ($status -ne 'passed') { exit 1 }
