[CmdletBinding()]
param(
    [ValidateSet('Unit', 'Integration', 'Mixed', 'Acceptance')]
    [string]$Suite = 'Unit',
    [ValidateSet('V1', 'V2', 'V3', 'All')]
    [string]$Profile = 'V1',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [ValidateRange(10, 300)]
    [int]$ReadyTimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
if ($Suite -in @('Mixed', 'Acceptance') -and $Profile -ne 'All') { throw 'Mixed/Acceptance requires -Profile All.' }
if ($Suite -eq 'Integration' -and $Profile -eq 'All') { throw 'Run each Integration profile separately; use Mixed for simultaneous profiles.' }
$repo = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio Build Tools with .NET desktop build tools.' }
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'MSBuild was not found.' }
$solution = Join-Path $repo 'CymaticLabs.InfluxDB.sln'
$project = Join-Path $repo 'tests/CymaticLabs.InfluxDB.Studio.Tests/CymaticLabs.InfluxDB.Studio.Tests.csproj'
& $msbuild $solution /t:Restore /p:RestorePackagesConfig=true /p:NuGetAudit=true /p:NuGetAuditLevel=low /p:NuGetAuditMode=all /p:RestoreLockedMode=true /warnaserror /nologo /v:minimal
if ($LASTEXITCODE -ne 0) { throw 'Restore or security audit failed.' }

# Do not accept external server URLs. Each integration run owns two fresh local containers.
$images = @{
    V1 = 'influxdb:1.8.10@sha256:299ebda2c7e308dbef42e26ac9b8fd1d9b3bcb8a0aee80c6509aa0219c1d0290'
    V2 = 'influxdb:2.7.12@sha256:b8d940ca9376f85118260f5b6bd236b8a00b1749c3350c5578d4cde8e27f31f2'
    V3 = 'influxdb:3.12.0-core@sha256:624d69bca6bf6fb174aca5a974e1d96e5c5486994e6ae35bc9b4fe02b9520076'
}
$tokenFile = $null
$containers = [System.Collections.Generic.List[string]]::new()
$environmentNames = @('INFLUXSTUDIO_TEST_RUN', 'INFLUXSTUDIO_TEST_OPEN_URL', 'INFLUXSTUDIO_TEST_AUTH_URL',
    'INFLUXSTUDIO_TEST_ADMIN', 'INFLUXSTUDIO_TEST_PASSWORD', 'INFLUXDB_ADMIN_USER', 'INFLUXDB_ADMIN_PASSWORD',
    'INFLUXSTUDIO_TEST_V2_URL', 'INFLUXSTUDIO_TEST_V2_TOKEN', 'INFLUXSTUDIO_TEST_V2_ORG', 'INFLUXSTUDIO_TEST_V2_ORGID', 'INFLUXSTUDIO_TEST_V2_BUCKET',
    'INFLUXSTUDIO_TEST_V3_URL', 'INFLUXSTUDIO_TEST_V3_TOKEN')
