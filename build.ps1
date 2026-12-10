[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) {
    throw 'Install Visual Studio Build Tools with the .NET desktop build tools workload.'
}
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
if (!$msbuild) {
    throw 'MSBuild was not found. Install the .NET desktop build tools workload.'
}

$solution = Join-Path $PSScriptRoot 'CymaticLabs.InfluxDB.sln'
& $msbuild $solution /t:Restore /p:RestorePackagesConfig=true /p:NuGetAudit=true /p:NuGetAuditLevel=low /p:NuGetAuditMode=all /p:RestoreLockedMode=true /warnaserror /nologo /verbosity:minimal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $msbuild $solution /t:Rebuild "/p:Configuration=$Configuration" /warnaserror /nologo /verbosity:minimal
exit $LASTEXITCODE
