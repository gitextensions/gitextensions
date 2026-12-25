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
    $ssh = 'bundled ssh host-reject=passed trust=passed encrypted-key=passed known-host-cancel=passed'
    $legacy = 'legacy-store removed=passed'
    $bundled = 'bundled helper=passed fallback=passed builtin=passed fetch=passed forget=passed cancel=128'
    $hostGit = 'host helper=passed fallback=passed builtin=passed fetch=passed forget=passed cancel=128'
    $denied = 'no-host-permission bundled=passed builtin=passed'
    $noPortal = 'no-portal requested-again=passed disk=unchanged'
    $consent = 'consent-declined=passed consent-granted=passed configured-miss=passed'
    $probe = 'silent-probe=passed prompt-stderr=passed'
    $both = @($ssh, $legacy, "bundled $probe", "bundled $consent", $bundled, "host $probe", "host $consent", $hostGit, $denied, $noPortal)
    $cases = @(
        @{ Name = 'missing'; Pass = $false }
        @{ Name = 'empty'; Lines = @(); Pass = $false }
        @{ Name = 'bundled only'; Lines = @($ssh, $legacy, $bundled); Pass = $false }
        @{ Name = 'host cancellation failed'; Lines = ($both -replace '^host helper=(.*)cancel=128$', 'host helper=$1cancel=0'); Pass = $false }
        @{ Name = 'previous evidence without the built-in storage'; Lines = @('bundled helper=passed askpass=passed cancel=128', 'host helper=passed askpass=passed cancel=128'); Pass = $false }
        @{ Name = 'no-portal case missing'; Lines = ($both -ne $noPortal); Pass = $false }
        @{ Name = 'SSH proof missing'; Lines = ($both -ne $ssh); Pass = $false }
        @{ Name = 'host consent missing'; Lines = ($both -ne "host $consent"); Pass = $false }
        @{ Name = 'silent probe missing'; Lines = ($both -ne "bundled $probe"); Pass = $false }
        @{ Name = 'both Git modes, both stores, no permission and no portal passed'; Lines = $both; Pass = $true }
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
