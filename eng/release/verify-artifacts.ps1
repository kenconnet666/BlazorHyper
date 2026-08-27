[CmdletBinding()]
param(
    [string]$RuntimeIdentifier = 'win-x64',
    [switch]$NoBuild,
    [switch]$KeepArtifacts
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$artifactsRoot = [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts\release'))
$runRoot = [System.IO.Path]::GetFullPath((Join-Path $artifactsRoot ([Guid]::NewGuid().ToString('n'))))
$packagesRoot = Join-Path $runRoot 'packages'
$publishRoot = Join-Path $runRoot 'publish'
$trimmedRoot = Join-Path $runRoot 'trimmed'
$applicationProject = Join-Path $repositoryRoot 'apps\web\BlazorHyper.Web\BlazorHyper.Web.csproj'
$solutionPath = Join-Path $repositoryRoot 'BlazorHyper.slnx'
$packageProjects = @(
    'packages\agent\ZFramework.Observability\ZFramework.Observability.csproj',
    'packages\agent\ZFramework.DevTools\ZFramework.DevTools.csproj',
    'packages\kernel\ZFramework.Abstractions\ZFramework.Abstractions.csproj',
    'packages\kernel\ZFramework.Plugins\ZFramework.Plugins.csproj',
    'packages\providers\ZFramework.Cluster\ZFramework.Cluster.csproj',
    'packages\providers\ZFramework.Redis\ZFramework.Redis.csproj',
    'packages\providers\ZFramework.Postgres\ZFramework.Postgres.csproj',
    'packages\tooling\ZFramework.Cli\ZFramework.Cli.csproj',
    'packages\tooling\ZFramework.Tooling\ZFramework.Tooling.csproj',
    'packages\web\ZFramework.Web\ZFramework.Web.csproj',
    'packages\web\ZFramework.Web.DevServer\ZFramework.Web.DevServer.csproj',
    'ui\Zui\Zui.csproj',
    'ui\Zui.Components\Zui.Components.csproj',
    'ui\Zui.Generators\Zui.Generators.csproj'
)

$succeeded = $false
New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
Push-Location $repositoryRoot
try {
    if (!$NoBuild) {
        dotnet restore $solutionPath
        if ($LASTEXITCODE -ne 0) { throw 'Release restore failed.' }
        dotnet build $solutionPath -c Release --no-restore
        if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
    }

    foreach ($project in $packageProjects) {
        dotnet pack (Join-Path $repositoryRoot $project) -c Release --no-build --no-restore `
            -o $packagesRoot --verbosity minimal
        if ($LASTEXITCODE -ne 0) { throw "NuGet pack failed for '$project'." }
    }
    $packageCount = @(Get-ChildItem -LiteralPath $packagesRoot -Filter '*.nupkg' -File).Count
    if ($packageCount -ne $packageProjects.Count) {
        throw "Expected $($packageProjects.Count) NuGet packages, found $packageCount."
    }

    dotnet publish $applicationProject -c Release --no-build --no-restore -o $publishRoot
    if ($LASTEXITCODE -ne 0) { throw 'Framework-dependent publish failed.' }

    dotnet restore $applicationProject -r $RuntimeIdentifier
    if ($LASTEXITCODE -ne 0) { throw 'Runtime-specific restore failed.' }
    dotnet publish $applicationProject -c Release -r $RuntimeIdentifier --self-contained true `
        --no-restore -p:PublishTrimmed=true -p:TrimMode=partial `
        -p:BuildProjectReferences=false -o $trimmedRoot
    if ($LASTEXITCODE -ne 0) { throw 'Trimmed self-contained publish failed.' }

    $applicationDll = Join-Path $trimmedRoot 'BlazorHyper.Web.dll'
    $applicationExe = Join-Path $trimmedRoot 'BlazorHyper.Web.exe'
    if (!(Test-Path -LiteralPath $applicationDll) || !(Test-Path -LiteralPath $applicationExe)) {
        throw 'Trimmed publish is missing the application entry point.'
    }

    $listener = [System.Net.Sockets.TcpListener]::new(
        [System.Net.IPAddress]::Loopback,
        0)
    $listener.Start()
    $port = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    $listener.Stop()
    $oldEnvironment = $env:ASPNETCORE_ENVIRONMENT
    $oldUrls = $env:ASPNETCORE_URLS
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$port"
    $stdout = Join-Path $runRoot 'smoke.stdout.log'
    $stderr = Join-Path $runRoot 'smoke.stderr.log'
    $applicationProcess = $null
    try {
        $applicationProcess = Start-Process -FilePath $applicationExe `
            -WorkingDirectory $trimmedRoot -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
        $response = $null
        do {
            if ($applicationProcess.HasExited) {
                throw "Trimmed application exited during startup with code $($applicationProcess.ExitCode)."
            }
            try {
                $response = Invoke-WebRequest "http://127.0.0.1:$port/" `
                    -SkipHttpErrorCheck -TimeoutSec 2
            }
            catch {
                Start-Sleep -Milliseconds 200
            }
        }
        while ($null -eq $response -and [DateTimeOffset]::UtcNow -lt $deadline)

        if ($null -eq $response -or $response.StatusCode -ne 200) {
            throw 'Trimmed application did not return HTTP 200 within 30 seconds.'
        }
        $policy = $response.Headers['Content-Security-Policy'] -join ''
        if ($policy -notmatch "frame-ancestors 'none'" -or
            $policy -notmatch "style-src 'self' 'nonce-") {
            throw 'Trimmed application did not return the production CSP.'
        }
        $mcp = Invoke-WebRequest "http://127.0.0.1:$port/mcp" -Method Post `
            -ContentType 'application/json' -Body '{}' -SkipHttpErrorCheck
        if ($mcp.StatusCode -eq 200) {
            throw 'Trimmed Production application exposed the development MCP endpoint.'
        }
    }
    finally {
        if ($null -ne $applicationProcess -and !$applicationProcess.HasExited) {
            Stop-Process -Id $applicationProcess.Id
            Wait-Process -Id $applicationProcess.Id -ErrorAction SilentlyContinue
        }
        $env:ASPNETCORE_ENVIRONMENT = $oldEnvironment
        $env:ASPNETCORE_URLS = $oldUrls
    }

    $publishBytes = (Get-ChildItem -LiteralPath $publishRoot -Recurse -File |
        Measure-Object Length -Sum).Sum
    $trimmedBytes = (Get-ChildItem -LiteralPath $trimmedRoot -Recurse -File |
        Measure-Object Length -Sum).Sum
    Write-Host "PASS packages=$packageCount publishBytes=$publishBytes trimmedBytes=$trimmedBytes rid=$RuntimeIdentifier"
    $succeeded = $true
}
finally {
    Pop-Location
    if ($succeeded -and !$KeepArtifacts) {
        $expectedPrefix = $artifactsRoot.TrimEnd(
            [System.IO.Path]::DirectorySeparatorChar,
            [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
        if (!$runRoot.StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean release path outside '$artifactsRoot'."
        }
        Remove-Item -LiteralPath $runRoot -Recurse -Force
        Write-Host "CLEANED $runRoot"
    }
    elseif (!$succeeded) {
        Write-Warning "Release failure artifacts retained at '$runRoot'."
    }
}
