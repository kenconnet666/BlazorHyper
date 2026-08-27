[CmdletBinding()]
param(
    [string]$Distro = 'Debian',
    [Parameter(Mandatory)]
    [string]$ProjectName
)

$ErrorActionPreference = 'Stop'
if ($ProjectName -notmatch '^[a-z0-9][a-z0-9_-]{2,62}$') {
    throw 'ProjectName must be a lower-case Docker Compose project token.'
}

$composeWindows = Join-Path $PSScriptRoot 'compose.integration.yml'
$composeFullPath = [IO.Path]::GetFullPath($composeWindows)
if ($composeFullPath.Length -lt 4 -or $composeFullPath[1] -ne ':') {
    throw 'The Compose file must be located on a Windows drive mounted by WSL.'
}
$composeLinux = "/mnt/$($composeFullPath[0].ToString().ToLowerInvariant())/" +
    $composeFullPath.Substring(3).Replace('\', '/')
& wsl.exe -d $Distro -- docker info --format 'server={{.ServerVersion}} storage={{.Driver}} cgroup={{.CgroupVersion}}'
if ($LASTEXITCODE -ne 0) { throw "Docker is not reachable in WSL distro '$Distro'." }
& wsl.exe -d $Distro -- docker compose -p $ProjectName -f $composeLinux ps
if ($LASTEXITCODE -ne 0) { throw "Could not inspect Compose project '$ProjectName'." }
