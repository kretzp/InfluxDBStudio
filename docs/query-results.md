# Common queries, editor and export (step 4)

`IQueryService.ExecuteAsync(QueryRequest, CancellationToken)` returns an owned,
disposable `QueryResult`: tables with statement IDs, group tags, ordered columns,
typed cells and partial-result status. The editor uses this contract directly;
future adapters need no `InfluxDbSeries` implementation. The compatibility extension
`QueryAsync` materializes detached legacy series only for existing callers.

The v1 adapter streams chunked HTTP responses, merging matching statement/schema/tag
tables. Grouping comes from response metadata, never from query text. Signed/unsigned
integers, nulls, booleans and Unicode survive caching and export. RFC3339 timestamps
retain up to nine fractional digits and normalize offsets to UTC. V1 floating-point
values follow its IEEE-754 double representation; the common model also supports
decimal and larger integers for future adapters.

The editor offers only languages declared by its session and capabilities. V1 offers
InfluxQL; OSS 2.x offers Flux and DBRP-backed InfluxQL. The Core adapter offers native
SQL and InfluxQL. See [OSS 2.x](influxdb-v2.md) and [3 Core](influxdb-v3-core.md).

Native Core JSON rows can omit null-valued properties. The parser builds a union of
column names in first-seen order and pads missing earlier/later values with null during
preview and streaming cache reads. Late columns cannot expand the preview beyond the
100,000-cell budget. Empty arrays have no schema; columns omitted from every row are
unknowable through this format. Native JSON lacks Arrow schema/type annotations:
value types are inferred, and timestamps without a timezone stay exact strings rather
than being guessed as local time or rounded by DateTime parsing.
Execution runs off the UI thread, with cancellation and a configurable timeout.
Cancellation/timeout/error rejects the new result, retaining the previous result.
Closing a query tab cancels its work and disposes its cache.

Defaults: 1,000 preview rows across all tables, 100,000 preview cells, 30-second
timeout, 256 MiB response/cache limit and 100 distinct tables. The editor exposes
preview rows, timeout and MiB limit; programmatic requests may set the table limit
up to 1,000. Exceeding a response/cache/table limit fails explicitly rather than
accepting a silently truncated result. Server partial flags and preview truncation
are displayed separately. The virtual list displays at most 64 columns, with bounded
header/cell text; full values and columns remain available in exports.

Full rows are stored in uniquely owned **plaintext temporary files** under the
current user's temporary directory, not in the protected credential vault. Normal
replacement/tab close/disposal removes them. Abrupt process termination can leave
files behind. Preview limits bound UI memory, not exported row counts.

CSV uses RFC4180 quoting and invariant numeric formatting. Per-table JSON keeps the
existing object-array shape; duplicate column names receive unique export names.
Selected export includes selected preview rows. Full export streams every cached row,
without executing the query again. Optional CSV tag columns retain group metadata.
The editor's JSON bundle includes all tables, original/export column names, types,
tags, statement IDs and completion status. Atomic file replacement preserves an
existing destination if export fails or is cancelled.

Tests cover fixtures, actual WinForms controls on STA message loops, HTTP cancellation,
cache cleanup, precision, CSV quoting and atomic exports. Two real InfluxDB 1.8.10
cases (anonymous/authenticated) query 2,505 nanosecond points across multiple chunks
and groups, then export all rows despite a two-row preview.