$savedEnvironment = @{}
foreach ($key in $environmentNames) { $savedEnvironment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process') }
$testExitCode = 1
try {
    if ($Suite -ne 'Unit') {
        if (!(Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Docker with a running Linux engine is required; integration tests are not skipped.' }
        $os = & docker info --format '{{.OSType}}'
        if ($LASTEXITCODE -ne 0 -or $os -ne 'linux') { throw 'A running Linux Docker engine is required.' }
        $run = [Guid]::NewGuid().ToString('N')
        $env:INFLUXSTUDIO_TEST_RUN = $run
        $env:INFLUXSTUDIO_TEST_ADMIN = 'studio_admin'
        $env:INFLUXSTUDIO_TEST_PASSWORD = [Guid]::NewGuid().ToString('N')
        $env:INFLUXDB_ADMIN_USER = $env:INFLUXSTUDIO_TEST_ADMIN
        $env:INFLUXDB_ADMIN_PASSWORD = $env:INFLUXSTUDIO_TEST_PASSWORD
        $serverProfiles = @($Profile)
        if ($Profile -eq 'All') { $serverProfiles = @('V1', 'V2', 'V3') }
        foreach ($serverProfile in $serverProfiles) {
        $image = $images[$serverProfile]
        & docker pull $image
        if ($LASTEXITCODE -ne 0) { throw 'Could not pull the pinned test image.' }
        $modes = @('open', 'auth')
        if ($serverProfile -eq 'V2') { $modes = @('v2') }
        if ($serverProfile -eq 'V3') { $modes = @('v3') }
        foreach ($mode in $modes) {
            $name = "influxstudio-test-$run-$mode"
            # Register the unique name before starting, so even a partial start is cleaned up.
            $containers.Add($name)
            if ($serverProfile -eq 'V3') {
                $env:INFLUXSTUDIO_TEST_V3_TOKEN = 'apiv3_' + [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
                $tokenFile = [IO.Path]::GetTempFileName()
                [IO.File]::WriteAllText($tokenFile, (@{ token = $env:INFLUXSTUDIO_TEST_V3_TOKEN; name = '_admin' } | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
                $containerId = & docker create --rm --name $name --label "influxstudio.test-run=$run" -p '127.0.0.1::8181' $image influxdb3 serve --node-id=studio-test --object-store=memory --admin-token-file=/tmp/studio-admin.json --disable-package-management
                if ($LASTEXITCODE -ne 0) { throw 'Could not create the Core test container.' }
                & docker cp $tokenFile "${name}:/tmp/studio-admin.json"
                if ($LASTEXITCODE -ne 0) { throw 'Could not provision the temporary Core test token.' }
                Remove-Item -LiteralPath $tokenFile; $tokenFile = $null
                $started = & docker start $name
                if ($LASTEXITCODE -ne 0) { throw 'Could not start the Core test container.' }
                $port = & docker inspect --format '{{(index (index .NetworkSettings.Ports "8181/tcp") 0).HostPort}}' $name
                if ($LASTEXITCODE -ne 0 -or $port -notmatch '^\d+$') { throw 'Could not determine Core test port.' }
                $env:INFLUXSTUDIO_TEST_V3_URL = "http://127.0.0.1:$port"
                $deadline = [DateTime]::UtcNow.AddSeconds($ReadyTimeoutSeconds)
                $ready = $false
                while ([DateTime]::UtcNow -lt $deadline) {
                    try {
                        $headers = @{ Authorization = "Bearer $($env:INFLUXSTUDIO_TEST_V3_TOKEN)" }
                        $null = Invoke-RestMethod -Uri "$($env:INFLUXSTUDIO_TEST_V3_URL)/api/v3/configure/database?format=json" -Headers $headers -TimeoutSec 3
                        $ready = $true; break
                    } catch { }
                    Start-Sleep -Milliseconds 500
                }
                if (!$ready) { throw 'The Core test server did not become ready.' }
                Write-Host "InfluxDB 3 Core 3.12.0 ready on loopback port $port."
                continue
            }
            $arguments = @('run', '-d', '--rm', '--name', $name, '--label', "influxstudio.test-run=$run",
                '-p', '127.0.0.1::8086', '-e', 'INFLUXDB_REPORTING_DISABLED=true')
            if ($mode -eq 'auth') {
                $arguments += @('-e', 'INFLUXDB_HTTP_AUTH_ENABLED=true', '-e', 'INFLUXDB_ADMIN_USER', '-e', 'INFLUXDB_ADMIN_PASSWORD')
            }
            $arguments += $image
            $containerId = & docker @arguments
            if ($LASTEXITCODE -ne 0) { throw "Could not start $mode test container." }
            $port = & docker inspect --format '{{(index (index .NetworkSettings.Ports "8086/tcp") 0).HostPort}}' $name
            if ($LASTEXITCODE -ne 0 -or $port -notmatch '^\d+$') { throw 'Could not determine the isolated test port.' }
            $baseUrl = "http://127.0.0.1:$port"
            if ($serverProfile -eq 'V2') {
                $deadline = [DateTime]::UtcNow.AddSeconds($ReadyTimeoutSeconds)
                $ready = $false
                while ([DateTime]::UtcNow -lt $deadline) {
                    try {
                        $health = Invoke-RestMethod -Uri "$baseUrl/health" -TimeoutSec 3
                        if ($health.status -eq 'pass') { $ready = $true; break }
                    } catch { }
                    Start-Sleep -Milliseconds 500
                }
                if (!$ready) { throw 'The v2 server did not become ready.' }
                $env:INFLUXSTUDIO_TEST_V2_URL = $baseUrl
                $env:INFLUXSTUDIO_TEST_V2_TOKEN = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
                $env:INFLUXSTUDIO_TEST_V2_ORG = "studio-$run"
                $env:INFLUXSTUDIO_TEST_V2_BUCKET = "baseline-$run"
                $body = @{ username = 'studio_admin'; password = $env:INFLUXSTUDIO_TEST_PASSWORD; org = $env:INFLUXSTUDIO_TEST_V2_ORG;
                    bucket = $env:INFLUXSTUDIO_TEST_V2_BUCKET; token = $env:INFLUXSTUDIO_TEST_V2_TOKEN } | ConvertTo-Json
                $setup = Invoke-RestMethod -Uri "$baseUrl/api/v2/setup" -Method Post -ContentType 'application/json' -Body $body
                $env:INFLUXSTUDIO_TEST_V2_ORGID = $setup.org.id
                Write-Host "InfluxDB OSS 2.7.12 ready on loopback port $port."
                continue
            }
            [Environment]::SetEnvironmentVariable("INFLUXSTUDIO_TEST_$($mode.ToUpperInvariant())_URL", $baseUrl, 'Process')
            $deadline = [DateTime]::UtcNow.AddSeconds($ReadyTimeoutSeconds)
            $ready = $false
            while ([DateTime]::UtcNow -lt $deadline) {
                try {
                    # Check query readiness, not just /ping: authenticated initialization can restart influxd.
                    $headers = @{}
                    if ($mode -eq 'auth') {
                        $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("$($env:INFLUXSTUDIO_TEST_ADMIN):$($env:INFLUXSTUDIO_TEST_PASSWORD)"))
                        $headers.Authorization = "Basic $basic"
                    }
                    $response = Invoke-RestMethod -Uri "$baseUrl/query?q=SHOW%20DATABASES" -Headers $headers -TimeoutSec 3
                    if ($response.results -and !$response.error -and !$response.results[0].error) { $ready = $true; break }
                } catch { }
                Start-Sleep -Milliseconds 500
            }
            if (!$ready) { throw "The $mode test server did not become ready before the deadline." }
            Write-Host "InfluxDB 1.8.10 ($mode) ready on loopback port $port."
        }
        }
    }
    $reportName = "$Suite-$Configuration"
    if ($Suite -eq 'Integration') { $reportName = "$Suite-$Profile-$Configuration" }
    $reportPath = Join-Path $repo "tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/$reportName.xml"
    if (Test-Path -LiteralPath $reportPath) { Remove-Item -LiteralPath $reportPath }
    & $msbuild $project /t:RunTests "/p:TestSuite=$Suite" "/p:TestProfile=$Profile" "/p:Configuration=$Configuration" /warnaserror /nologo /v:minimal
    $testExitCode = $LASTEXITCODE
    if ($testExitCode -eq 0) {
        $reportName = "$Suite-$Configuration"
        if ($Suite -eq 'Integration') { $reportName = "$Suite-$Profile-$Configuration" }
        [xml]$result = Get-Content -LiteralPath (Join-Path $repo "tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/$reportName.xml") -Raw
        if ([int]$result.assemblies.assembly.GetAttribute('total') -le 0 -or [int]$result.assemblies.assembly.GetAttribute('skipped') -gt 0 -or [int]$result.assemblies.assembly.GetAttribute('failed') -gt 0 -or [int]$result.assemblies.assembly.GetAttribute('errors') -gt 0) {
            throw 'The selected suite must execute tests and may not skip them.'
        }
    }
} finally {
    if ($tokenFile -and (Test-Path -LiteralPath $tokenFile)) { Remove-Item -LiteralPath $tokenFile }
    $cleanupFailed = $false
    foreach ($container in $containers) {
        # Exact unique names only; -v also removes this container's anonymous data volume.
        & docker rm -f -v $container | Out-Null
        if ($LASTEXITCODE -ne 0) { $cleanupFailed = $true; Write-Warning "Could not remove owned test container $container." }
    }
    foreach ($key in $environmentNames) { [Environment]::SetEnvironmentVariable($key, $savedEnvironment[$key], 'Process') }
    if ($cleanupFailed) { throw 'Integration container cleanup failed.' }
}
if ($testExitCode -ne 0) { throw "The $Suite test suite failed (exit code $testExitCode)." }
