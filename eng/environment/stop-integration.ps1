[CmdletBinding()]
param(
    [string]$Distro = 'Debian',
    [Parameter(Mandatory)]
    [string]$ProjectName
)

$ErrorActionPreference = 'Stop'
if ($ProjectName -notmatch '^blazorhyper-[a-z0-9_-]{2,52}$') {
    throw 'Refusing to stop a Compose project not explicitly owned by BlazorHyper.'
}

$composeWindows = Join-Path $PSScriptRoot 'compose.integration.yml'
$composeFullPath = [IO.Path]::GetFullPath($composeWindows)
if ($composeFullPath.Length -lt 4 -or $composeFullPath[1] -ne ':') {
    throw 'The Compose file must be located on a Windows drive mounted by WSL.'
}
$composeLinux = "/mnt/$($composeFullPath[0].ToString().ToLowerInvariant())/" +
    $composeFullPath.Substring(3).Replace('\', '/')
& wsl.exe -d $Distro -- docker compose -p $ProjectName -f $composeLinux down --volumes --remove-orphans --timeout 10
if ($LASTEXITCODE -ne 0) { throw "Could not stop Compose project '$ProjectName'." }
