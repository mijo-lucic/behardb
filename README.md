# BeharDB

[![Tests status on main](https://github.com/mijo-lucic/behardb/actions/workflows/tests.yml/badge.svg?branch=main)](https://github.com/mijo-lucic/behardb/actions/workflows/tests.yml)

BeharDB is a free desktop database manager for PostgreSQL on Windows, macOS and Linux. It combines a schema browser with tabs for running SQL scripts and editing table data.

## Basic features

- **[Table design](#design-a-table)** — Create tables, and change those that exist: columns with their types, defaults and comments, primary, unique and foreign keys, checks, and the table's name, schema and owner. Right-click a table and choose **Design table…** or **Drop table…**. Nothing happens until you have reviewed the SQL with `Ctrl+S` or `F5` and applied it. Read-only connections and partitioned tables allow inspection only.
- **[ER diagram](#er-diagram)** — Right-click a schema and choose **ER diagram** to see its tables with their columns, types and keys, and a line for each foreign key.
- **Connection profiles** — Test, save, and manage PostgreSQL connections. BeharDB stores profiles locally and keeps saved passwords where the system keeps passwords: encrypted with DPAPI for the current user on Windows, in the login keychain on macOS, and in the desktop keyring (GNOME Keyring, KWallet or another Secret Service) on Linux. A Linux system without a keyring gets a file that only your user can read, as PostgreSQL does with `.pgpass`.
- **Environments** — Mark a connection as Local, Dev, Testing, Staging or Production in its settings. A coloured badge such as `PROD` then shows in the object browser and on every tab of that connection. It is only a label and does not restrict what you can run.
- **Read-only connections** — Select **Read-only** in a connection's settings to only read through it. Each statement then runs in a read-only transaction of its own that is rolled back, so PostgreSQL itself refuses `INSERT`, `UPDATE`, `DELETE`, DDL and functions that write; `SET` still works for the rest of a script. Row editing, **Restore…**, **Create database…** and **Delete database…** are turned off, and **Backup…** stays available. It guards against mistakes. PostgreSQL still allows some functions with effects outside the transaction, such as `pg_terminate_backend` or `dblink`, so for a guarantee connect as a database user who may only read.
- **Object browser** — Expand a connection to explore schemas, tables, views, and materialized views. Double-click a table or view to open its rows. Right-click a connection to connect, disconnect, edit or delete it, and anything in the tree to open a query or refresh it. A plug marks a connection, and `DB` a database under it; each turns green while it holds a connection to the server. The object browser closes a connection it has not used for 15 minutes and keeps what it shows; expanding something or asking for suggestions connects again. Query tabs keep their own connections until you close them.
- **Your own order of connections** — Right-click a connection and choose **Move up** or **Move down**, or press `Alt+Up` or `Alt+Down` in the tree (`Option` on a Mac). A new connection goes last. BeharDB keeps the order you give.
- **SQL editor** — Write SQL with syntax highlighting. Run a whole script or just the selected text, cancel a running query, and inspect result sets, row counts, execution times, and errors.
- **SQL files** — Press `Ctrl+O` to open a `.sql` file in a query tab on the selected connection; nothing runs until you say so. `Ctrl+S` saves it in the encoding it had, and saves a new query under a name you choose. A dot marks a file with unsaved changes, and BeharDB asks before you close it. Files can be up to 10 MB. `psql` commands such as `\i`, and the data of `COPY … FROM stdin`, do not run in a query tab: use **Restore…** for a script made by `pg_dump`.
- **IntelliSense** — Press `Ctrl+Space` in a query tab for SQL keywords, PostgreSQL functions, schemas, tables, views, CTEs and columns. Suggestions also appear after a qualifying dot or two characters of a name.
- **Data grid** — Browse 500 rows per page, click a column header to sort, or filter with a SQL condition such as `id > 100`.
- **Foreign keys** — Click the arrow in a foreign key cell, or press `Ctrl+G`, to open the table it refers to in a new tab, filtered to that row. When a column belongs to several foreign keys, a menu lets you choose.
- **SQL preview** — View and modify the query behind the grid. The grid refreshes automatically when you pause typing, and custom query results are read-only.
- **Row editing** — Enable edit mode on a table with a primary key to add, update, or delete rows. Discard pending changes or save them together in one transaction. A boolean has a check box (`Space` toggles it), `Alt+Down` picks a date or timestamp, and `Alt+Down` in a JSON cell opens the JSON in a window of its own, where edit mode lets you change it; invalid JSON is not saved.
- **All databases of a server** — Select **Show all databases** in a connection's settings to list every database of its server under the connection, like DBeaver. Each opens its own session for queries, tables, backup and restore, and right-clicking offers **Create database…** and, on a database, **Delete database…**, which leaves the connection in place.
- **Backup and restore** — Right-click a connection and choose **Backup…** to save its database as a SQL script or a compressed archive, named `dump-<database>-<connection>-<date>` in your user folder by default. The connection's name tells copies of one database from several servers apart, such as a test server and the live one: a connection named `Shop Staging` on the database `shop` gives `dump-shop-Staging-…`, since words that repeat the database's name are left out. When the connection's name does not say which environment it is and the connection is marked with one, the environment stands there instead, as in `dump-shop-PROD-…`; never both. Uncheck the schemas you do not want; schemas you have no access to start unchecked, since `pg_dump` would fail on them. With every schema checked, the backup holds the whole database. **Restore…** loads such a file into a database on the same server, which it creates if it does not exist. Select **Delete the database first and create it empty** to replace what is there. BeharDB uses PostgreSQL's own `pg_dump`, `pg_restore`, and `psql` instead of shipping them: it finds them on `PATH` or where PostgreSQL usually installs them (`C:\Program Files\PostgreSQL` on Windows; Homebrew, Postgres.app and `/Library/PostgreSQL` on macOS; `/usr/lib/postgresql` and `/usr/pgsql-*` on Linux), and `pg_dump` must be the same major version as the server or newer.

### Design a table

1. Right-click a schema and choose **New table…**. Give the table a name, click **Add column** and choose a type. For an automatically generated key, choose `bigint`, **PK** and **Identity**.
2. Add more columns. Choose a type or write one with a length or precision, such as `varchar(20)` or `numeric(10,2)`. Under **Default**, choose **Value** and enter it without quotes, for example `new`, or choose an expression such as `now()`.
3. Under **Constraints**, add foreign keys, checks and unique keys of several columns. A foreign key can refer to any primary key or unique constraint in the database. For one that refers to the new table itself, create the table first.
4. Choose **Review SQL**. **Apply changes** runs the reviewed statements in one transaction: all of them or none. **Open in query tab** copies just the statements, without executing them or adding a transaction.

To change a table, choose **Design** in its data tab. Save or discard outstanding row edits before applying.

- `+`, `~` and `−` mark what is new, changed and to be removed. The arrows beside the name undo and redo changes to the design. They cannot take back what has been applied.
- The review says what the changes do beside the SQL, such as locking the table or rebuilding indexes. Where values can be lost or changed, you have to accept that first. To drop a table, you type its name.
- BeharDB never uses `CASCADE`. When a view or a foreign key of another table needs what you remove, the review names it and stops.
- On a large table, uncheck **Check existing rows now** to add a foreign key or a check without reading every row. Later, open the design again and choose **Validate**.
- When another session is using the table, BeharDB gives up after 5 seconds without changing anything. When another session has changed the table, it shows what is different; reload the design and make your edits again.

The designer changes ordinary permanent tables in UTF-8 databases. Use the SQL editor for other types, custom expressions, indexes, exclusion constraints, computed columns and partitions.

### ER diagram

Right-click a schema and choose **ER diagram**. BeharDB reads the schema once and closes the connection it used, so an open diagram holds nothing on the server.

- Each table lists its columns with their types. `PK` marks the primary key and `FK` the columns of a foreign key. A line runs from those columns, where it forks, to the columns they refer to, where it ends in a bar.
- A table stands left of the tables that refer to it. Tables without foreign keys either way go below. A dashed box is a table of another schema that a foreign key refers to.
- Drag a table to move it and the background to move the view. The mouse wheel scrolls, `Shift` with the wheel scrolls sideways, and `Ctrl` with the wheel zooms where the pointer is. **Fit** shows the whole diagram.
- Click a table to pick out its lines, and double-click it to open its rows.
- **Reload** (`F5`) reads the schema again; the tables keep where you put them while they stay the same. The save button stores the whole diagram as a PNG picture.

## Install

Download BeharDB for your system from the [latest release](https://github.com/mijo-lucic/behardb/releases/latest).

### Windows

Download `BeharDB-win-Setup.exe` and run it. It installs BeharDB for your Windows user, with no administrator rights, and adds it to the Start menu. If the .NET 10 desktop runtime is missing, Setup installs it first.

The installer is not signed, so Windows SmartScreen may warn about it. Select **More info**, then **Run anyway**. To uninstall, remove BeharDB in **Settings > Apps**.

### macOS

Download `BeharDB-osx-arm64-Setup.pkg` for a Mac with Apple silicon (M1 or newer), or `BeharDB-osx-x64-Setup.pkg` for an Intel Mac, and open it. It installs BeharDB in Applications.

The package is not signed by Apple, so macOS blocks it the first time. Open **System Settings > Privacy & Security**, scroll to the message about BeharDB and select **Open Anyway**. To uninstall, move BeharDB from Applications to the Trash.

On a Mac the shortcuts use `Cmd` where this README says `Ctrl`, except `Ctrl+Space`, which stays `Ctrl` because `Cmd+Space` opens Spotlight. A Mac keyboard has no `Insert` key and its `delete` key erases backwards, so to add a row press `Cmd+I`, and to delete rows or a connection press `Cmd+Delete`. The keyboard shortcuts (`F1`) show the keys of your system. Function keys such as `F5` need `fn` on most Mac keyboards; `Cmd+Enter` runs a query and `Cmd+R` refreshes without them.

### Linux

Download `BeharDB-linux-x64.AppImage`, make it executable and run it:

```shell
chmod +x BeharDB-linux-x64.AppImage
./BeharDB-linux-x64.AppImage
```

It needs nothing else installed, apart from FUSE 2, which most desktops have. If it does not start on Ubuntu, install it with `sudo apt install libfuse2t64` (`libfuse2` before Ubuntu 24.04). To uninstall, delete the AppImage.

### Updates and your data

BeharDB looks for a new version when it starts and every four hours, and you can select **Check for updates** in the status bar at any time. A new version downloads in the background. A banner then offers to restart into it; if you choose **Later**, it installs the next time you start BeharDB.

BeharDB keeps your saved connections, their passwords and your settings in `%APPDATA%\BeharDB` on Windows, `~/Library/Application Support/BeharDB` on macOS and `~/.config/BeharDB` on Linux. When you uninstall on Windows, BeharDB asks whether to delete them as well or keep them for a later installation; with no answer within 25 seconds, they stay. On macOS and Linux, removing the app runs nothing of BeharDB, so the data stays: BeharDB says so once when it starts, and **Delete saved data…** in **About BeharDB** deletes it, passwords in the keychain or keyring included, and closes BeharDB. Use it before you remove the app. It works on Windows too.

## Getting Started

### Prerequisites

- Windows, macOS or Linux with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) installed
- Git to clone the repository
- Internet access to download NuGet packages on the first build

You can build and launch BeharDB without a database. To work with data, you'll need access to a local or remote PostgreSQL server.

### Build and run from source

Open a terminal and clone the repository. If you already have the source, open the terminal in the folder containing `BeharDB.slnx` and skip this step.

```shell
git clone https://github.com/mijo-lucic/behardb.git
cd behardb
```

Build the desktop app, then launch it. The build restores NuGet packages automatically.

```shell
dotnet build src/BeharDB.App/BeharDB.App.csproj
dotnet run --project src/BeharDB.App/BeharDB.App.csproj --no-build
```

### Connect to PostgreSQL

1. Press `Ctrl+Shift+N` to open **New connection**.
2. Name the connection and enter the host, port, database, username, and password.
3. Select **Test connection**. Once the test succeeds, select **Save** and expand the connection to browse its schemas.

### Complete SQL in the query editor

Keywords and common PostgreSQL functions work before you connect. Type `sel` and press `Tab` to insert `select`, or type `SEL` for `SELECT`. After `SELECT cou`, accept `count` to insert `count()` with the caret between the parentheses. Completing a function that already has an argument list preserves the arguments.

Once connected, the editor also suggests functions on the search path, including user-defined functions, aggregates and window functions. Type a schema and a dot in an expression to browse that schema's functions. Overloads share a suggestion with their signatures. In `FROM` and `JOIN`, the list includes set-returning functions such as `generate_series`.

Expand a connection in the object browser or run a query to connect. In a query tab, type `SELECT * FROM public.` to see relations in that schema. With `SELECT o. FROM sales.orders AS o`, put the caret just after `o.` and press `Ctrl+Space` to see columns from `sales.orders`. Substitute your own schema and table names.

Use the arrow keys to choose, `Tab` or `Enter` to insert, and `Esc` to dismiss. Inserted names are quoted. With a suggestion open, `F5` and `Ctrl+Enter` still run the current SQL unchanged.

The editor suggests common table expressions (CTEs) after `FROM` and `JOIN`. Try typing a dot after `r` in the outer `SELECT` below. The suggestions are `order_id` and `customer_id`.

```sql
WITH recent AS (
    SELECT id AS order_id, customer_id FROM sales.orders
)
SELECT r FROM recent AS r;
```

CTEs and subqueries expose named outputs, including explicit column lists, aliases and columns expanded from `*`. Correlated subqueries can reference outer aliases. Use `LATERAL` when a subquery in `FROM` needs a preceding source. Give complex expressions and duplicate output names distinct `AS` aliases for reliable completion.

Suggestions use committed metadata from the tab's connection and its default search path. Refresh the connection in the object browser after external schema changes, or allow up to a minute for the cache to expire. Temporary tables, session-local search path changes and uncommitted changes may be missing.

## Testing

Run these commands in a terminal from the repository root. They work in PowerShell and in a Unix shell.

### Unit tests

Run the unit tests and provider contract tests with the solution-wide filter below. These tests can run without Docker or a PostgreSQL server.

```shell
dotnet test BeharDB.slnx --filter 'Category!=Integration'
```

On Linux the keyring tests run only in a desktop session with a keyring; elsewhere they are skipped.

### PostgreSQL integration tests

1. Install Docker (Docker Desktop on Windows and macOS) and start it, in Linux container mode on Windows.
2. Run `docker info --format '{{.OSType}}'` and confirm it reports `linux`.
3. Run the integration tests.

```shell
dotnet test tests/BeharDB.Providers.PostgreSql.Tests/BeharDB.Providers.PostgreSql.Tests.csproj --filter 'Category=Integration'
```

Testcontainers starts a temporary `postgres:18-alpine` container, creates the test database, and removes the container when the tests finish. It pulls the image on the first run if it isn't cached.

To test a different PostgreSQL version, set `BEHARDB_TEST_PG_IMAGE` before running the command: `$env:BEHARDB_TEST_PG_IMAGE = 'postgres:17-alpine'` in PowerShell, or `export BEHARDB_TEST_PG_IMAGE=postgres:17-alpine` in a Unix shell. Clear it (`Remove-Item Env:BEHARDB_TEST_PG_IMAGE`, or `unset BEHARDB_TEST_PG_IMAGE`) to restore the default.

With Docker running, use `dotnet test BeharDB.slnx` to run the full suite.

## Releasing

The home page of BeharDB shows what is new in each version. Before you tag a release, check the first entry in [ReleaseNotes.cs](src/BeharDB.App/Services/ReleaseNotes.cs) and replace its `null` with the version.

Releases are built by the [Release workflow](.github/workflows/release.yml). To publish a new version, tag a commit on `main` with the version and push the tag:

```shell
git tag v1.1.0
git push origin v1.1.0
```

The workflow runs the unit tests, builds the Windows installer, the Linux AppImage and the macOS packages with [Velopack](https://velopack.io), and publishes them as one GitHub release, each with a small delta update from the previous release. Each system has its own update channel: `win`, `linux-x64`, `osx-arm64` and `osx-x64`. Installed copies of BeharDB find the release within four hours, or right away with **Check for updates**. Use a higher version for each release: BeharDB offers only versions newer than the one it runs.

