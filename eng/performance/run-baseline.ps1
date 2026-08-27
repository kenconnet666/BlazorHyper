[CmdletBinding()]
param(
    [string]$OutputPath,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$projectPath = Join-Path $repositoryRoot 'tests\performance\BlazorHyper.Performance\BlazorHyper.Performance.csproj'
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $repositoryRoot 'artifacts\performance\baseline.json'
}
else {
    $OutputPath = [System.IO.Path]::GetFullPath($OutputPath)
}

$arguments = @('run', '--project', $projectPath, '-c', 'Release')
if ($NoBuild) {
    $arguments += '--no-build'
}
$arguments += @('--', '--output', $OutputPath)

Push-Location $repositoryRoot
try {
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Performance baseline failed.' }
}
finally {
    Pop-Location
}
