param(
    [Parameter(Mandatory = $true)]
    [string] $PublishDirectory,

    [string] $Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$publishRoot = [System.IO.Path]::GetFullPath($PublishDirectory)
$project = Join-Path $PSScriptRoot 'Stage-MaintainerPublish.proj'
dotnet msbuild $project -nologo "-p:PublishDirectory=$publishRoot" "-p:Configuration=$Configuration"
if ($LASTEXITCODE -ne 0)
{
    throw "Failed to stage the portable plugins in $publishRoot."
}
