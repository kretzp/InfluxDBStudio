# InfluxDB multiversion regression tests

The .NET Framework desktop/remote-CI records linked below describe the pre-migration
revision. .NET 10 validation is recorded separately in [migration notes](../docs/dotnet10-migration.md).

## Step 8: qualification

`./tools/verify.ps1 -AllProfiles -WarningsAsErrors` runs the full Debug/Release matrix
and emits isolated JSON/Markdown/XML evidence with package-audit and binary hashes.
`./tools/test.ps1 -Suite Mixed -Profile All` adds two real-server tests for simultaneous
sessions, invalid-secret isolation, export and main-form tab/connection routing.
`./tools/test-verify-gate.ps1` verifies failure handling with synthetic fixture projects;
those reports are not application-test evidence. XML attributes are read explicitly
because xUnit's `errors` attribute and child element can otherwise collide in PowerShell.

The opt-in `-Suite Acceptance -Profile All` opens an isolated real main form with fake
legacy migration and a private test-only DPAPI store. It is not part of unattended CI.
The Step 8 desktop cases have been observed and recorded in the
[desktop acceptance record](../docs/editor-desktop-acceptance.md).
No test loads real profile stores or credentials. A closed host alone never attests to
manual success; record the actual observations separately.

For the extended main-form run, set `$env:INFLUXSTUDIO_ACCEPTANCE_EXTENDED='1'`
before the Acceptance command. This adds copied profiles and two clearly labeled
loopback HTTP fixtures whose bodies arrive after 12 seconds, for deterministic cancel
and timeout presentation. They are not real-server compatibility evidence. Closing the
first form reloads the same isolated DPAPI store in a second `RELOADED` form; the host
checks the three originals' credentials, IDs and migrated time preference.

Use the value `'profiles'` for four additional standalone production connection dialogs
(generation, endpoint, organization and invalid-token copies), followed by the two main
forms. Only the test host changes their tool-window chrome to a normal frame so the
desktop inventory can target them. Saved copies are checked for cleared tokens and
secret references; the invalid-token case requires `invalid-desktop-token`. Each dialog
has a four-minute deadline, each extended main form twenty minutes. Remove the process
variable afterwards: `Remove-Item Env:INFLUXSTUDIO_ACCEPTANCE_EXTENDED`.

## Step 7: native resource actions

The same Unit and V1/V2/V3 integration commands now include native administration.
`NativeAdministrationTests` covers session/kind ownership, protected system/virtual
resources, scoped native routes, retained shard-group duration, status errors without
retry, full confirmation identity, declined confirmation sending no mutation and
serialized busy UI state. Legacy v1 management remains a separate service.

`NativeIntegrationTests` extends the existing isolated V2/Core classes. OSS tests
create/read/rename/change retention/delete buckets and create/read/change/delete explicit
DBRP mappings; bucket-read tokens cannot create/edit/delete buckets or create mappings.
Core tests create/read/change/delete databases and tables, verify additive column PATCH,
and test retention changes through actual query results, plus invalid-token mutations.
Core 3.12.0 accepts database retention updates despite older documentation calling them
immutable. The real Core topology has admin tokens; 401/403 fixture tests are not
misrepresented as a server-enforced Core read-only role. Unrelated seeded resources
remain queryable after management actions. See [native administration](../docs/native-administration.md).

## Step 6: Core SQL, InfluxQL and schema

Use `./tools/test.ps1 -Suite Integration -Profile V3` (also with `-Configuration Release`)
for the separate Core 3.12.0 suite. Reports are `Integration-V3-Debug.xml` and
`Integration-V3-Release.xml`; each profile explicitly excludes both other integration
profiles, while preserving all common Unit tests.

The immutable image is
`influxdb:3.12.0-core@sha256:624d69bca6bf6fb174aca5a974e1d96e5c5486994e6ae35bc9b4fe02b9520076`.
It runs with memory storage, a temporary random offline admin token and an ephemeral
loopback port. The harness removes its temporary host token file and exact container/
anonymous volumes, restoring prior environment values even on test failure.

Core integration verifies both native languages, database/table discovery, column/tag
schema, integers through UInt64 max, omitted null properties, nanosecond text, Unicode,
empty/error results, invalid tokens and full CSV/JSON exports. Unit tests add no-fallback
404 behavior, 401/403/manual database handling, real HTTP cancellation/timeouts, response
limits, duplicate/truncated JSON rejection and sparse-column expansion within the
preview budget. The actual WinForms tree/editor/disconnect path uses the Core session
without an organization, bucket, Flux or legacy admin client. These are STA component
tests, not complete native desktop click tests. Code coverage percentages are not measured.
See [Core setup, JSON fidelity and edition limits](../docs/influxdb-v3-core.md).

