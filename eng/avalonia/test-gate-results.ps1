#Requires -Version 7.0
# parity-scaffolding: Exercise sharding and retries without starting a test host.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'gate-tests.ps1')
$runDirectory = [IO.Directory]::CreateTempSubdirectory('ge-gate-tests-').FullName

function Write-Case([string]$Name, [string]$Id, [string]$Outcome, [string]$Message = '', [string]$Summary = 'Completed') {
    $case = 'check(True)'
    $xml = @"
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Times finish="2026-01-01"/>
  <Results><UnitTestResult testId="$Id" testName="$case" outcome="$Outcome"><Output><ErrorInfo><Message>$Message</Message></ErrorInfo></Output></UnitTestResult></Results>
  <TestDefinitions><UnitTest id="$Id"><TestMethod className="Tests.$Id" name="$case"/></UnitTest></TestDefinitions>
  <TestEntries><TestEntry testId="$Id"/></TestEntries>
  <ResultSummary outcome="$Summary"><Counters total="1" executed="1" passed="0" failed="0"/></ResultSummary>
</TestRun>
"@
    [IO.File]::WriteAllText((Join-Path $runDirectory "$Name.trx"), $xml)
}

try {
    $record = [ordered]@{}
    Write-Case one A Passed
    Write-Case two B Failed 'System.TimeoutException : deadline exceeded'
    $paths = @("$runDirectory/one.trx", "$runDirectory/two.trx")
    $trx = Join-Path $runDirectory 'combined.trx'
    Merge-TestResults $trx $paths
    $result = Complete-TestRun combined 1 2 {
        param($name, $filter)
        if ($filter -cne 'FullyQualifiedName=Tests.B.check\(True\)') { throw "Wrong selection: $filter" }
        Write-Case $name B Passed
        return 0
    }
    if ($result.passed -ne 2 -or $record.retries.Count -ne 1 -or
        $record.retries[0].first.failed -ne 1 -or $record.retries[0].second.passed -ne 1) {
        throw 'Missing original or second result.'
    }
    try {
        Merge-TestResults $trx @($paths[0], $paths[0])
        throw 'Overlap accepted.'
    }
    catch { if ($_ -notmatch 'Overlapping partition') { throw } }

    foreach ($outcome in 'Failed', 'NotExecuted') {
        $record = [ordered]@{}
        Write-Case original B Failed 'System.TimeoutException : deadline exceeded'
        try {
            Complete-TestRun original 1 1 {
                param($name, $filter)
                Write-Case $name B $outcome
                return [int]($outcome -eq 'Failed')
            }
            throw 'An unsuccessful retry passed.'
        }
        catch { if ($_ -notmatch '1 failed|Unexpected retry result') { throw } }
        if ($record.retries.Count -ne 1 -or !$record.retries[0].second) { throw 'Missing unsuccessful retry.' }
    }
    foreach ($message in 'Expected 2 but found 1', 'Stack overflow.', 'Timed out. Test host process crashed', 'Test Run Aborted.', '') {
        Write-Case blocked A Failed $message
        try {
            Get-TimeoutSelection "$runDirectory/blocked.trx"
            throw 'A serial host accepted a non-timeout failure.'
        }
        catch { if ($_ -notmatch 'Non-timeout failure') { throw } }
        Merge-TestResults $trx @("$runDirectory/blocked.trx", $paths[1])
        try {
            Complete-TestRun combined 1 2 { throw 'Unexpected retry.' }
            throw 'Accepted a non-timeout failure.'
        }
        catch { if ($_ -notmatch 'Non-timeout failure') { throw } }
    }
    Write-Case aborted A Passed '' Aborted
    try {
        Complete-TestRun aborted 0 1 { throw 'Unexpected retry.' }
        throw 'Accepted an aborted host.'
    }
    catch { if ($_ -notmatch 'Incomplete test run') { throw } }
    'PASS: complementary hosts, overlap rejection, exact retry, failure and skip handling.'
}
finally {
    if ([IO.Path]::GetDirectoryName($runDirectory) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($runDirectory) -like 'ge-gate-tests-*') {
        Remove-Item -LiteralPath $runDirectory -Recurse
    }
}
