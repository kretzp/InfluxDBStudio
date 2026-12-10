[CmdletBinding()]
param([string]$ReportPath)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$sdkVersion = (& dotnet --version).Trim()
$dotnetRoot = Split-Path (Get-Command dotnet).Source -Parent
$versioning = Join-Path $dotnetRoot "sdk/$sdkVersion/NuGet.Versioning.dll"
if (!(Test-Path -LiteralPath $versioning)) { throw 'NuGet.Versioning from the selected SDK is required for vulnerability range evaluation.' }
Add-Type -Path $versioning
$packages = @{}
[xml]$legacy = Get-Content -LiteralPath (Join-Path $repo 'src/CymaticLabs.InfluxDB.Studio/packages.config') -Raw
foreach ($package in $legacy.packages.package) { $packages["$($package.id)/$($package.version)"] = @{ id = [string]$package.id; version = [string]$package.version } }
$lock = Get-Content -LiteralPath (Join-Path $repo 'tests/CymaticLabs.InfluxDB.Studio.Tests/packages.lock.json') -Raw | ConvertFrom-Json
foreach ($framework in $lock.dependencies.PSObject.Properties) {
    foreach ($package in $framework.Value.PSObject.Properties) {
        if ($package.Value.resolved) { $packages["$($package.Name)/$($package.Value.resolved)"] = @{ id = $package.Name; version = [string]$package.Value.resolved } }
    }
}
if ($packages.Count -eq 0) { throw 'No dependencies found; audit cannot be considered successful.' }
$indexUrl = 'https://api.nuget.org/v3/vulnerabilities/index.json'
$index = Invoke-RestMethod -Uri $indexUrl -TimeoutSec 60
if ($index.Count -eq 0) { throw 'Vulnerability index is empty.' }
if (!($index | Where-Object { $_.'@name' -eq 'base' })) { throw 'The vulnerability base page is missing.' }
$findings = [Collections.Generic.List[object]]::new()
foreach ($page in $index) {
    $uri = [Uri]$page.'@id'
    if ($uri.Scheme -ne 'https' -or $uri.Host -ne 'api.nuget.org') { throw 'Unexpected vulnerability data endpoint.' }
    $data = Invoke-RestMethod -Uri $uri.AbsoluteUri -TimeoutSec 60
    if ($data -isnot [PSCustomObject]) { throw 'Invalid vulnerability page; audit cannot be considered successful.' }
    foreach ($package in $packages.Values) {
        $property = $data.PSObject.Properties[$package.id.ToLowerInvariant()]
        if ($null -eq $property) { continue }
        foreach ($advisory in $property.Value) {
            if ([NuGet.Versioning.VersionRange]::Parse($advisory.versions).Satisfies([NuGet.Versioning.NuGetVersion]::Parse($package.version))) {
                $findings.Add(@{ package = $package.id; version = $package.version; severity = $advisory.severity; advisory = $advisory.url })
            }
        }
    }
}
$report = @{ checkedUtc = [DateTime]::UtcNow.ToString('o'); source = $indexUrl; pages = @($index | ForEach-Object { @{ url = $_.'@id'; updatedUtc = $_.'@updated' } }); packageCount = $packages.Count; packages = @($packages.Values | Sort-Object id,version); findings = @($findings.ToArray()) }
if ($ReportPath) { $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $ReportPath -Encoding utf8 }
if ($findings.Count -gt 0) { $findings | ForEach-Object { Write-Host "$($_.package) $($_.version): $($_.advisory)" }; throw 'Dependency vulnerability audit failed.' }
Write-Host "Whole-solution vulnerability audit passed ($($packages.Count) package versions, packages.config and transitive lock file)."

