[CmdletBinding()]
param(
    [switch]$Security,
    [switch]$Providers,
    [switch]$Performance,
    [switch]$ReleaseArtifacts
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$solutionPath = Join-Path $repositoryRoot 'BlazorHyper.slnx'

Push-Location $repositoryRoot
try {
    dotnet restore $solutionPath
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }

    dotnet build $solutionPath -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }

    dotnet test --solution $solutionPath -c Release --no-build --no-progress
    if ($LASTEXITCODE -ne 0) { throw 'Test suite failed.' }

    node --check .\ui\Zui\wwwroot\zui-css.js
    if ($LASTEXITCODE -ne 0) { throw 'zui-css.js syntax check failed.' }
    node --check .\ui\Zui\wwwroot\zui-behaviors.js
    if ($LASTEXITCODE -ne 0) { throw 'zui-behaviors.js syntax check failed.' }
    node --check .\packages\web\ZFramework.Web.DevServer\wwwroot\blazorhyper-dev-bootstrap.js
    if ($LASTEXITCODE -ne 0) { throw 'blazorhyper-dev-bootstrap.js syntax check failed.' }

    if ($Performance) {
        .\eng\performance\run-baseline.ps1 -NoBuild
        if ($LASTEXITCODE -ne 0) { throw 'Performance baseline failed.' }
    }

    if ($ReleaseArtifacts) {
        .\eng\release\verify-artifacts.ps1 -NoBuild
        if ($LASTEXITCODE -ne 0) { throw 'Release artifact verification failed.' }
    }

    if ($Providers) {
        .\eng\environment\run-provider-tests.ps1
        if ($LASTEXITCODE -ne 0) { throw 'Live provider acceptance failed.' }
    }

    if ($Security) {
        dotnet list $solutionPath package --vulnerable --include-transitive
        if ($LASTEXITCODE -ne 0) { throw 'NuGet vulnerability audit failed.' }
        gitleaks git --redact --no-banner .
        if ($LASTEXITCODE -ne 0) { throw 'Gitleaks found a secret or failed.' }
        trivy fs --scanners vuln,secret,misconfig --severity HIGH,CRITICAL --exit-code 1 `
            --skip-dirs '**/bin' --skip-dirs '**/obj' --skip-dirs '.git' `
            --skip-dirs 'artifacts' --skip-dirs 'TestResults' `
            --no-progress --skip-version-check .
        if ($LASTEXITCODE -ne 0) { throw 'Trivy found a high/critical issue or failed.' }
    }
}
finally {
    Pop-Location
}
