$ErrorActionPreference = 'Stop'

# parity-scaffolding: exercises the receipt guard without building or launching Flatpak.
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot 'gate.ps1'), [ref]$tokens, [ref]$errors)
if ($errors) {
    throw "gate.ps1 has parse errors: $errors"
}

$guard = $ast.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
        $node.Name -eq 'Assert-FlatpakCredentialEvidence'
    }, $false)
if (-not $guard) {
    throw 'The Flatpak credential evidence guard is missing.'
}
. ([scriptblock]::Create($guard.Extent.Text))

$root = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "gitextensions-credentials-$([guid]::NewGuid().ToString('N'))")).FullName
try {
    $bundled = 'bundled helper=passed askpass=passed cancel=128'
    $hostGit = 'host helper=passed askpass=passed cancel=128'
    $cases = @(
        @{ Name = 'missing'; Pass = $false }
        @{ Name = 'empty'; Lines = @(); Pass = $false }
        @{ Name = 'bundled only'; Lines = @($bundled); Pass = $false }
        @{ Name = 'host cancellation failed'; Lines = @($bundled, 'host helper=passed askpass=passed cancel=0'); Pass = $false }
        @{ Name = 'helper and askpass passed for both Git modes'; Lines = @($bundled, $hostGit); Pass = $true }
    )
    foreach ($case in $cases) {
        $path = Join-Path $root 'results.txt'
        if ($case.ContainsKey('Lines')) {
            [IO.File]::WriteAllLines($path, [string[]]$case.Lines)
        }
        $passed = $true
        try {
            Assert-FlatpakCredentialEvidence $root
        } catch {
            if ($_.Exception.Message -notlike 'Incomplete Flatpak credential smoke evidence:*') { throw }
            $passed = $false
        }
        if ($passed -ne $case.Pass) {
            throw "Wrong verification result for $($case.Name)."
        }
        Write-Output "PASS $($case.Name)"
    }
} finally {
    $path = Join-Path $root 'results.txt'
    if (Test-Path -LiteralPath $path) {
        Remove-Item -LiteralPath $path
    }
    Remove-Item -LiteralPath $root
}
