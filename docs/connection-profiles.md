# Connection profiles and protected settings (step 3)

The connection editor now records generation/edition, full HTTP(S) endpoint, auth
mode, username and optional database/DBRP alias, retention policy, organization/ID
and bucket/ID. Reverse-proxy base paths are supported. URL userinfo, query strings
and fragments are rejected. OSS 2.x and 3 Core support reading, schema and queries.
See [OSS 2.x setup](influxdb-v2.md) and [3 Core setup](influxdb-v3-core.md).

`Test` validates the configured 1.x, OSS 2.x or Core credentials and catalog access.
Core uses a database-scoped read-only SQL probe when a database is configured,
otherwise database discovery; health alone does not establish token access.
For 2.x, `Ping` validates token access with a bucket-free Flux query and reads server
health/version; for 1.x it retains the version/latency check. `Detect` sends only a read-only, credential-free
`GET <base>/ping` with strict TLS validation. It reports a version hint or permission/
unknown result, never changes the selected profile, never creates server resources,
and does not guess alternate endpoints or credentials. A 401/403 is not treated as
evidence that a generation is unsupported.

## Storage

The application uses a stable, per-user folder independent of executable version:

```text
%LOCALAPPDATA%\InfluxDBStudio\Profiles\
    settings.json
    <random-guid>.secret
    legacy-<random-guid>.backup
    previous-settings.backup
```

`settings.json` has `SchemaVersion: 2` and contains metadata and opaque secret
references, never password/token fields. Host/port/SSL fields remain for old-profile
compatibility, with the full endpoint taking precedence. Username is non-secret
metadata. Password and token are runtime-only properties excluded from all normal
JSON serialization.

`.secret` records and `.backup` snapshots use Windows DPAPI `CurrentUser`, with
application-specific entropy. They are decrypted under the current Windows user's
profile, not using an application-wide embedded encryption password. Availability
after moving machines/accounts depends on that user's DPAPI keys. A missing, copied
from another user, or corrupted secret does not cause anonymous fallback: the profile
retains its auth mode and requires credentials again.

Each secret record is immutable and bound to generation, edition, auth mode,
endpoint, username and organization. Changing those values prevents reuse of cached
or stored credentials. The editor clears its secret input on such changes. Database/
bucket selection within the same principal does not transfer a secret to another
server. Editing a password clears the old reference; saving an empty field therefore
does not silently resurrect the previous password. Superseded encrypted records are
retained for backups; this change does not implement automatic vault garbage collection.

The v1 transport removes the old library's `u`/`p` query parameters and uses an HTTP
Basic authorization header. Credentials are no longer put into request URLs. The
transport preserves proxy paths and blocks redirects to other endpoints. Unexpected
exceptions are reported/logged without raw exception dumps or request URLs. This is
not a change to the server's authentication configuration.

## Migration and failures

Migration happens on the next normal application load, not during the build/tests:

1. Read the current legacy .NET settings; only use .NET's previous-version upgrade
   when no current-version configuration exists.
2. Parse all profiles/preferences. Missing generation/edition in a legacy document
   means 1.x. Unknown generations, enum values, mismatched editions, unsupported
   schema versions, duplicate IDs and malformed JSON fail without overwriting data.
3. Encrypt an immutable copy of the complete legacy JSON snapshot with DPAPI.
4. Write new, unique encrypted secret records. Commit metadata through a flushed
   temporary file plus atomic replace/move. Previously referenced records remain.
5. Only after that commit, clear `ConnectionsJson` in the current legacy configuration.
   A pending marker allows this cleanup to be retried if it fails. Saves are blocked
   while cleanup is pending. A failure after cleanup is recoverable from the committed
   metadata, encrypted records and protected migration snapshot.

A failed edit/import does not replace the runtime profile list or committed metadata.
Ordinary saves will not overwrite malformed/newer settings. Preference saves happen
only after loading. After a successful profile edit/import, affected old sessions are
closed so their old endpoint/credentials cannot remain active unnoticed.

Older version directories, manually copied configuration files, old exports and old
logfiles outside the current configuration are **not recursively searched or erased**.
They may still contain historical plaintext. Only the current legacy configuration
is retired by this migration. Keep historical files under appropriate user control.

## Export, import and recovery

- Export produces schema-2 JSON **without secrets or usable local secret references**.
- Import accepts old exports with inline passwords, migrates them through the vault,
  and strips every incoming secret reference. A foreign file cannot select a secret
  already stored for the local user.
- A secret-free import prompts for the missing credentials when editing/connecting;
  missing secrets never silently select anonymous authentication.
- `File → Restore previous settings` restores the encrypted previous snapshot (or
  initial migration snapshot if there is no previous snapshot), after explicit user
  confirmation. It closes open connections after a successful restore. The current
  metadata is protected before replacement; referenced old records are retained.
- Do not delete `.secret` files while their settings/backups may be needed. Old app
  versions cannot read the protected format. Returning to an old binary requires
  rebuilding appropriate 1.x profiles and re-entering credentials; never silently
  downgrade or export plaintext secrets to make that happen.

Tests use fake legacy settings and isolated in-memory/file stores, including real
DPAPI encryption/decryption, failed writes at each migration boundary, recovery,
malformed/unknown inputs, absent/corrupted records, secret-free exports, malicious
imported references, profile switching, proxy paths and credential-free detection.
They never open the user's real settings or credential folder. UI tests remain xUnit
WinForms component tests on STA threads, not full desktop click automation.
