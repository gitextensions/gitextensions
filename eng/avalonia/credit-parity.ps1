# parity-scaffolding: Applies view audits, native reviews and runtime evidence to the parity ledger.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [string]$FamilyEvidence = 'eng/avalonia/control-families.json',
    [string]$PlatformReceipt,
    [string]$ViewReceipt,
    [string]$NativeReview,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
Push-Location -LiteralPath $repo
try {
    $directory = (New-Item -ItemType Directory -Path $Output -Force).FullName
    $inventory = Join-Path $directory 'inventory/current-inventory.json'
    $report = Join-Path $directory 'composition.json'
    $tool = 'artifacts/Debug/bin/ParityInventory/net10.0/ParityInventory.dll'

    dotnet build eng/tools/ParityInventory/ParityInventory.csproj
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the composition tool.' }

    $revision = & git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw 'The current application revision could not be resolved.' }

    $sweep = @('sweep', '--portmap', 'eng/avalonia/portmap.json',
        '--original-root', 'src/app/GitUI', '--twin-root', 'src/app/GitUI.Avalonia',
        '--translations', 'src/app/GitUI/Translation/English.xlf',
        '--framework-adaptations', 'eng/avalonia/framework-adaptations.json',
        '--analyzed-commit', $revision.Trim(), '--output', $inventory)
    dotnet $tool @sweep
    if ($LASTEXITCODE -ne 0) { throw 'Could not inventory the current source tree.' }

    $arguments = @('compose', '--repository', $repo, '--ledger', 'eng/avalonia/parity-ledger.json',
        '--inventory', $inventory, '--families', $FamilyEvidence, '--report', $report)
    if ($PlatformReceipt) { $arguments += @('--platform-receipt', $PlatformReceipt) }
    if ($ViewReceipt) { $arguments += @('--view-receipt', $ViewReceipt) }
    if ($NativeReview) { $arguments += @('--native-review', $NativeReview) }
    if ($Apply) { $arguments += '--apply' }
    dotnet $tool @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Could not evaluate composition evidence.' }
} finally {
    Pop-Location
}
