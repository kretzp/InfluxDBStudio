# Qualification and CI (step 8)

## Automated gate

```powershell
.\tools\verify.ps1 -AllProfiles -WarningsAsErrors
```

The gate serially rebuilds Debug/Release in the normal output folders and runs Unit,
Integration V1/V2/V3 and Mixed for each configuration. Warnings are always errors;
the compatibility switch never permits turning this off. Restore enforces locked
PackageReference dependencies and audits all dependency levels. A separate live NuGet
VulnerabilityInfo audit covers **both** the classic `packages.config` and the transitive
test lock file. An unavailable feed fails the check; there is no offline green fallback.

Each run owns `tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/verification-<id>/`:
JSON/Markdown summary, package audit, fresh xUnit XML copies, revision/dirty-state and
binary SHA256 values. A single-configuration or build/unit-only run is useful CI evidence
but is not marked as a full automated qualification. Old XML is removed before running;
failed/empty/skipped suites fail the gate. Failure still writes a FAIL summary.
`tools/test-verify-gate.ps1` tests build failure, skipped tests, stale XML and a complete
success using explicitly synthetic, owned fixture repositories. Those fixture results
are not application qualification evidence.

### Connected topology

One Windows x64 process runs full-framework MSBuild and the .NET Framework 4.6.2 xUnit
runner. Docker Desktop's **Linux** engine publishes each short-lived server to a random
port on **127.0.0.1**. Thus Windows HTTP clients really reach the Linux servers; these
are not unrelated Windows/Linux jobs with unreachable service URLs.

| Profile | Server | Immutable image digest |
|---|---|---|
| V1 | InfluxDB 1.8.10, anonymous and authenticated | `299ebda2c7e308dbef42e26ac9b8fd1d9b3bcb8a0aee80c6509aa0219c1d0290` |
| V2 | OSS 2.7.12 | `b8d940ca9376f85118260f5b6bd236b8a00b1749c3350c5578d4cde8e27f31f2` |
| V3 | Core 3.12.0 | `624d69bca6bf6fb174aca5a974e1d96e5c5486994e6ae35bc9b4fe02b9520076` |

`tools/test.ps1 -Suite Mixed -Profile All` starts all four servers in one owned run.
The two Mixed tests exercise parallel real sessions, invalid-secret isolation, full
export without credentials, three real main-form connections, active-tab routing
despite a different tree selection, and disconnecting one session while others work.

Generated credentials are process environment only; Core's temporary offline-token file
is removed after provisioning and in failure cleanup. Exact owned containers and their
anonymous volumes are removed in `finally`. Forced host termination can bypass finally;
inspect the `influxstudio.test-run` label and remove only the names belonging to that run.
Server readiness has a deadline; unavailable Docker/network or test flakiness fails
qualification rather than skipping a profile or rerunning a mutation automatically.

## CI files and activation

- `.github/workflows/build.yml`: hosted `windows-2025-vs2026` Debug/Release matrix,
  .NET SDK 10, package audit, builds and Unit checks on push/PR/manual dispatch.
- `.github/workflows/qualification.yml`: explicitly dispatched, trusted self-hosted
  Windows x64 runner labeled `influxdb-studio-linux-docker`; runs the complete gate.
  Use a dedicated runner with VS 2026 Build Tools, .NET desktop tools, .NET SDK 10,
  PowerShell 7, Git and working Docker Desktop Linux connectivity for that account.
  GitHub-hosted Windows service containers are not a substitute for this topology.
- Official checkout/setup-dotnet/upload-artifact actions are pinned to verified full
  commits. Token permissions are read-only; checkout does not persist credentials.
  Only verification evidence is uploaded, not temporary profile/vault directories.
- `actionlint` 1.7.12 validates the workflows; `.github/actionlint.yaml` declares the
  custom runner label. Do not execute untrusted fork PR code on the dedicated runner.

No runner registration, repository setting, branch protection, push or remote workflow
execution is performed by these files. The current `origin` points at the upstream
`meverett/InfluxDBStudio`, so activation must target an authorized repository, not that
foreign upstream. The local matrix is evidence of local qualification; it is not a
claim that GitHub has executed or accepted the workflow. Before publishing, require
both configuration build checks, a complete connected qualification report for the
release revision, and the separate manual record below.

