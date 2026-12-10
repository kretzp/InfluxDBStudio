# .NET 10 migration

The WinForms application and regression tests now target `net10.0-windows`.
This is the modern .NET runtime (formerly .NET Core), with the existing Windows UI.
InfluxDB 1.x, OSS 2.x and 3 Core keep their separate sessions and capability checks.

## Build and run

Install the stable .NET 10 SDK on Windows. The framework-dependent application needs
the .NET 10 Windows Desktop Runtime on the destination machine. Neither the old .NET
Framework targeting pack nor full-framework MSBuild is required.

```powershell
./build.ps1
./build.ps1 -Configuration Release
./src/CymaticLabs.InfluxDB.Studio/bin/Release/InfluxDBStudio.exe
./tools/verify.ps1 -AllProfiles -WarningsAsErrors
```

Deploy the whole output directory, including `runtimes/`, DLLs, `.deps.json` and
`.runtimeconfig.json`. `InfluxDBStudio.exe` is now an apphost; it is not a standalone
application. The verification report hashes the managed DLL and runtime manifests
alongside the executable. Server tests require a running Linux Docker engine.

## Compatibility changes

- Both projects use SDK-style builds, PackageReference and transitive lock files.
  `packages.config`, BCL async shims, explicit System.Net.Http/cryptography framework
  packages and reference-assembly packages are removed from the build.
- InfluxData.Net 8.0.1 resolves its .NET Standard assets; existing adapters and native
  V2/Core HTTP implementations remain in place. Newtonsoft.Json 13.0.4 and log4net
  3.6.0 remain pinned. The audit checks both lock files.
- Scintilla5.NET 7.1.1 replaces jacobslusser.ScintillaNET. Editors select SQL/Cpp
  lexers by name and retain their existing styles and editor layout regression tests.
- WinForms runtime properties explicitly prevent designer serialization, especially
  credentials and sessions. Designable tab dimensions have their actual default values.
- HTTP errors use the modern HttpRequestException status property. The TLS fixture
  uses X509CertificateLoader; its legacy global-callback isolation check deliberately
  retains a narrowly scoped obsolete-API warning exemption.
- The query toolbar tolerates a stale selected-tab index during tab disposal before
  handle creation. A new STA regression test and the live mixed-profile test cover
  the .NET 10 selection timing that previously opened an error dialog on disconnect.
- xUnit 2.9.3 runs under .NET 10 using the test project's Windows Desktop runtime
  configuration. Test assets resolve relative to the test assembly; runner and native
  editor libraries share the output directory. Reports retain the existing xUnit XML
  schema and fail-closed checks for zero tests, skips and failures.
- The protected profile directory, schema and DPAPI entropy are unchanged:
  `%LOCALAPPDATA%/InfluxDBStudio/Profiles`. Existing protected profiles remain bound to
  the same Windows account. Framework startup/binding redirects were removed from
  App.config; legacy settings declarations now reference ConfigurationManager.

## Validation

Local validation on 2026-12-10, SDK 10.0.405 / .NET 10.0.16, passed:

- Full `verify.ps1 -AllProfiles -WarningsAsErrors`: all 13 gate checks, Debug and Release
  with zero build errors/warnings and the standard .NET analyzers enabled.
- Per configuration: 135 Unit, 5 V1, 5 V2, 4 Core and 2 Mixed cases, no failures,
  errors or skips. Pinned real servers: 1.8.10, OSS 2.7.12 and Core 3.12.0.
- Vulnerability audit: 12 package versions, no matching advisories; locked restores
  and both runtime/manifests/managed-assembly artifact hashes recorded.
- Four gate contract scenarios passed, including expected build failure, skipped
  tests and stale reports. These synthetic cases do not count as server evidence.
- The compiled apphost started a responsive main window and connection manager.
  Existing profiles appeared in the manager without connecting to any user server.
  UI Automation closed the manager and then the main window normally. The initial
  hidden smoke instance exposed no targetable main window and was stopped separately;
  only the visible follow-up is the successful UI startup observation.
- Owned Docker test containers were removed after all suites.

Evidence under the test project's ignored `TestResults/` directory:
`verification-70048bf5bc4b4e59827beee95ea7ae94/summary.json`,
`dotnet10-full-final.log` and `dotnet10-gate-contract.log`.
The report records local uncommitted changes on `feature/dotnet10-migration` based on
`aa259b6`. Subsequently the committed migration `2d60218367f7fb1587f77f2565585939da541a83`
passed [hosted Debug/Release](https://github.com/kretzp/InfluxDBStudio/actions/runs/48622283407),
[PR checks](https://github.com/kretzp/InfluxDBStudio/actions/runs/48622352157) and
[the full connected server gate](https://github.com/kretzp/InfluxDBStudio/actions/runs/48622376869)
on a clean checkout, with the same 135 + 5 + 5 + 4 + 2 cases per configuration.
[PR #2](https://github.com/kretzp/InfluxDBStudio/pull/2) merged the migration into `master`.
The temporary runner was deregistered and removed after retaining reports.

The older desktop acceptance and remote CI links in release-qualification.md describe
the .NET Framework revision; they do not qualify this migration automatically.
