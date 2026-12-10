# Contract tests for the orchestration gate, using owned synthetic repositories only.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$root = Join-Path $repo ('tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/gate-contract-' + [Guid]::NewGuid().ToString('N'))
foreach ($scenario in @('BuildFailure', 'Skipped', 'StaleReport', 'Success')) {
    $fixture = Join-Path $root $scenario
    New-Item -ItemType Directory -Path (Join-Path $fixture 'tools') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $fixture 'tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'verify.ps1') -Destination (Join-Path $fixture 'tools/verify.ps1')
    & git init -q $fixture
    & git -C $fixture -c user.name=GateFixture -c user.email=gate@example.invalid commit --allow-empty -m 'Synthetic gate fixture' -q
    if ($LASTEXITCODE -ne 0) { throw 'Could not initialize owned gate fixture.' }
    $scenario | Set-Content (Join-Path $fixture 'mode.txt')
    @'
param($Configuration)
$root = $PSScriptRoot
if ((Get-Content (Join-Path $root 'mode.txt')).Trim() -eq 'BuildFailure') { exit 7 }
$binary = Join-Path $root "src/CymaticLabs.InfluxDB.Studio/bin/$Configuration/InfluxDBStudio.exe"
New-Item -ItemType Directory -Path (Split-Path $binary -Parent) -Force | Out-Null
'synthetic gate fixture; not an application' | Set-Content $binary
foreach ($extension in @('dll', 'deps.json', 'runtimeconfig.json')) {
    'synthetic gate fixture; not an application' | Set-Content (Join-Path (Split-Path $binary -Parent) "InfluxDBStudio.$extension")
}
exit 0
'@ | Set-Content (Join-Path $fixture 'build.ps1')
    @'
param($ReportPath)
'{"synthetic":true}' | Set-Content $ReportPath
exit 0
'@ | Set-Content (Join-Path $fixture 'tools/audit-packages.ps1')
    @'
param($Suite,$Profile,$Configuration)
$root = Split-Path $PSScriptRoot -Parent
$mode = (Get-Content (Join-Path $root 'mode.txt')).Trim()
if ($mode -eq 'StaleReport') { exit 0 }
$name = "$Suite-$Configuration"
if ($Suite -eq 'Integration') { $name = "$Suite-$Profile-$Configuration" }
$skipped = if ($mode -eq 'Skipped') { 1 } else { 0 }
"<assemblies><assembly total='1' passed='1' failed='0' skipped='$skipped' errors='0'><errors /></assembly></assemblies>" | Set-Content (Join-Path $root "tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/$name.xml")
exit 0
'@ | Set-Content (Join-Path $fixture 'tools/test.ps1')
    if ($scenario -eq 'StaleReport') {
        "<assemblies><assembly total='1' passed='1' skipped='0' failed='0' errors='0'/></assemblies>" | Set-Content (Join-Path $fixture 'tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/Unit-Debug.xml')
    }
    $failed = $false
    try { & (Join-Path $fixture 'tools/verify.ps1') -AllProfiles -WarningsAsErrors | Out-Null } catch { $failed = $true }
    $summary = Get-ChildItem (Join-Path $fixture 'tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults') -Filter summary.json -Recurse | Select-Object -First 1
    if (!$summary) { throw "No gate result for $scenario." }
    $result = Get-Content $summary.FullName -Raw | ConvertFrom-Json
    if ($scenario -eq 'Success') {
        if ($failed -or $result.status -ne 'PASS' -or !$result.automatedQualification -or $result.checks.Count -ne 13) { throw 'The full successful synthetic matrix was not recognized.' }
    } elseif (!$failed -or $result.status -ne 'FAIL' -or $result.automatedQualification) { throw "$scenario did not fail closed." }
    if ($result.manualAcceptance -ne 'SEPARATE_REQUIRED_CHECK') { throw 'Automated checks must not attest manual acceptance.' }
    Write-Host "Gate contract passed: $scenario"
}