## Manual desktop acceptance (required separately)

Run in an interactive Windows desktop:

```powershell
.\tools\test.ps1 -Suite Acceptance -Profile All
```

This opens the actual main form, connection manager and editors in a marked
**ISOLATED ACCEPTANCE** window. It uses only loopback test profiles, seeds sample data,
migrates an in-memory legacy 1.x fixture into a separate DPAPI profile directory and
adds OSS/Core profiles. It never loads `SettingsRepository.CreateDefault()` or real
legacy .NET settings. The acceptance host has a ten-minute deadline; close it normally
after testing so its runner can clean up servers. Do not rebuild while that test DLL
is open. The host checks cleanup/metadata afterwards but deliberately does **not**
attest that merely closing the window constitutes a manual PASS.

Record operator/date, executable SHA256, environment, case outcomes and screenshots
where useful in an issue or release record:

1. Connect QA 1.x, QA OSS 2.x and QA Core 3 simultaneously. Expand resources and open
   one query for each; run and export known data, then switch tabs/tree selections.
2. Verify SQL/InfluxQL/Flux choices and native/v1 action states match each profile.
   Disconnect one connection; its tabs close and the others keep working.
3. Edit a copied profile: switch generation/endpoint/organization, confirm credentials
   clear and do not transfer. Save invalid dummy credentials and verify the resulting
   failure without changing the other active sessions.
4. Verify migrated legacy preferences/IDs and the existing 1.x connection; reload the
   isolated profile store, confirm DPAPI secrets load and secret-free export stays clean.
5. Verify cancellation/timeout/preview truncation, export selection and complete export
   remain understandable. Inspect destructive native confirmations; cancel them and
   verify no resource changes occurred.

**Current manual status:** NOT VERIFIED. The Windows Computer Use helper timed out on
both enumeration calls and after a kernel reset; no app input was sent. The isolated
host was terminated by its exact project path/Acceptance trait and its containers were
cleaned up. Automated Mixed/STA tests are not substituted for the required manual cases.
Remote CI execution likewise remains unperformed until an authorized runner/repository
is configured. These two pending checks block claiming a complete release approval.

The final local automated run on 2026-12-10 passed all 13 gate checks: per Debug/Release,
132 Unit, 5 V1, 5 V2, 4 Core and 2 Mixed tests, without skipped cases. Both rebuilds
have zero errors/warnings; 23 package versions have no matching feed advisories.
Gate contract tests (4 cases), actionlint and PowerShell parsing passed. A repeated
rebuild of each configuration reproduces the SHA256 in
`TestResults/verification-8522d8af9dd04c03953ac2c49c19b84c/summary.json` under the test project.
All owned test containers were removed. The attempted desktop run is deliberately
excluded from this automated PASS and remains an unverified acceptance case.

## Scope, versions and rollback

The local qualification uses .NET SDK 10.0.405 / VS Build Tools 18, .NET Framework
target 4.6.2, xUnit/console 2.9.3, InfluxData.Net 8.0.1, Newtonsoft.Json 13.0.4 and
log4net 3.6.0. `global.json` selects stable SDK 10 with feature-band roll-forward;
each verification report records the actual SDK and binary hashes. Server editions
outside the table, complete admin parity and all desktop click paths are not certified.
Code-coverage percentages are not measured. Known limitations remain in the profile
hints/editor and [v2](influxdb-v2.md), [Core](influxdb-v3-core.md),
[results](query-results.md) and [native administration](native-administration.md) docs.

Keep the last qualified executable together with its dependency files and evidence.
Before reverting across the protected-settings migration, preserve the current profile
folder and follow [protected settings recovery](connection-profiles.md). Never feed a
new protected schema silently to an old binary or restore credentials from public
exports. No deployment, installer signing or release publication is performed here.

Topology references: [GitHub runner constraints](https://docs.github.com/en/actions/reference/runners/self-hosted-runners),
[workflow syntax](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax).
