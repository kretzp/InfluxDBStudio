# InfluxDB Studio
**InfluxDB Studio is a UI management tool for [the InfluxDB time series database](https://www.influxdata.com/time-series-platform/influxdb/).**

The Windows desktop client runs on **.NET 10** and supports InfluxDB **1.x**, **OSS 2.x**
and **3 Core** through version-specific sessions. Query tabs stay attached to their own
connection, so different server generations can be open at the same time.

Implemented features include schema browsing, InfluxQL/Flux/SQL queries, bounded result
previews, complete cached CSV/JSON exports, protected connection profiles, 1.x retention
policies/statistics/query management and native OSS 2.x/Core resource administration.
There is no dedicated point-writing, token-management or user-management UI for 2.x/Core.
Other editions (Cloud, Enterprise and Clustered) are outside this project's qualification scope.

## Table of Contents

- [Supported versions and commands](#supported-versions-and-commands)
- [Installation](#installation)
  - [Building with .NET 10](#building-with-net-10)
  - [Regression tests](#regression-tests)
- [Managing Connections](#managing-connections)
  - [Connection Settings](#connection-settings)
- [Connecting to a Server](#connecting-to-a-server)
- [Working with Connections](#working-with-connections)
  - [Showing Server Diagnostics](#showing-server-diagnostics)
  - [Managing Retention Policies](#managing-retention-policies)
  - [Showing Server Statistics](#showing-server-statistics)
  - [Listing Running Queries](#listing-running-queries)
  - [Stopping Long Running Queries](#stopping-long-running-queries)
- [Native resources for OSS 2.x and Core 3](#native-resources-for-oss-2x-and-core-3)
- [Working with Databases](#working-with-databases)
  - [Creating a Database](#creating-a-database)
  - [Dropping a Database](#dropping-a-database)
  - [Running a Database Query](#running-a-database-query)
  - [Exporting Database Query Results](#exporting-database-query-results)
  - [Creating Continuous Queries](#creating-continuous-queries)
  - [Continuous Query Dialog](#continuous-query-dialog)
  - [Running a Backfill Query](#running-a-backfill-query)
  - [Run Backfill Query Dialog](#run-backfill-query-dialog)
- [Working with Measurements and Series](#working-with-measurements-and-series)
  - [Running a Measurement Query](#running-a-measurement-query)
  - [Exporting Measurement Query Results](#exporting-measurement-query-results)
  - [Showing Tag keys](#showing-tag-keys)
  - [Showing Tag Values](#showing-tag-values)
  - [Showing Field Keys](#showing-field-keys)
  - [Showing Series](#showing-series)
  - [Dropping Measurements](#dropping-measurements)
  - [Dropping Series](#dropping-series)
- [Working with Users and Privileges](#working-with-users-and-privileges)
  - [Showing Users](#showing-users)
  - [Managing Users](#managing-users)
  - [Managing Privileges](#managing-privileges)
- [Application Settings](#application-settings)
  - [Settings Overview](#settings-overview)
  - [Exporting Settings](#exporting-settings)
  - [Importing Settings](#importing-settings)
  - [Restoring Previous Settings](#restoring-previous-settings)
- [Further documentation](#further-documentation)
- [License](#license)

## Supported versions and commands

| Server profile | Query languages | Browse | Administration |
|---|---|---|---|
| InfluxDB 1.x | InfluxQL | Databases, measurements, tags, fields, series | Legacy database/user/privilege dialogs, retention policies, continuous queries/backfill, running queries, statistics and diagnostics |
| InfluxDB 2.x / OSS | Flux; InfluxQL through an existing DBRP mapping | Organization-scoped buckets and measurement schema | **Native resources…**: buckets, retention and explicit DBRP mappings |
| InfluxDB 3.x / Core | SQL and native InfluxQL | Databases, tables and columns | **Native resources…**: databases, retention, tables and additive columns |

The regression matrix uses **1.8.10**, **OSS 2.7.12** and **Core 3.12.0**. It does not
certify every version sharing the same major number. A supported command can still be
rejected by the server's permissions. Disabled commands indicate profile/capability or
selection restrictions; the client does not emulate unsupported 1.x administration on 2.x/Core.
See [OSS setup and DBRP](docs/influxdb-v2.md) and [Core setup and limits](docs/influxdb-v3-core.md).

## Installation

Historical upstream binaries predate the .NET 10/multiversion port. Build this checkout
for the features documented here; an old upstream release is not this application version.

Build on Windows with the **.NET 10 SDK** (`global.json` selects a stable 10.0 SDK).
The application targets `net10.0-windows` and retains its WinForms interface.
Running a framework-dependent build requires the **.NET 10 Desktop Runtime**.
Visual Studio is optional; the SDK builds both projects.

### Building with .NET 10

From PowerShell in the repository root, run:

```powershell
.\build.ps1
.\build.ps1 -Configuration Release
```

The script restores both SDK-style projects in locked mode and rebuilds with warnings
as errors. NuGet access is required for the initial restore. Output remains in
`src/CymaticLabs.InfluxDB.Studio/bin/Debug/` or `bin/Release/`; start `InfluxDBStudio.exe`.
Deploy the **whole output directory**, including DLLs, `runtimes/`, `.deps.json` and
`.runtimeconfig.json`; the EXE alone is an apphost and is not sufficient.
Both projects have committed transitive `packages.lock.json` files. NuGet vulnerability
auditing remains enabled. Framework compatibility packages and `packages.config` are no
longer used. The maintained Scintilla5.NET editor replaces the Framework-only wrapper.
See [the .NET 10 migration notes](docs/dotnet10-migration.md) for compatibility and validation.

### Regression tests

Run `./tools/test.ps1 -Suite Unit` for HTTP fixtures, legacy connections, and result/export tests.
Run `./tools/test.ps1 -Suite Integration -Profile V1` for isolated InfluxDB 1.8.10 tests
(requires a running Linux Docker engine). Both suites also accept `-Configuration Release`.
Use `-Profile V2` for OSS 2.7.12 and `-Profile V3` for Core 3.12.0 integration tests.
See [tests/README.md](tests/README.md) for the pinned image, coverage, prerequisites,
cleanup behavior, and known legacy limitations. Both solution builds include the test project
and treat warnings as errors.

For the complete local Debug/Release and live-server matrix, use:

```powershell
./tools/verify.ps1 -AllProfiles -WarningsAsErrors
```

This also audits both dependency lock files and writes JSON/Markdown/XML reports and
application hashes under the test project's `TestResults/`. It does not replace manual
desktop review. [Migration validation](docs/dotnet10-migration.md) and
[release qualification](docs/release-qualification.md) distinguish local checks, historical
desktop observations and remote CI. See [the documentation index](#further-documentation).

## Managing Connections

Upon running **InfluxDBStudio.exe** you will be prompted with the **Manage Connections** dialog. This window will let you create, edit, and delete InfluxDB server connections.

![Connection manager with isolated profiles for all three server generations](docs/img/current/connections.jpg)

Press the **Create** button to add your first InfluxDB connection using the **Connection Setting** dialog.

### Connection Settings

Choose **Create**, or select an existing profile and choose **Edit**. Configure:

| Field | How to use it |
|---|---|
| **Name** | A label for this connection, shown in the manager and connection tree. |
| **InfluxDB generation / Edition** | Select 1.x / Legacy, 2.x / OSS, or 3.x / Core before entering credentials. |
| **Server URL** | Full HTTP(S) URL including an explicit port when needed, for example `http://localhost:8086` or `http://localhost:8181`. Reverse-proxy base paths are supported. Do not embed credentials, query strings or fragments. |
| **Authentication / Username / Password / API token** | 1.x supports anonymous access or username/password; OSS 2.x and Core use API tokens. Use the rights needed for your intended actions. |
| **Database / DBRP alias** | Optional known 1.x/Core database; avoids database discovery. On OSS 2.x this is the InfluxQL DBRP alias, not the bucket name. |
| **Retention policy** | Optional OSS 2.x InfluxQL mapping context. |
| **Organization / Organization ID** | OSS 2.x only. The ID takes precedence if both are entered. One profile represents one organization. |
| **Bucket / Bucket ID** | OSS 2.x only. Enter a known bucket name to bypass discovery; the optional ID helps DBRP discovery. |

![Current connection profile dialog with token input masked](docs/img/current/profile-oss2.jpg)

**Test** checks credentials and the configured catalog/database context. **Ping** reports
connectivity/version where available and uses a credential-aware probe on OSS/Core.
**Detect** makes a credential-free, read-only `/ping` request and reports a version hint;
it does not change the selected generation or guess credentials. A forbidden response
is a permission problem, not proof that the server generation is unsupported.
**Save** stores the profile locally; it does not create server resources.

Changing the server URL, generation, edition, authentication principal or organization
clears the credential input. Re-enter the password/token for the new identity. Secrets
use Windows DPAPI for the current user; see [protected profiles](docs/connection-profiles.md).

## Connecting to a Server

Once you have created at least one connection, select it in the **Manage Connections** dialog and press the **Connect** button.

Use **Connections → Manage** to connect additional profiles. In OSS 2.x, tree resources
are buckets; in Core they are databases/tables. Each query tab retains its original
session even if you select another server in the tree.

After pressing the **Connect** button you will see the **the main application window**. The list of active connection(s) is located in the tree view to the left. This window is where perform most of your interactions with the various InfluxDB connections that you have chosen to connect to. You can launch the **Manage Connections** dialog again at any time by pressing the toolbar button in the top-left corner or by selecting from the application menu **Connections** → **Manage**.

![Current editor with a real Core SQL result and isolated multiversion connections](docs/img/current/query-editor.jpg)

_Explore databases and measurements by using the tree view in the left panel._

## Working with Connections

The legacy commands in this section apply to **1.x**. For 2.x/Core, use
[Native resources](#native-resources-for-oss-2x-and-core-3).

**Right-click** when you have a **Connection** node selected in the tree view. You will see a **context menu** of available commands for the server. These commands are also available at the top of the application in **the toolbar**. Find the corresponding **toolbar button** by matching its icon to the **context menu** command.

![Connection Commands](docs/img/Connections_ContextMenu.png?raw=true "Connection Commands")

The following connection commands are available:

 * **Refresh** - Refreshes the connections data; refetches database information from the server.
 * **Create Database** - Creates a new database on the server.
 * **Show Users** - Lists users on the server and provides a user management interface.
 * **Show Retention Policies** - Lists and manages retention by database.
 * **Show Statistics** - Displays the statistic groups returned by `SHOW STATS`.
 * **Show Queries** - Lists current server queries and can terminate a selected query.
 * **Diagnostics** - Shows server diagnostics including runtime, version, uptime, etc.
 * **Disconnect** - Closes the connection and removes it from the active connection list.
 
### Showing Server Diagnostics

To show connection diagnostics **right-click** or use **the toolbar button** to select the **Show Diagnostics** command:

![Show Diagnostics](docs/img/Connections_Diagnostics_2.png?raw=true "Show Diagnostics")
 
### Managing Retention Policies

For a 1.x connection choose **Show Retention Policies** from the connection toolbar
or context menu, then select a database in the tab's selector. A profile restricted to
one database shows only that database. The list shows policy name, duration, shard-group duration, replication
copies and whether the policy is the default.

- **Create Policy**: enter a new name, an InfluxDB interval (for example `7d`), replication copies
  and the default flag. For a single-node OSS server use replication **1**.
- **Alter Policy**: select a policy, change its duration/replication/default flag and choose
  **Update**. The existing policy name is read-only. Duration shortening can expire data.
- **Drop Policy**: select the policy and review the confirmation. Dropping it deletes the data
  stored under that policy. The UI can choose another existing policy as default when
  the previous default is cleared or dropped; verify the resulting list. The UI disables Drop when only one policy remains.

**Known 1.x dialog limitation:** the legacy retention client does not quote database
names consistently. A name containing a hyphen (for example `database-with-dash`) can
produce a server parse error. The screenshot uses `documentation`, a simple identifier.
For such names use correctly quoted InfluxQL in the editor/server tooling instead of
this dialog, for example `SHOW RETENTION POLICIES ON "database-with-dash"`.

![Retention policies for an isolated 1.x database](docs/img/current/retention-policies.jpg)

Use [native resource retention](#native-resources-for-oss-2x-and-core-3) on OSS 2.x/Core;
the 1.x policy dialog does not configure bucket or Core retention.

### Showing Server Statistics

On a 1.x connection choose **Show Statistics**. Select a statistic group in the drop-down;
only groups returned by that server are offered. Individual series appear in result tabs
with their tag metadata. This is a snapshot, not an automatically refreshing dashboard.
Use **Query → Run** / **Ctrl+R** on the active tab to fetch it again. Right-click a result
table for CSV/JSON export. **Show Diagnostics** is a separate runtime/version view.

![Server statistics from the isolated InfluxDB 1.x server](docs/img/current/statistics.jpg)

### Listing Running Queries

Select a 1.x connection and choose **Show Queries** from its context menu or the toolbar.
The tab displays **PID**, **Duration**, **Database** and **Query** from `SHOW QUERIES`.
Use **Query → Run** / **Ctrl+R** to refresh the snapshot. Short queries may finish before
the list appears; an empty list is normal. The server may require elevated privileges.
Selecting a row also displays its query text below the list.

![Running-query snapshot and selected query text on an isolated 1.x server](docs/img/current/running-queries.jpg)

The snapshot can include the `SHOW QUERIES` request itself; it may already be finished
by the time you inspect the row. The screenshot did not execute Kill Query.

### Stopping Long Running Queries

In the running-query tab, select the exact PID/query and choose **Kill Query**. This sends
`KILL QUERY` to the server immediately; this legacy action has **no extra confirmation**.
Select carefully and refresh to verify the result. It affects that server query, not all
queries on the connection. For cancelling your own active editor request, use **Cancel**
in the [query editor](#running-a-database-query) instead. OSS 2.x/Core do not expose this
1.x management tab.

## Native resources for OSS 2.x and Core 3

Select a connected OSS/Core **connection node**, then choose **Native resources…** in the
toolbar or connection context menu. This window manages the selected session's server
resources; it does not edit your saved connection profile.

**OSS 2.x:** refresh the organization's buckets, select a bucket, and create/edit/delete
buckets or inspect explicit DBRP mappings. Retention uses whole seconds; **0 means
infinite**. Use **Read DBRP mappings** for the selected bucket to create/edit/delete explicit
InfluxQL database/RP/default routing. System buckets and virtual mappings are read-only.

![Native bucket and DBRP management for OSS 2.x](docs/img/current/native-oss2.jpg)

**Core 3:** refresh databases, select a database and open its tables. Create databases
or tables, set retention, or add table columns. Retention accepts **none** for infinite
or a positive duration such as `7d`; **0 is rejected**, because it means immediate expiry
in Core. Specify tags one per line and fields as `name:type` (`utf8`, `int64`, `uint64`,
`float64`, `bool`). Column changes are additive, not a way to replace existing types.

![Native database management for Core 3](docs/img/current/native-core3.jpg)

Each mutation has a **Review… / confirmation** step showing the server and exact
resource identity; Cancel is the default. Core deletes use soft deletion but still make
data unavailable, with no UI undo. After an uncertain timeout, refresh before retrying;
there are no automatic mutation retries. A bucket rename/delete does not silently rewrite
your saved profile. See [native administration](docs/native-administration.md) for all
operations, server permissions, stale-resource checks and limits.

## Working with Databases

The create/drop/CQ/backfill dialogs below are **1.x** actions. Querying also applies to
OSS buckets and Core databases; use Native resources for their administration.

The following commands are available from the Database **context menu** and **toolbar buttons**:

  * **Refresh** - Refreshes the database data; refetches measurement/series information from the server.
  * **New Query** - Opens a new query tab where you can run custom queries and explore the results.
  * **Show Continuous Queries** - Allows you to list, create, and delete **Continuous Queries** for the database.
  * **Run Backfill** - Lets your run a **Backfill Query** that downsamples or processes data into new measurements.
  * **Drop Database** - Drops the current database from the server.

### Creating a Database 
 
To create a database, select the **Connection** where you would like to create the database and select **Create Database** from the **context menu** or **the toolbar button**. Next provide the name for the database to create and press the **Create** button:
 
![Create Database](docs/img/Connections_CreateDatabase_1.png?raw=true "Create Database")

The created database should now appear in the tree view on the left:

![Database Created](docs/img/Connections_CreateDatabase_2.png?raw=true "Database Created")

### Dropping a Database

To drop a database, select it in the tree view on the left. Then **right-click** or use **the toolbar button** and select **Drop Database**:

![Confirm Drop Database](docs/img/Databases_Drop_2.png?raw=true "Confirm Drop Database")

_Confirm that you would like to drop the selected database (**this is a permanent operation**)._

### Running a Database Query

Select a database (or OSS bucket / Core table), then **New Query** via the
context menu, toolbar or **Query → New**. Double-clicking a database expands its
measurements/tables; double-clicking a measurement/table opens its query.
Choose an offered **Language**, edit the text,
and run with **Ctrl+R**, the run button or **Query → Run**. Language availability follows
the tab's session: InfluxQL for 1.x; Flux / DBRP-backed InfluxQL for OSS; SQL / native
InfluxQL for Core. Queries are never translated automatically between languages.

The toolbar also provides:

| Control | Meaning / default |
|---|---|
| **Preview rows** | Rows retained for display across all result tables; default **1,000**. This does not add a server-side `LIMIT`. |
| **Timeout (s)** | Client execution deadline, default **30 seconds**. |
| **Cache (MiB)** | Response/cache limit, default **256 MiB**. Exceeding it fails the new result rather than silently truncating it. |
| **Cancel** | Cancels the active client request. Previous successful results remain on cancel, timeout or failure. Server-side termination is not guaranteed. |
| **Export result JSON** | Exports all cached tables with schema, types, tags and completion metadata. On a narrow window, look in the toolbar overflow menu. |

Use a bounded time range. Examples for a measurement/table named `temperature`:

```sql
-- 1.x InfluxQL
SELECT * FROM "temperature" WHERE time > now() - 5m
```

```flux
// OSS 2.x: replace example with your bucket name
from(bucket: "example") |> range(start: -5m)
  |> filter(fn: (r) => r._measurement == "temperature")
```

```sql
-- 3 Core SQL
SELECT * FROM "temperature" WHERE time > now() - INTERVAL '5 minutes'
```

The status shows received row counts and whether the preview is truncated or the server
reported partial data. Group/result tabs come from **server response metadata**, not from
searching for `GROUP BY` in the query text. Core JSON does not carry 1.x series grouping.
Closing a query tab cancels its request/export and releases its cached result; right-click
a tab to close it, all other tabs, or all tabs.

### Exporting Database Query Results

Right-click a result table and choose **Export All → CSV/JSON** for all **cached rows in
that table**, including rows beyond the preview. **Export Selected** writes only the
selected visible preview rows; use Ctrl/Shift-click to select them. **CSV with group tags**
adds group metadata. The toolbar's **Export result JSON** creates one bundle for **all**
tables with schema and completion metadata. Exports never rerun the query.

![Full-table and selected-row export choices, including CSV with group tags](docs/img/current/export-options.jpg)

CSV quotes commas, quotes and line breaks and uses invariant numeric formatting.
Per-table JSON is an object array; the bundle additionally retains column/type/group
metadata. Exports preserve full cached values, including columns/text not fully displayed.
Cancelled/failed file exports leave an existing destination unchanged.

Full results are cached in **plaintext temporary files** owned by the current Windows
user; closing/replacing results removes them normally, while a crash can leave files
behind. The preview has additional cell/column limits. See
[result fidelity and limits](docs/query-results.md) for nanosecond timestamps, JSON/CSV
representation and server partial results.

### Creating Continuous Queries

**Continuous Queries (1.x)** run at an interval that you specify and are often used to downsample data by averaging it or processing it as it streams in and dumping the downsample data into a new measurement.

To create and manage Continuous Queries, **right-click** or use **the toolbar button** and select the **Show Continuous Queries** command.

![Create Continuous Query](docs/img/Databases_CQ_2.png?raw=true "Create Continuous Query")

_Once the CQ tab opens, click the **Create CQ** button which will bring up the **Create Continuous Query Dialog**._

### Continuous Query Dialog

Use the dialog to design a new **Continuous Query**. Mouse over the **help tool tips** to learn more about the different form values.

![Create Continuous Queries Dialog](docs/img/Databases_CQ_3.png?raw=true "Create Continuous Queries Dialog")

_Once you are satisified with your CQ press the **Create** button to create and run your query. You can verify that the CQ is working by running queries against its destination measurement and exploring the data:_

![Continuous Query Created](docs/img/Databases_CQ_4.png?raw=true "Continuous Query Created")

### Running a Backfill Query
 
**Backfill Queries** are similar to **Continuous Queries** in that they are typically used to process or downsample data from one measurement into another.
The difference is that where as **Continuous Queries** run in realtime at a fixed interval and process incoming data inside a user-specified rolling time window,
**Backfill Queries** are typically only run once on older measurment data that is already stored in the database and outside of the CQ time window.

For example: imagine that you decided you needed to start downsampling data that you've already been collecting for months. You could create a **Continuous Query**
that would downsample the data every hour and average it on all new, incoming data. However since that would only begin downsampling new data, you might also consider
running a **Backfill Query** on the older historic data so that all data becomes downsampled both backwards and forwards through time.

To run a **Backfill Query** either **right-click** or click **the toolbar button** and select **Run Backfill**. The **Run Backfill Query Dialog** will open:

### Run Backfill Query Dialog

Use the dialog to design a **Backfill Query**. Mouse over the help tool tips to learn more about the different form values.

![Run Backfill Query Dialog](docs/img/Databases_Backfill_1.png?raw=true "Run Backfill Query Dialog")

Click the **Run** button when you are ready to run the backfill. Unless you receive an error message, the query has successfully run.
Check to see that the data exists in the destination measurement as expected:

![Backfill Query Results](docs/img/Databases_Backfill_2.png?raw=true "Backfill Query Results")

_If you don't see any data or your destination measurement was not created check your time ranges to make sure the **Backfill Query** did not operate on an empty result set._

## Working with Measurements and Series

Legacy series/drop commands below are **1.x-only**. OSS schema actions open editable Flux
queries over the last 30 days; Core uses columns/schema and native InfluxQL tag queries.
For **tag values** on OSS/Core, replace `tag_key` in the generated query and run it. An
empty schema window does not prove that older data is absent.

The following commands are available from the Measurement **context menu** and **toolbar buttons**:

  * **New Query** - Opens a new query tab where you can run custom queries and explore the results.
  * **Show Tag Keys** - Lists all tag names/keys that exist for the selected measurement/series.
  * **Show Tag Values** - Lets you explore the values of all tags keys.
  * **Show Field Keys** - Lists the names/keys of all fields in the measurement as well as their data types.
  * **Show Series** - Lists all Series that exist under the selected measurement.
  * **Drop Measurement** - Drops the selected measurement from the database.
  * **Drop Series** - Leaves the measurement but drops all series data from it.

### Running a Measurement Query

Select a measurement node in the tree view and either **double-click**, **right-click**, use **the toolbar button**, or select from the application menu **Query → New** to select the **New Query** command.

Press **CTRL+R**, **the toolbar button**, or select from the application menu **Query → Run** to run the query. Results will be displayed in the table area below:

![Run Query](docs/img/Measurements_RunQuery_1.png?raw=true "Run Query")

Results containing distinct series/group metadata appear in separate tabs:

![Group Results](docs/img/Databases_RunQuery_3.png?raw=true "Group Results")

### Exporting Measurement Query Results

Measurement queries use the same [cached full/selected export](#exporting-database-query-results)
as database queries. The preview limit does not limit **Export All**; **Export Selected**
only includes selected preview rows. Table-specific exports and the all-table JSON bundle
are separate actions.

### Showing Tag keys

Select a measurement node in the tree view and either **right-click** or use **the toolbar button** and select **Show Tag Keys**:

![Showing Tag Keys](docs/img/Measurements_ShowTagKeys.png?raw=true "Showing Tag Keys")

_Tag keys can be exported by **right-clicking** in the results area and using the **export context menu**._

### Showing Tag Values

Select a measurement node in the tree view and either **right-click** or use **the toolbar button** and select **Show Tag Values**:

![Showing Tag Values](docs/img/Measurements_ShowTagValues.png?raw=true "Showing Tag Values")

_Use the **drop down menu** in the **Tag Values tab** to explore the values for each tag. Tag values can be exported by **right-clicking** in the results area and using the **export context menu**._

### Showing Field Keys

Select a measurement node in the tree view and either **right-click** or use **the toolbar button** and select **Show Field Keys**:

![Showing Field Keys](docs/img/Measurements_ShowFieldKeys.png?raw=true "Showing Field Keys")

_Field keys can be exported by **right-clicking** in the results area and using the **export context menu**._

### Showing Series

Select a measurement node in the tree view and either **right-click** or use **the toolbar button** and select **Show Series**:

![Showing Series](docs/img/Measurements_ShowSeries.png?raw=true "Showing Series")

_Series information can be exported by **right-clicking** in the results area and using the **export context menu**._

### Dropping Measurements

To drop a measurement, select it in the tree view on the left. Then **right-click** or use **the toolbar button** and select **Drop Measurement**:

![Confirm Drop Measurement](docs/img/Measurements_DropMeasurement.png?raw=true "Confirm Drop Measurement")

_Confirm that you would like to drop the selected measurement (**this is a permanent operation**)._

### Dropping Series

To drop all series for a measurement, select the measurement in the tree view on the left. Then **right-click** or use **the toolbar button** and select **Drop Series**:

![Confirm Drop Series](docs/img/Measurements_DropSeries.png?raw=true "Confirm Drop Series")

_Confirm that you would like to drop series for the selected measurement (**this is a permanent operation**). The measurement will be left intact, but all series data will be dropped._

## Working with Users and Privileges

These dialogs are for **InfluxDB 1.x**. OSS 2.x/Core token and user administration is
not provided by this UI; use the corresponding server tooling.

The following is a list of available commands when working with users and privileges:

  * **Create User** - Creates a new user on the InfluxDB server.
  * **Edit User** - Allows a user's administrator status to be updated.
  * **Change Password** - Allows a user's password to be updated.
  * **Drop User** - Drops a user from the InfluxDB server.
  * **Grant Privilege** - Grants a privilege (Read, Write, All) to a user for a particular database.
  * **Edit Privilege** - Updates a user's privilege for a particular database.
 
### Showing Users

Select a connection node in the tree view and either **right-click** or use **the toolbar button** and select **Show Users**:

![Showing Users](docs/img/Connections_ShowUsers.png?raw=true "Showing Users")

_Users for the connection will be listed with an indicator of whether or not they have administrator privileges. Clicking on a user in the list will also let you browse and edit their database privileges._

### Managing Users

#### Creating a User

After bring up the **Users tab** by selecting the **[Show Users](#showing-users)** command, **right-click** or use the **Create User** button in the **Users tab**:

![Create User Dialog](docs/img/Connections_CreateUser_1.png?raw=true "Create User Dialog")

Enter the user's name and password and select whether or not they will be a server administrator and click the **Create** button.

![User Created](docs/img/Connections_CreateUser_2.png?raw=true "User Created")

#### Editing a User

Presently the only editable aspect of a user is whether or not they are a server administrator. To edit a user **right-click** or click the **Edit User** button in the **Users tab**:

![Edit User](docs/img/Connections_EditUser.png?raw=true "Edit User")

#### Changing a User's Password

To update a user's password, **right-click** or click the **Change Password** button in the **Users tab**:

![Change User Password](docs/img/Connections_ChangeUserPassword.png?raw=true "Change User Password")

#### Dropping a User

To drop a user, **right-click** or click the **Drop User** button in the **Users tab**:

![Confirm Drop User](docs/img/Connections_DropUser.png?raw=true "Confirm Drop User")

_Confirm that you would like to drop the selected user (**this is a permanent operation**)._

### Managing Privileges

After bring up the **Users tab** by selecting the **[Show Users](#showing-users)** command, click on a user to select them from the list. The user's various databases privileges will be listed in the **Privileges Panel** below the users list.

#### Granting a Privilege

To grant a new database privilege to a user make sure the user is selected in the users list and then **right-click** in the **Privileges Panel** or click the **Grant Privilege** button:

![Granting a Privilege](docs/img/Connections_GrantUserPrivilege_1.png?raw=true "Granting a Privilege")

Select the database the privilege will be for and then select one of the following privileges to grant:

  * **Read** - The user can only read from the database.
  * **Write** - The user can only write to the database.
  * **All** - The user can read and write to the database.

Click the **Grant** button to grant the user the privilege:

![Privilege Granted](docs/img/Connections_GrantUserPrivilege_2.png?raw=true "Privilege Granted")

#### Editing a Privilege

To edit a privilege make sure the user is selected in the users list and then **right-click** in the **Privileges Panel** or click the **Edit Privilege** button:

![Edit a Privilege](docs/img/Connections_EditUserPrivilege.png?raw=true "Edit a Privilege")

_Select the desired privilege from the drop down and save. To revoke all privileges, select the **None** option._

## Application Settings

Application settings can be adjusted in the application **Settings** menu. Settings and connection information can also be imported and exported.

### Settings Overview
  
  * **Settings → Time Format**
    * **12 hour** - Time will be displayed in a 12 hour format with AM/PM.
	* **24 hour** - Time will be displayed in a 24 hour format.
  * **Settings → Date Format**
    * **Month First** - Dates will be displayed as: mm/dd/yyyy.
	* **Day First** - Dates will be displayed as: dd/mm/yyyy.
  * **Allow Untrusted SSL** - Legacy **1.x-only** preference for new 1.x sessions. It does not weaken existing strict sessions or OSS/Core TLS validation. Leave it off for normal HTTPS operation.

Display date/time preferences apply to recognized timestamp cells. Values kept as exact
strings (including Core timestamps without a timezone) are not guessed or reformatted.

### Exporting Settings

Choose **File → Export → Settings**, then save the JSON file. It includes preferences
and connection metadata, **not passwords, API tokens or usable local secret references**.
It is suitable for moving profiles, but you must re-enter credentials on the destination.
Names, URLs and usernames remain metadata; review them before sharing the file.

### Importing Settings

Choose **File → Import → Settings** and open the exported JSON. Import **replaces the
configured profile list and preferences**, rather than merging lists. A successful import
closes existing sessions. Re-enter missing passwords/tokens when prompted. Old exports
with inline passwords are migrated to protected storage; incoming secret references are
ignored. Invalid/newer-schema files fail without replacing existing settings.

### Restoring Previous Settings

Choose **File → Restore previous settings**, review the confirmation and restore the
protected previous snapshot (or migration snapshot where applicable). A successful
restore closes active connections. Profiles and credentials live under
`%LOCALAPPDATA%/InfluxDBStudio/Profiles` with Windows DPAPI protection for the current
account. Copying that directory to another account is not a portable credential backup.
Missing/unreadable secrets require reentry, not anonymous fallback. Do not remove secret
files that current settings/backups may still reference. See
[storage, migration and recovery](docs/connection-profiles.md) before moving machines or
returning to an older binary.

## Further documentation

| Topic | Guide |
|---|---|
| OSS organization/bucket setup, Flux, InfluxQL and DBRP | [InfluxDB OSS 2.x](docs/influxdb-v2.md) |
| Core SQL/InfluxQL, columns and query limits | [InfluxDB 3 Core](docs/influxdb-v3-core.md) |
| Bucket/database/table/retention management and confirmations | [Native resources](docs/native-administration.md) |
| Result precision, cache, limits and complete/selected export | [Common query results](docs/query-results.md) |
| Credentials, profile changes, migration and recovery | [Protected connection profiles](docs/connection-profiles.md) |
| .NET 10 build, distribution and migration validation | [.NET 10 migration](docs/dotnet10-migration.md) |
| Tests and reproducible local-server setup | [Test guide](tests/README.md) |
| CI topology and historical acceptance records | [Qualification](docs/release-qualification.md) |
| Developer session and capability contracts | [Architecture](docs/session-architecture.md) |
| New screenshot provenance and update procedure | [Current screenshots](docs/img/current/README.md) |

Screenshots under `docs/img/current/` show the .NET 10 client with disposable loopback
test servers. Older embedded screenshots illustrate the retained **1.x** dialogs; their
window chrome and export presentation may differ from the current client.

## License

Code and documentation are available according to the *MIT* License (see [LICENSE](LICENSE)).
