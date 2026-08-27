[CmdletBinding()]
param(
    [string]$Distro = 'Debian',
    [string]$ProjectName = "blazorhyper-it-$PID",
    [ValidateRange(1024, 65535)]
    [int]$PostgresPort = 55432,
    [ValidateRange(1024, 65535)]
    [int]$RedisPort = 56379
)

$ErrorActionPreference = 'Stop'
if ($ProjectName -notmatch '^[a-z0-9][a-z0-9_-]{2,62}$') {
    throw 'ProjectName must be a lower-case Docker Compose project token.'
}

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$composeWindows = Join-Path $PSScriptRoot 'compose.integration.yml'
$composeFullPath = [IO.Path]::GetFullPath($composeWindows)
if ($composeFullPath.Length -lt 4 -or $composeFullPath[1] -ne ':') {
    throw 'The Compose file must be located on a Windows drive mounted by WSL.'
}
$composeLinux = "/mnt/$($composeFullPath[0].ToString().ToLowerInvariant())/" +
    $composeFullPath.Substring(3).Replace('\', '/')
Add-Type -Path (Join-Path $PSScriptRoot 'WslTcpProxy.cs')

foreach ($port in @($PostgresPort, $RedisPort)) {
    if ($port -gt 64535) { throw "Port $port is too high for the isolated WSL relay offset." }
    if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
        throw "Port $port is already listening; choose an isolated provider-test port."
    }
}
$wslPostgresPort = $PostgresPort + 1000
$wslRedisPort = $RedisPort + 1000

$previousRedis = $env:BLAZORHYPER_REDIS_TEST
$previousPostgres = $env:BLAZORHYPER_POSTGRES_TEST
$succeeded = $false
$postgresProxy = $null
$redisProxy = $null
$failureLog = Join-Path $repositoryRoot "artifacts\integration\$ProjectName.log"

function Invoke-Compose {
    param([Parameter(ValueFromRemainingArguments)][string[]]$Arguments)

    $environmentArguments = @(
        "BLAZORHYPER_POSTGRES_PORT=$wslPostgresPort",
        "BLAZORHYPER_REDIS_PORT=$wslRedisPort"
    )
    & wsl.exe -d $Distro -- env @environmentArguments docker compose -p $ProjectName -f $composeLinux @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Docker Compose failed: $($Arguments -join ' ')"
    }
}

Push-Location $repositoryRoot
try {
    Invoke-Compose up -d --wait --wait-timeout 90
    $postgresProxy = [BlazorHyper.Environment.WslTcpProxy]::new(
        $Distro, $PostgresPort, $wslPostgresPort)
    $redisProxy = [BlazorHyper.Environment.WslTcpProxy]::new(
        $Distro, $RedisPort, $wslRedisPort)
    $postgresProxy.Start()
    $redisProxy.Start()
    $env:BLAZORHYPER_REDIS_TEST =
        "127.0.0.1:$RedisPort,abortConnect=false,allowAdmin=true,connectTimeout=5000,syncTimeout=5000"
    $env:BLAZORHYPER_POSTGRES_TEST =
        "Host=127.0.0.1;Port=$PostgresPort;Database=blazorhyper_test;Username=blazorhyper;Password=blazorhyper_test_only;Timeout=5;Command Timeout=15"

    dotnet test .\tests\integration\ZFramework.Redis.Tests\ZFramework.Redis.Tests.csproj -c Debug --no-restore --nologo --no-progress
    if ($LASTEXITCODE -ne 0) { throw 'Live Redis integration test failed.' }

    dotnet test .\tests\integration\ZFramework.Postgres.Tests\ZFramework.Postgres.Tests.csproj -c Debug --no-restore --nologo --no-progress
    if ($LASTEXITCODE -ne 0) { throw 'Live PostgreSQL integration test failed.' }

    $succeeded = $true
}
catch {
    $failureDirectory = Split-Path -Parent $failureLog
    New-Item -ItemType Directory -Path $failureDirectory -Force | Out-Null
    $environmentArguments = @(
        "BLAZORHYPER_POSTGRES_PORT=$wslPostgresPort",
        "BLAZORHYPER_REDIS_PORT=$wslRedisPort"
    )
    & wsl.exe -d $Distro -- env @environmentArguments docker compose -p $ProjectName -f $composeLinux logs --no-color 2>&1 |
        Set-Content -LiteralPath $failureLog
    throw
}
finally {
    try {
        if ($redisProxy) {
            $null = $redisProxy.DisposeAsync().AsTask().GetAwaiter().GetResult()
        }
        if ($postgresProxy) {
            $null = $postgresProxy.DisposeAsync().AsTask().GetAwaiter().GetResult()
        }
        Invoke-Compose down --volumes --remove-orphans --timeout 10
    }
    finally {
        $env:BLAZORHYPER_REDIS_TEST = $previousRedis
        $env:BLAZORHYPER_POSTGRES_TEST = $previousPostgres
        Pop-Location
    }
}

if ($succeeded) {
    Write-Host "Live provider acceptance passed for Compose project '$ProjectName'."
}
