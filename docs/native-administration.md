# Native resources (step 7)

Select a connected OSS 2.x or Core node and choose **Native resources…** from the
toolbar or connection context menu. Existing 1.x dialogs and commands remain unchanged;
they do not become native v2/v3 operations. Native actions have separate optional
services and capabilities. Capability support describes the adapter, not token rights:
the server remains responsible for authorization and 401/403 is shown as a failure.

## OSS 2.7.12

- Refresh buckets in the profile's exact organization (resolved ID, not an arbitrary
  first organization). Resource rows display bucket ID, organization ID and retention.
- Create a bucket; rename it or change its retention. Durations are whole seconds;
  **0 means infinite** for OSS 2.x. Existing shard-group duration is preserved when
  editing an existing finite retention rule.
- Delete a bucket after reviewing its ID and dependent mappings; this deletes data.
- Select a bucket and read its DBRP mappings. Create an explicit database/RP mapping,
  change RP/default routing, or delete an explicit mapping. A default mapping can
  alter queries which omit the RP. Database/bucket reassignment is not silently folded
  into PATCH: the supported change is RP/default on the selected mapping ID.
- System buckets and virtual mappings are read-only. Query execution itself still
  never creates a mapping or changes routing.

Manual profile bucket names are not automatically renamed or removed when resources
change. Edit the connection profile after a rename/delete if it still points at the old
name. Management listing can need more rights than querying a manually configured
bucket; failure in this dialog does not disable that existing read path.

## Core 3.12.0

- List/create/delete databases. Retention uses **none** for infinite, or a positive
  duration such as `7d`. Zero is rejected by this UI/service: in Core it means immediate
  expiration, unlike OSS 2.x's infinite retention.
- Change database retention through PUT, or remove it through the native retention
  DELETE endpoint. The actual pinned 3.12.0 server accepts this, despite older Core
  documentation calling retention immutable. Tests verify a two-hour-old point stops
  appearing after changing retention to one hour, not just HTTP success.
- Select a database to list/create/delete tables. Specify tags one per line and fields
  as `name:type`, using `utf8`, `int64`, `uint64`, `float64`, or `bool`.
- Add columns through the native table PATCH endpoint. This is additive; existing
  names/types are not replaced. Reserved `time` and duplicate column names are rejected.
  The existing Columns/schema action can reread declared column types.
- Core system databases/tables are protected. Native deletes use the default soft
  deletion behavior, without forcing immediate hard deletion. Data becomes unavailable;
  the UI offers no undo. Renamed soft-deleted entries can remain visible until the
  server's hard deletion removes them.

Database listing may not report the current retention. The dialog says **not reported**
and requires an explicit new value, rather than inventing the old value. This release's
Core test topology uses admin tokens, not a fictional Core read-only token. Real invalid
tokens and HTTP 401/403 fixtures verify rejection paths. No token/user management,
Enterprise table-retention settings or complete administrative parity is claimed.

## Review, ownership and outcomes

Every mutation requires a separate **Review… / confirmation** step. The final message
shows generation/edition, full credential-free server URL, organization/resource IDs or
database/table names, and the concrete requested values. Names are quoted to keep
embedded separators/newlines from disguising identity. Cancel is the default choice.
Retention shortening, destructive deletion and DBRP/default-routing impact are explained.

Resource snapshots belong to one live session and cannot be passed to another session
or used as another resource kind. Before changing/deleting an OSS bucket or DBRP mapping,
the service rereads its current identity and rejects a stale snapshot. This is a
best-effort check, not an atomic server transaction: concurrent changes after the check
remain possible. Core APIs address resources by database/table name and expose no
generation ID for detecting a concurrently recreated name. Avoid simultaneous resource
management from multiple clients when this distinction matters.

The dialog disables actions/selections while a request runs, preventing double dispatch,
and waits for the current action before closing. Requests have a 30-second timeout and
bounded responses. There is **no automatic mutation retry** or fallback to another API.
After timeout/network/response failure the server outcome can be uncertain; refresh and
verify before retrying. Failed 401/403/409 responses do not silently change capabilities.
The parent session remains owned by the main connection when the dialog closes.

## Verification

Unit/STA tests cover confirmation identity, cancelled confirmation issuing no mutation,
busy-state serialization, capability states, snapshot/session/kind isolation, system and
virtual resources, shard-duration preservation, scoped/encoded native routes and error
responses without retries. Real OSS integration covers full bucket/retention/DBRP
lifecycles and read-only rejection of create/edit/delete/mapping actions. Core integration
covers create/read/change/delete, retained-data query behavior, additive columns and
unrelated resources staying intact. These are isolated loopback test servers, not real
user data; UI tests are component tests rather than full native click E2E.

References: [OSS buckets](https://docs.influxdata.com/influxdb/v2/api/buckets/),
[DBRP PATCH](https://docs.influxdata.com/influxdb/v2/api/dbrps/),
[Core database endpoints](https://docs.influxdata.com/influxdb3/core/api/database/),
[Core table endpoints](https://docs.influxdata.com/influxdb3/core/api/table/).
