# Query editor desktop regression acceptance

Date: 2026-12-10. Operator: Codex using Windows Computer Use (`@oai/sky`).
Revision: `f4000416bbc8feb446f221555ac5788f9f56abf3`.
Environment: Windows 11, .NET Framework 4.6.2 WinForms, VS Build Tools 18,
.NET SDK 10.0.405. All connections used isolated loopback Docker servers:
InfluxDB 1.8.10, OSS 2.7.12 and Core 3.12.0. Real user settings were not loaded.

The regression was reproduced before the fix: the native text existed and queries
executed, but the query toolbar overlapped its first line. The new layout assertion
failed before the fix and passes after correcting WinForms reverse docking order.

## Observed desktop cases

- PASS: migrated QA 1.x profile connected; database and measurement expanded.
  InfluxQL text was visible with syntax highlighting and returned the seeded row.
- PASS: QA OSS 2.x and Core 3 connected concurrently with 1.x. Buckets/databases
  and measurements/tables expanded. Flux text was visible and returned two field groups.
- PASS: Core SQL text remained visible below both the toolbar and the Core hint.
  SQL and InfluxQL each returned the seeded row (count 7, room qa, value 42.5).
- PASS: focused the SQL editor, selected all and typed
  `SELECT * FROM "temperature" LIMIT 10`. The replacement was visible and executed.
- PASS: selected 1.x in the connection tree while the Core tab remained active;
  execution still used Core. Disconnecting 1.x removed its tab and left OSS/Core
  connected. The Core tab successfully executed again.
- PASS: opened the full JSON export through the toolbar overflow menu, saved to
  `tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/desktop-core-f400041.json`.
  The application reported a cached export without rerunning the query. File inspection
  confirmed schemaVersion 1, complete true, rowCount 1 and the expected data.
- PASS: opened native Core resources and its database deletion confirmation.
  It displayed generation/edition, loopback server and exact test database identity,
  warned about soft deletion, and defaulted to Cancel. Canceled the operation;
  the database remained listed and a subsequent InfluxQL query succeeded.
- PASS: closed the acceptance form normally. The host passed (1 test, no errors,
  failures or skips), recorded legacyMigrated/closedCleanly true, verified secret-free
  settings metadata and cleaned all four owned containers.

## Remaining Step 8 cases — completed

The remaining desktop checklist was executed on 2026-12-10, using the same application
binary and an expanded test host. No production application code changed in this follow-up.

- PASS: in copied OSS profiles, changing generation to Core 3, changing the server URL,
  and changing organization each visibly cleared the token field. Saving each copy
  passed host assertions that no token or previous secret reference remained.
- PASS: entered `invalid-desktop-token` in a copied Core profile. Its Test action showed
  the expected connection/credentials error. With the valid original and invalid copy
  simultaneously open in the main form, the invalid copy's query failed. Returning to
  the already open original tab and running `SELECT 42 AS value` again still returned 42.
- PASS: ran a delayed query to completion, then started another and clicked Cancel.
  The editor showed `Query canceled. Previous results, if any, are unchanged.` and
  retained the previous table. A separate delayed profile with timeout set to one second
  showed the corresponding `Query timed out` message and remained usable.
  These two named profiles used real loopback HTTP with 12-second delayed bodies, not
  InfluxDB servers; they verify client UI behavior and do not certify server cancellation.
- PASS: real Core SQL `SELECT 1 AS value UNION ALL SELECT 2 AS value UNION ALL SELECT 3 AS value`
  with preview limit 1 displayed `1 / 3` and the truncation/cache-export explanation.
  Full JSON export `TestResults/desktop-full-three.json` contained all three values.
  Selected-row CSV `TestResults/desktop-selected-one.csv` contained its header and only
  the selected visible value 3. File contents were checked after export.
- PASS: closed the first form, then opened a fresh AppSettings/SettingsRepository against
  the same isolated protected store. The host checked unchanged original IDs, password,
  tokens and migrated 24-hour time preference. In the `RELOADED` form, the OSS profile
  connected without reentry and authenticated bucket/schema discovery showed temperature.
- PASS: File → Export → Settings produced `TestResults/desktop-profiles-public.json` for
  eleven profiles. No nonempty Password, Token or SecretReference values were present;
  the dummy token was absent. Nullable metadata fields are not secret values.
- PASS: both successful extended hosts closed normally; all sessions and four owned
  containers per run were cleaned. Their records report legacyMigrated,
  protectedProfilesReloaded and closedCleanly true:
  `TestResults/acceptance-380736cc627a446781cc77f7462832a9/host-result.json` and
  `TestResults/acceptance-649702eb8c2548d18504762827c62c3c/host-result.json`.

Connection dialogs use a tool-window frame that the desktop inventory excludes. The
profile checks therefore opened the same production dialog standalone, with only its
test-host window chrome changed. Initial untargetable-host attempts and a corrected
test-host disposed-control capture error are excluded from the successful evidence.
The successful main-form profile run verifies that the saved copies and originals then
behave correctly together. These observations complete the listed Step 8 manual cases;
they do not imply certification of unlisted editions or every possible UI path.

## Build and CI evidence

- Local Debug and Release: 134 Unit cases each; rebuilds with warnings as errors passed.
  Evidence: `tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/verification-175f0ff20ac441babf5d0192b392d832/`.
- [Hosted Debug and Release](https://github.com/kretzp/InfluxDBStudio/actions/runs/48608951420): success.
- [Connected server CI](https://github.com/kretzp/InfluxDBStudio/actions/runs/48608951433): success,
  clean checkout of the exact revision. Per configuration: 134 Unit, 5 V1, 5 V2,
  4 Core, 2 Mixed; all 13 gate checks passed. Retained local copy:
  `tests/CymaticLabs.InfluxDB.Studio.Tests/TestResults/remote-ci-f400041/`.
- Ephemeral runner automatically deregistered; API readback confirmed zero runners.
  Downloaded runner files were removed after retaining verification reports.
- After extending the acceptance host, local Debug/Release and all 134 Unit cases per
  configuration passed again with warnings as errors and a clean vulnerability audit:
  `TestResults/verification-afb0f98db42e480095055ae9b03bd238/`. This follow-up changed
  only test support/documentation; the linked remote CI qualifies revision f400041.
  Both current application SHA256 values still match below.
- The final local full matrix also passed with warnings as errors: 134 Unit, 5 V1,
  5 V2, 4 Core and 2 Mixed cases per configuration, all 13 gate checks successful.
  Evidence: `TestResults/verification-b37c20ae687948c6bdc4ae7c3355d375/summary.json`.

Local executable SHA256 (desktop used Debug):

```text
Debug   8CB9E84AEB91CB4F5AAD06304E90E402CBD911864A9F542B0480DB6C40B6B07D
Release 92CED4D494C39FF6C38FBEDB4A218ED6AFD91593B4129300287169B848C2CEB5
```
