# InfluxDB 3 Core: reading, schema, SQL and InfluxQL

Select **3.x / Core**, enter the full endpoint URL (normally port **8181**), choose
**API token** authentication and enter a token. Organization, bucket and retention
policy fields do not apply. Strict TLS validation and the protected credential store
remain in effect. Tokens are sent only in the Bearer header, never in URLs or exports.

Enter **Database** to bypass database discovery. This supports endpoints where listing
is not permitted; SQL/InfluxQL can still run against a known database. Without a manual
database the connection lists active databases through `GET /api/v3/configure/database`.
HTTP 401/403/404 remains a permission/missing-endpoint error; the adapter does not switch
to Enterprise, Cloud, v2 or the v1 query endpoint.

Expand a database to list user tables using `information_schema.tables` filtered to
the `iox` schema. The editor starts with SQL and a five-minute time predicate. It offers
only **SQL** and **InfluxQL**; queries are not translated between languages:

- SQL: `POST /api/v3/query_sql`.
- InfluxQL: `POST /api/v3/query_influxql`.
- Columns / schema: SQL against `information_schema.columns`, including names, types
  and nullability. This action shows all columns rather than claiming v1 field parity.
- Tag keys: native InfluxQL `SHOW TAG KEYS`.
- Tag values: native InfluxQL `SHOW TAG VALUES`; replace the editable `tag_key`
  placeholder with the desired tag key before running.

Ping/Test validates credentials using `SELECT 1` on a configured database (or database
listing when none is set), then health. A reported version is recorded if provided in
the health response header; otherwise the profile keeps its version unknown.

## Result fidelity and limits

The requested native JSON format is an array of row objects, including for InfluxQL;
it is normalized into the shared cached table model. Core omits null-valued properties.
The client preserves late columns and fills absent values with null, including earlier
cached rows. Integer values up to UInt64 max, booleans, Unicode and fractional timestamp
text survive the cache and full CSV/JSON export. Cancellation, timeout and cache/response
limits reject partial results and preserve previous results. No query is rerun for export.
See [common results](query-results.md) for temporary-cache ownership and display limits.

JSON has no Arrow schema metadata. Small unsigned numbers are indistinguishable from
signed positive numbers; an all-null omitted column or an empty result's column schema
cannot be reconstructed from this response. The separate schema view provides declared
table types. Timestamp strings without a timezone remain unchanged, preserving all
nine fractional digits; the client does not infer a timezone for arbitrary expressions
or timestamp-looking strings. Native JSON also provides no v1-style series grouping
metadata. Duplicate properties, malformed/truncated JSON and trailing content fail
explicitly and remove the incomplete cache.

Core's query-file and memory limits remain server-controlled. A file-count limit is
not a universal fixed time limit: with the documented default 432 files / ten-minute
generation duration, the reachable range is often around 72 hours and depends on
ingestion/file layout. Use bounded time predicates; the editor/profile explicitly
indicate these limits. Server errors remain errors, without automatically shortening
the query, dropping rows, changing editions or altering server settings.

Step 7 adds [native database/table administration](native-administration.md), including
verified database-retention changes and additive table columns in Core 3.12.0. Point
ingestion and token/user-management UI remain separate work. The pinned Core release
uses admin tokens; disabled administration buttons do not turn such a token into a
server-enforced read-only token. Other editions and their token/permission models are
not claimed as verified by the Core tests.

## Reproducible verification

```powershell
.\tools\test.ps1 -Suite Unit
.\tools\test.ps1 -Suite Integration -Profile V1
.\tools\test.ps1 -Suite Integration -Profile V2
.\tools\test.ps1 -Suite Integration -Profile V3
# Repeat with -Configuration Release.
.\build.ps1 -Configuration Debug
.\build.ps1 -Configuration Release
```

Core tests pin `influxdb:3.12.0-core@sha256:624d69bca6bf6fb174aca5a974e1d96e5c5486994e6ae35bc9b4fe02b9520076`.
The harness owns a fresh loopback-only server with memory storage and a random temporary
offline admin token. It copies the token file into the container, immediately removes
the host file, and restores process environment/cleans its exact container and anonymous
volumes in `finally`. It never uses real settings, credentials or existing databases.
Tests seed points independently of the application and verify SQL, InfluxQL, discovery,
schema, nulls/types/precision, empty/error results, invalid tokens and full exports.
Unit fixtures additionally verify denied listing/manual access, no fallback on 404,
actual HTTP cancellation/timeouts, sparse late columns and UI disposal.

Protocol references: [v3 query API](https://docs.influxdata.com/influxdb3/core/query-data/execute-queries/influxdb-v3-api/),
[database API](https://docs.influxdata.com/influxdb3/core/api/database/),
[information schema](https://docs.influxdata.com/influxdb3/core/reference/sql/information-schema/),
[query-file limit](https://docs.influxdata.com/influxdb3/core/reference/config-options/#query-file-limit),
[offline tokens](https://docs.influxdata.com/influxdb3/core/admin/tokens/admin/preconfigured/).
