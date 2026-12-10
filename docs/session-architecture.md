# Session and capability boundary (step 2)

The authoritative contracts live in `Data/IInfluxSession.cs` and `Data/ServerProfile.cs`.
All participants share the same assembly/runtime; no generated HTTP contract is needed.

`InfluxDbClientFactory.CreateSession` returns an owned `IInfluxSession` with:

- an explicit generation/edition profile; version is initially unknown and records the
  reported version after a successful ping without auto-switching adapters;
- an immutable capability set describing adapter support, not current user permissions;
- `IQueryService` and `ICatalogService` for common operations;
- `IDisposable` ownership of its HTTP client/handler.

`V1/LegacyV1`, `V2/OssV2` and `V3/V3Core` are implemented. Unknown and mismatched profiles fail before
creating a transport; they never fall back to v1. Step 3 now provides explicit profile
selection/persistence and protected credentials; old connections default to v1 only
through the legacy importer. See [connection profiles](connection-profiles.md).
`V2Session` implements only common query/catalog contracts, using strict TLS and
token authentication. It has no legacy administration facade. The connection tree,
query editor and schema actions use sessions; v1 management controls retain their
guarded legacy client. See [OSS 2.x](influxdb-v2.md) for DBRP and permission behavior.
`V3CoreSession` likewise implements only common query/catalog contracts, using strict
TLS and Bearer authentication. SQL and InfluxQL use their native v3 endpoints; a
missing endpoint remains a Core error, never a request to another edition/API.
See [Core reading and schema](influxdb-v3-core.md) for JSON and edition limits.
Step 7 adds optional `IBucketAdministration` and `ICoreAdministration` contracts and
separate native capabilities. They never inherit `InfluxDbClient` or enable its v1
management commands. Session-owned resource snapshots prevent cross-session targets;
native UI confirmation shows endpoint, generation/edition and full resource identity.
See [native administration](native-administration.md) for scopes and concurrency limits.
Query execution now uses the common request/table/value model introduced in step 4.
See [query results and export](query-results.md) for limits and ownership.

`V1Session` composes the internal legacy adapter and exposes `IV1Administration`.
Its `LegacyClient` is the guarded facade itself, never the underlying adapter.
`InfluxDbClientFactory.Create` remains a compatibility bridge for existing controls.
Every legacy method/overload checks a capability before calling the adapter. Shared
catalog/query operations pass through the same gates. Unknown capabilities are denied.
Creating an administrator also requires the privilege-management capability.

The main query editor uses `Session.Queries`; tree catalog rendering uses
`Session.Catalog`. The remaining v1 views continue through the legacy bridge. New
adapters must implement only the common and applicable optional services; they must
not provide empty v1 admin stubs to satisfy `InfluxDbClient`.

Toolbar, file/query menu and all server-action context menus recompute their state
from both the selected resource and capabilities. Query execution instead uses the
active tab's session/capability. New-query/double-click, keyboard/menu dispatch and
embedded admin commands also check capabilities before opening dialogs or sending
requests. Embedded controls recompute when their client or selection changes.
Local disconnect and result export do not require a server capability.

Capabilities are not an authorization boundary and do not parse/rewrite free-form
InfluxQL. A server may reject a supported operation with 401/403; that error is passed
through and never converted to an unsupported feature or used to alter capabilities.
Tests can narrow a facade's immutable support set to validate these distinctions.

TLS handling uses a separate `ConnectionTlsPolicy` and `HttpClientHandler` for each
connection. Production code never installs `ServicePointManager` callbacks. Strict
policies reject every certificate error; missing certificates are always rejected.
The existing application menu preference seeds new v1 policies and updates active
v1 policies only. It is not a default for future v2/v3 adapters. Like any TLS validation
setting, a change applies at the next handshake; existing pooled TLS connections are
not revalidated. If immediate revocation is needed, disconnect and reconnect.
Automatic HTTP redirects and cookies are disabled to keep credentials within the
configured endpoint. Configure the final server URL rather than a redirect endpoint.
Sessions are disposed when disconnecting, closing the application or finishing a
connection-dialog test/ping. No new NuGet dependency is needed for this boundary.
