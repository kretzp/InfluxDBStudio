[CmdletBinding()]
param(
    [switch]$AllProfiles,
    [switch]$WarningsAsErrors,
    [ValidateSet('Debug', 'Release')][string[]]$Configuration = @('Debug', 'Release')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$run = [Guid]::NewGuid().ToString('N')
$output = Join-Path $repo "tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/verification-$run"
New-Item -ItemType Directory -Path $output -Force | Out-Null
$checks = [Collections.Generic.List[object]]::new()
$started = [DateTime]::UtcNow
$result = [ordered]@{
    schemaVersion = 1; runId = $run; startedUtc = $started.ToString('o'); completedUtc = $null
    allProfiles = [bool]$AllProfiles; warningsAsErrors = $true; status = 'RUNNING'
    automatedQualification = $false; manualAcceptance = 'SEPARATE_REQUIRED_CHECK'; remoteCI = 'NOT_EXECUTED_BY_LOCAL_SCRIPT'
    revision = (& git -C $repo rev-parse HEAD); workingTreeDirty = [bool](& git -C $repo status --porcelain)
    sdk = (& dotnet --version); powershell = $PSVersionTable.PSVersion.ToString(); os = [Environment]::OSVersion.VersionString
    checks = $checks; artifacts = @()
}
function Invoke-Check([string]$name, [string]$config, [scriptblock]$action, [string]$xmlName = '') {
    $begin = [DateTime]::UtcNow
    $entry = [ordered]@{ name = $name; configuration = $config; status = 'RUNNING'; elapsedSeconds = 0 }
    $checks.Add($entry)
    Write-Host "Checking $name ($config)."
    try {
        if ($xmlName) {
            $stale = Join-Path $repo "tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/$xmlName"
            if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale }
        }
        & $action
        if ($LASTEXITCODE -ne 0) { throw "$name failed (exit code $LASTEXITCODE)." }
        if ($xmlName) {
            $source = Join-Path $repo "tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/$xmlName"
            if (!(Test-Path -LiteralPath $source)) { throw "Missing fresh test report for $name." }
            [xml]$xml = Get-Content -LiteralPath $source -Raw
            $assembly = $xml.assemblies.assembly
            if ([int]$assembly.GetAttribute('total') -le 0 -or [int]$assembly.GetAttribute('failed') -gt 0 -or [int]$assembly.GetAttribute('errors') -gt 0 -or [int]$assembly.GetAttribute('skipped') -gt 0) { throw "Invalid, failed or skipped suite: $name." }
            $entry.total = [int]$assembly.GetAttribute('total'); $entry.passed = [int]$assembly.passed
            Copy-Item -LiteralPath $source -Destination (Join-Path $output $xmlName)
        }
        $entry.status = 'PASS'
    } catch { $entry.status = 'FAIL'; throw }
    finally { $entry.elapsedSeconds = [Math]::Round(([DateTime]::UtcNow - $begin).TotalSeconds, 2) }
}
try {
    Invoke-Check 'Whole-solution vulnerability audit' 'All' { & (Join-Path $PSScriptRoot 'audit-packages.ps1') -ReportPath (Join-Path $output 'package-audit.json') }
    # build.ps1/test.ps1 always enforce /warnaserror and audit, even without the compatibility switch.
    foreach ($config in $Configuration) {
        Invoke-Check 'Build and package audit' $config { & (Join-Path $repo 'build.ps1') -Configuration $config }
        Invoke-Check 'Unit' $config { & (Join-Path $PSScriptRoot 'test.ps1') -Suite Unit -Configuration $config } "Unit-$config.xml"
        if ($AllProfiles) {
            foreach ($profile in @('V1', 'V2', 'V3')) {
                Invoke-Check "Integration-$profile" $config { & (Join-Path $PSScriptRoot 'test.ps1') -Suite Integration -Profile $profile -Configuration $config } "Integration-$profile-$config.xml"
            }
            Invoke-Check 'Mixed profiles' $config { & (Join-Path $PSScriptRoot 'test.ps1') -Suite Mixed -Profile All -Configuration $config } "Mixed-$config.xml"
        }
        # On modern .NET the executable is only the native apphost; hash the actual
        # managed application and runtime/dependency manifests as well.
        foreach ($file in @('InfluxDBStudio.exe', 'InfluxDBStudio.dll', 'InfluxDBStudio.deps.json', 'InfluxDBStudio.runtimeconfig.json')) {
            $binary = Join-Path $repo "src/CymaticLabs.InfluxDB.Studio/bin/$config/$file"
            $result.artifacts += @{ configuration = $config; file = $file; sha256 = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash }
        }
    }
    $result.status = 'PASS'
    $result.automatedQualification = [bool]$AllProfiles -and (@($Configuration | Select-Object -Unique).Count -eq 2)
} catch {
    $result.status = 'FAIL'
    Write-Host 'Verification failed. No release qualification was granted.'
    throw
} finally {
    $result.completedUtc = [DateTime]::UtcNow.ToString('o')
    $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $output 'summary.json') -Encoding utf8
    $lines = @("# Verification $run", '', "Status: $($result.status)", "Automated qualification: $($result.automatedQualification)", 'Manual acceptance: separate required check.', '', '| Check | Configuration | Result |', '|---|---|---|')
    foreach ($check in $checks) { $lines += "| $($check.name) | $($check.configuration) | $($check.status) |" }
    $lines | Set-Content -LiteralPath (Join-Path $output 'summary.md') -Encoding utf8
    Write-Host "Verification report: $output"
}