The baseline is retained alongside the OSS 2.x suite added in step 5. Use
`./tools/test.ps1 -Suite Integration -Profile V2` for isolated OSS 2.7.12 tests;
all commands also accept `-Configuration Release`. Integration reports are now named
`Integration-V1-Debug.xml`, `Integration-V2-Debug.xml` (and equivalent Release files),
so profiles cannot overwrite each other's evidence. Unit reports keep their names.
The runner excludes the other integration profile explicitly: xUnit's multiple
positive trait filters use OR semantics, not AND.

The V2 harness pins the image digest, performs a fresh setup with temporary credentials,
and removes its owned container/anonymous volumes in `finally`. It never uses an
existing instance. Coverage includes actual read-only writes being rejected, multiple
organizations/buckets, Flux schema/type/table/export behavior, invalid tokens, empty
results, InfluxQL/DBRP discovery, ambiguity and manual fallback. The unit suite includes
Flux quoting/defaults/multiline/empty schemas/late errors, HTTP cancellation/timeouts,
401/403 discovery failures, manual-context isolation and the common WinForms path.
See [OSS 2.x details and protocol references](../docs/influxdb-v2.md).

This suite exercises the application assembly, its `V1Session` facade,
`InfluxDataNetClient` and InfluxData.Net 8.0.1. The legacy query/admin mapping remains;
the facade adds capability gates and the HTTP transport now isolates TLS per connection.
The test project targets `net10.0-windows` and is included in both solution builds.
xUnit 2.9.3 and its console runner remain pinned; `dotnet exec` runs the runner using
the test project's .NET 10 Windows Desktop runtime configuration. Runner files are
copied to the test output so native Scintilla libraries are resolved alongside it.
Fixtures are located relative to the test assembly, independently of the runner host.
Both application and test projects record transitive packages in `packages.lock.json`.

## Run

Windows with the .NET 10 SDK and Windows Desktop Runtime is required.
Restore needs NuGet connectivity. Scripts use `dotnet restore` and `dotnet msbuild`;
Visual Studio Build Tools and .NET Framework targeting packs are no longer required.
The runner comes from its pinned NuGet package rather than a global installation.

```powershell
.\tools\test.ps1 -Suite Unit
.\tools\test.ps1 -Suite Integration -Profile V1
.\tools\test.ps1 -Suite Unit -Configuration Release
.\tools\test.ps1 -Suite Integration -Profile V1 -Configuration Release
.\build.ps1 -Configuration Debug
.\build.ps1 -Configuration Release
```

Restore includes NuGet vulnerability auditing. Tests and builds treat warnings as
errors; test failures return a nonzero exit code. A suite must run at least one test
and may not skip tests. XML reports are written under
`tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/` (ignored by Git).
The Unit suite needs neither Docker nor a real database; its HTTP fixtures use
ephemeral TCP loopback ports. Export tests run WinForms controls on an STA thread
without opening save dialogs. Normal application settings are never loaded/saved.

## Isolated integration topology

`tools/test.ps1` requires a running Linux Docker engine reachable from the Windows
host, for example Docker Desktop. The Windows test process talks to two Linux
containers through automatically allocated ports bound only to `127.0.0.1`:

- InfluxDB 1.8.10 without authentication.
- InfluxDB 1.8.10 with an ephemeral administrator password and test-created reader.

Pinned official multi-platform image:

```text
influxdb:1.8.10@sha256:299ebda2c7e308dbef42e26ac9b8fd1d9b3bcb8a0aee80c6509aa0219c1d0290
```

The digest was obtained using `docker buildx imagetools inspect influxdb:1.8.10`.
Integration runs do not accept external URLs or reuse existing containers/volumes.
Names and database/user resources have a unique run identifier or GUID. The harness
passes URLs and generated credentials to the child test process through process
environment variables, restores prior values afterwards, and never prints credentials.
Readiness requires a successful authenticated database query, with a default deadline
of 120 seconds (`-ReadyTimeoutSeconds` can change this). Docker failure or a missing
server fails the suite, rather than skipping it.

Owned containers and their anonymous data volumes are removed in `finally`, including
on test failure. A forced termination of the entire host process can bypass finally;
leftovers can be identified by the `influxstudio.test-run` label and unique container
names. Never clean unrelated Docker resources. A future remote CI setup must provide
actual host-to-server connectivity; separate jobs without network access are insufficient.

## Coverage and limits

