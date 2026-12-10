[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$solution = Join-Path $PSScriptRoot 'CymaticLabs.InfluxDB.sln'
& dotnet restore $solution --locked-mode /p:NuGetAudit=true /p:NuGetAuditLevel=low /p:NuGetAuditMode=all -warnaserror --nologo -v minimal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& dotnet build $solution --no-restore --no-incremental --configuration $Configuration -warnaserror --nologo -v minimal
exit $LASTEXITCODE
