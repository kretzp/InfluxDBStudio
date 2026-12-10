# InfluxDB OSS 2.x: reading, schema and queries

Select **2.x / OSS**, enter the full endpoint URL, **API token**, and organization
name or ID. The ID takes precedence if both are provided. Strict certificate checks
apply; the legacy v1 certificate preference does not disable v2 validation. Credentials
continue to use the existing protected settings store, not URLs or exports.

A connection represents one organization. Create separate profiles for additional
organizations. Bucket discovery is scoped to the selected organization and paginated.
Set **Bucket** to a known bucket name to bypass discovery entirely. This supports
restricted read tokens; entering an organization name or ID never requires listing
all organizations for Flux. Bucket ID is optional metadata used for DBRP discovery;
enter the bucket name for manual navigation/schema access.

Expand a bucket to browse measurements. Schema functions show measurements, tag keys,
field keys and tag values seen in the last **30 days**. Schema actions open editable
Flux queries, so the time range can be changed. For tag values, replace the `tag_key`
placeholder with a tag key, then run the query. A bucket can contain older data even
when this schema window is empty. The query editor starts with a five-minute range.

Flux executes directly through `POST /api/v2/query`; the editor offers Flux and
InfluxQL, without rewriting between them. Annotated CSV is streamed into the shared
typed cache, retaining result/table identities, group metadata, defaults, signed and
unsigned integers, nulls and nanosecond timestamps. Empty tables retain declared
schema; CSV errors after HTTP 200 invalidate the entire new result. Binary values
remain base64 strings and duration values retain nanoseconds; `sourceType` in bundle
column metadata retains their Flux distinction. Preview/cache limits, cancellation,
timeouts and full CSV/JSON export follow the [common query model](query-results.md).

## InfluxQL and DBRP

InfluxQL uses `/query` with a database/retention-policy mapping to a bucket. The
query adapter never automatically creates or modifies mappings. Explicit management
is available separately through [Native resources](native-administration.md). If discovery returns exactly one visible
mapping for the selected bucket, it uses that mapping, including server-provided
virtual mappings. Multiple mappings require explicit database/RP selection.

To bypass organization/bucket/DBRP listing, enter the matching **Bucket**, **Database /
DBRP alias**, and **Retention policy** in the profile. A read-only `SHOW MEASUREMENTS
LIMIT 1` verifies that context before the requested query is sent. The database/RP
is bound to the profile's manual bucket and cannot be reused for another selected
bucket. Without listing rights, the user must ensure those configured names identify
the intended bucket.

**Use a token belonging to the selected organization for InfluxQL.** In OSS 2.7.12,
the v1-compatible query endpoint uses the token's organization; an operator token
from another organization cannot be redirected by the profile's Flux organization
selection. Flux can select its organization explicitly. Integration tests exercise
multiple organizations with organization-scoped read/discovery tokens.

HTTP 401/403 during discovery is reported as a permission failure and leaves Flux
available. An empty mapping list means **no visible mapping**: the server can filter
lists without an error, so it cannot prove that no mapping exists. The message asks
for manual configuration or administrator verification. OSS 2.7.12 may expose DBRP
mappings to a bucket-read token without an explicit DBRP grant; the client neither
requires that grant nor assumes all servers behave identically. Empty organization
lists likewise do not prevent manually configured queries.

Step 7 adds native bucket/retention and explicit DBRP management; point-write and
user/token-management UI remain separate work. Capability checks disable the v1 administrative actions for v2 sessions. Free-form
queries are subject to server token permissions; use read-only tokens for read-only
work. This is verified against **OSS 2.7.12**, not every 2.x edition or InfluxDB Cloud.

## Verification

```powershell
.\tools\test.ps1 -Suite Unit
.\tools\test.ps1 -Suite Integration -Profile V1
.\tools\test.ps1 -Suite Integration -Profile V2
# Each command also accepts -Configuration Release.
.\build.ps1 -Configuration Debug
.\build.ps1 -Configuration Release
```

V2 tests own a disposable loopback-only server with the pinned official image
`influxdb:2.7.12@sha256:b8d940ca9376f85118260f5b6bd236b8a00b1749c3350c5578d4cde8e27f31f2`.
They create isolated organizations/buckets/tokens, seed points independently of the
application, and cover read-only/invalid tokens, schema, tables/types/precision/export,
empty/error results, DBRP discovery/ambiguity/manual contexts and restricted listing.
The harness cleans its exact containers and anonymous volumes in `finally` and does
not use existing settings, credentials or servers.

Protocol references: [Annotated CSV](https://docs.influxdata.com/influxdb/v2/reference/syntax/annotated-csv/),
[Query API](https://docs.influxdata.com/influxdb/v2/api/query/),
[DBRP API](https://docs.influxdata.com/influxdb/v2/api/dbrps/).