| Area | Offline fixtures / unit | Real 1.8.10 server |
|---|---|---|
| Authentication | request carries credentials; 401/403 | no auth, admin, read-only user, wrong password |
| Ping | header version and endpoint | version 1.8.10 |
| Catalog | databases, measurements | databases, RPs, measurements, tags, fields, series |
| Queries | grouped tables, nulls, booleans, empty results, HTTP/InfluxQL errors | reads, grouped aggregation, empty results, invalid query |
| Query administration | SHOW column mapping and KILL request ID | SHOW QUERIES and KILL of nonexistent ID |
| Continuous queries / backfill | adapter covered by real-server tests | create/list/drop CQ; backfill and read resulting data |
| Users | HTTP authorization errors | create/list/drop, grant/revoke read and admin, change password |
| Diagnostics / stats | — | calls parse successfully |
| Settings | legacy JSON connection roundtrip, minimal fields, malformed JSON | no real user settings touched |
| Results / export | real control rendering, CSV/JSON all/selected rows, escaping in JSON | query results from actual server |

Tests intentionally characterize the current behavior before the multi-version
refactor. Known limitations are visible rather than silently fixed in this step:

- The upstream database-list parser throws for an entirely empty `SHOW DATABASES`
  response. A named characterization test captures this; integration tests verify
  database removal while a second test database still exists.
- Missing credentials from old profiles are normalized to empty strings before entering
  the legacy library, allowing anonymous access without its null URI-escaping error.
- `KillQueryAsync` returns an error response body for a nonexistent PID rather than
  throwing. Actual cancellation of a long-running query is not claimed by this suite;
  the command mapping is tested deterministically without racing a live query.
- Step 4 replaces the query CSV exporter with RFC4180 quoting. Per-table JSON retains
  its row-array format; the new full-result JSON bundle includes group metadata.
- Data seeding uses the server's HTTP write endpoint, independently of the application
  write API. Writing points is not a documented implemented UI feature in this version.
- This verifies 1.8.10, not every 1.x release or edition, and is not end-to-end testing
  of every dialog/menu. Separate step-5/6 suites cover OSS 2.x and Core.

The production seam added in step 1 separates the existing CSV/JSON
generation from the save dialog (`WriteCsvAsync`, `CreateJsonExport`, internal with
`InternalsVisibleTo`). Step 4 routes these seams through the common typed exporter.

## Step 4: common query pipeline

`QueryResultTests` and `QueryEditorTests` cover typed caches, exact nanoseconds and
large integers, chunk merging, global preview limits, duplicate columns, CSV quoting,
Unicode, nulls, partial results, cancellation/timeouts, explicit limits, atomic exports,
neutral editor sessions and tab-disposal cleanup. WinForms tests run on STA threads
with message loops; they are component tests rather than native mouse-driven E2E.
The real-server suite additionally verifies 2,505 points over multiple grouped chunks
and full export beyond a two-row preview, both with and without authentication.
See [query results](../docs/query-results.md) for cache/precision/limit semantics.

## Step 2: session, UI capability and TLS tests

- `SessionTests`: shared query/catalog services, profile and reported version, disposal,
  unknown profiles rejected before transport construction, restricted-profile commands,
  administrator creation requiring privilege management, and HTTP 401/403 remaining
  authorization errors. A reflection test exercises every legacy abstract command and
  overload with all capabilities disabled and verifies that no HTTP request is sent.
- `CapabilityUiTests`: actual WinForms toolbar/context-menu states, profile/selection
  changes, active-tab query state independent of the tree, and embedded user, policy,
  CQ and running-query actions. Forms are constructed without reading/writing real
  application settings or running application startup.
- `TlsTests`: strict rejection of chain/hostname/absent-certificate errors and simultaneous
  real TLS loopback requests from an opted-out v1 session, a strict v1 session, and a
  strict shared transport intended for future adapters. An unrelated process-wide
  accepting callback must not bypass strict per-handler validation. Test defaults and
  the test-installed global callback are restored in finally.

`Fixtures/tls-test-only.pfx` contains a public test-only private key (empty password)
and a self-signed certificate for `localhost`, valid 2020–2099. It is never installed
as a trusted certificate or used outside the loopback fixture. The test deliberately
connects to `127.0.0.1` to exercise an untrusted chain and a hostname mismatch.
These step-2 tests cover the original boundary; OSS 2.x has its separate step-5 suite.

## Step 3: protected settings and profiles

`SettingsTests` exercises DPAPI encryption/decryption with isolated fake legacy data
and memory stores, plus atomic file replacement in a uniquely named temporary directory.
Coverage includes migration backups/commit ordering, failures before and after legacy
retirement, retry and restore, rejected malformed/newer schema/enum values, preserved
Unicode preferences/IDs, immutable secrets, missing/corrupt vault entries, secret-free
exports and imported-reference isolation. It also checks credential clearing when
changing profile/endpoint in the real connection editor, proxy base paths, credential-free
read-only detection, and the absence of passwords from v1 request URLs.

No test reads the real legacy configuration, profile folder or stored user credentials.
The legacy connection test now uses the explicit importer and requires JSON exports to
omit passwords; the former assertion that JSON contained plaintext was intentionally
replaced by the new security contract. See [migration and recovery](../docs/connection-profiles.md).
