# Current desktop screenshots

Captured on 2026-12-10 from the real .NET 10 WinForms application at revision
`2d60218367f7fb1587f77f2565585939da541a83`. These are unedited screenshots, not mockups.
The main window is deliberately labeled **ISOLATED ACCEPTANCE**.

| File | What it demonstrates |
|---|---|
| [connections.jpg](connections.jpg) | Three saved, isolated profiles in the connection manager. |
| [profile-oss2.jpg](profile-oss2.jpg) | Current generation/edition/URL/token/organization/bucket fields; dummy token masked. |
| [query-editor.jpg](query-editor.jpg) | Visible native SQL editor, language/limits and a real Core result (count 7, room qa, value 42.5). |
| [export-options.jpg](export-options.jpg) | Full-table vs selected-preview export, CSV, JSON and group tags. |
| [retention-policies.jpg](retention-policies.jpg) | 1.x policy fields and selection-dependent actions for database `documentation`. |
| [statistics.jpg](statistics.jpg) | Runtime statistic group returned by the real 1.x server. |
| [running-queries.jpg](running-queries.jpg) | Snapshot PID/duration/database/query and selected query text; no Kill action performed. |
| [native-oss2.jpg](native-oss2.jpg) | Organization-scoped buckets and explicit DBRP actions. |
| [native-core3.jpg](native-core3.jpg) | Database/table selection and additive column actions. |

## Data and capture method

The existing Acceptance host supplied generated profiles and seeded `temperature`
data against disposable Docker servers: InfluxDB 1.8.10, OSS 2.7.12 and Core 3.12.0.
All URLs are loopback endpoints on random ports. Names/IDs are synthetic, and secrets
remain masked. The real user's profile store and user servers were not used.

Windows Computer Use captured and saved the observed windows. The helper excludes
tool-window dialogs, so a temporary **test-host-only** timer exposed those dialogs with
normal resizable window borders/taskbar entries. It changed no production form fields,
resource data, query logic or screenshot pixels. The original test source was restored
byte-for-byte after capture. Dialog chrome may consequently differ from a normal launch.

An initial host with ordinary tool-window borders was stopped because its nested
dialogs could not be targeted reliably; its containers were cleaned. It supplied no
final image. The subsequent targetable host was closed normally and its one Acceptance
host test passed; this proves host cleanup, not certification of every photographed action.
The user stopped Computer Use after the main window had been closed; no further UI input
was issued. Do not equate this documentation session with complete desktop release acceptance.

## Observed limitation

The 1.x retention-policy view failed with a server parse error for the generated
hyphenated database name. This is a legacy client identifier-quoting limitation, not
an image artifact. The README documents it. For the successful policy image only,
an empty `documentation` database was created inside the same owned 1.x test container
and the isolated profile was changed to select it. No production fix is claimed.

## Updating the images

1. Build the current checkout and start isolated sample servers with
   `./tools/test.ps1 -Suite Acceptance -Profile All -Configuration Debug`.
2. Use generated QA profiles only. For retention-dialog examples, use a simple database
   identifier until the legacy quoting issue is fixed. Never connect a personal profile
   just to obtain a screenshot.
3. Capture the actual manager, profile, query/export, 1.x administration and native
   resource windows. If the automation helper excludes tool windows, use a local
   test-host-only normal frame or capture them manually; preserve the production UI.
4. Inspect the complete image for credentials, personal metadata, unexpected windows,
   loading states and error popups before adding it. Do not synthesize UI or result values.
5. Close the host normally, verify owned-container cleanup and restore any temporary
   host instrumentation. Keep filenames/README alt text consistent and verify local links.

The older images one directory above remain examples of retained 1.x workflows.
