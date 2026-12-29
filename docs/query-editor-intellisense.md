# Query editor IntelliSense implementation plan

**Goal** — In a PostgreSQL query tab, complete names from the tab's database while the user edits an unfinished statement. A user who has connected in the object browser should be able to complete their first query before running any SQL.

## First release

Support schemas, tables (including partitioned tables), views, materialized views, columns and simple relation aliases. Start in `QueryTabView`. Keep the table grid's auto-running `SqlPaneView` out of this release. Defer snippets and SQL diagnostics.

The examples use `▏` for the caret. Assume `sales.orders` has `id` and `customer_id`, and `sales.customers` has `id` and `name`.

| Editor text | Expected behavior |
| --- | --- |
| `SELECT * FROM sa▏` | Offer the schema `sales`. Accepting inserts `"sales".` and opens its relation list. |
| `SELECT * FROM sales.or▏` | Offer `orders`. Accepting produces `sales."orders"` without duplicating the prefix. |
| `SELECT o.cu▏ FROM sales.orders AS o` | Offer only `customer_id` from `o`, even though the alias comes later. Insert `o."customer_id"`. |
| `SELECT ▏ FROM sales.orders o JOIN sales.customers c ON o.customer_id = c.id` | Offer both `o.id` and `c.id` with their sources. Insert the chosen qualifier and quoted column. |
| `SELECT * FROM sales.orders WHERE cu▏` | Offer `customer_id`. No unrelated tables' columns appear. |
| `SELECT 'sales.▏'` or `-- o.▏` | Keep the popup closed and issue no metadata requests. |

Use **Ctrl+Space** on demand. Automatically suggest after a meaningful dot or two identifier characters in a supported position. Use arrows to navigate, Tab or plain Enter to accept a selected item, and Escape to dismiss. Preserve ordinary editing when nothing is selected. Never accept an item as a side effect of running SQL.

## Extension for CTEs and nested queries

Build a separate scope for each query in the active statement. A CTE sees earlier definitions, and recursive terms use the first branch's output names. A local alias hides a matching outer alias. A correlated expression can see its enclosing query, while a derived table needs `LATERAL` to reference preceding sources at the same level.

| Editor text | Expected behavior |
| --- | --- |
| `WITH recent AS (SELECT id FROM sales.orders) SELECT * FROM re▏` | Insert `"recent"` without a schema prefix. |
| `SELECT d.▏ FROM (SELECT id AS order_id FROM sales.orders) d` | Suggest only `order_id`. |
| `SELECT * FROM sales.orders o WHERE EXISTS (SELECT 1 WHERE o.▏)` | Suggest the columns of the outer `orders` table. |

Infer output names from the current text on each request. Resolve wildcards through the existing metadata cache. Keep local definitions out of the catalog cache and never send editor text to PostgreSQL for completion.

## Extension for keywords and PostgreSQL functions

Choose keyword suggestions by statement position and clause. Use local vocabulary for common built-ins and SQL forms before a connection opens. On a connected session, read executable functions, aggregates and window functions from `pg_proc` using the same pooled metadata path. Cache results per schema or search path, combine overloads and show their signatures. Restrict relation positions to set-returning functions. After a visible alias and dot, show its columns only.

Keep keyword insertions unquoted. Insert parentheses for new function calls, place the caret inside when arguments are expected, and preserve existing argument lists.

## Implementation order

### 1. Deliver schema and relation completion on Ctrl+Space

Start with one working path from `FROM sales.▏` to inserting a quoted relation. Build the following pieces together and exercise them against the fake provider before adding columns.

- **Provider boundary** — In `BeharDB.Providers.Abstractions`, define an optional completion metadata interface on the session's metadata reader. Expose the ordered effective schema path, schema names, relations by schema and, in step 2, columns by exact schema and relation. Return existing `DbObjectNode` values where possible. Document that these calls must be safe during query execution. Providers without this interface should continue to work with completion disabled.
- **PostgreSQL reads** — Implement the interface in `PostgreSqlMetadataReader`. Reuse the existing pooled `GetChildrenAsync(null)` and `GetChildrenAsync(schema)` paths. Read the default effective path with `current_schemas(true)` on the same data source. Intersect it with the browser's supported schemas. Offer all browser-visible schemas plus relations on that path after `FROM`, `JOIN`, `UPDATE` and `INSERT INTO`. After a schema dot, restrict results to that schema, even outside the path. Label same-named relations by schema and insert both components when the user has not supplied a schema.
- **Connection ownership** — In `MainViewModel.NewQuery`, give the tab a way to access the originating connection node's current completion reader. Prefer the tab's own open session, then the connected tree session for that exact profile instance. Never follow the current tree selection or look up a replacement profile by ID. Borrow the reader only while its owner is connected. If neither session exists, offer local suggestions without connecting.
- **Core and editor** — Add a UI-independent `SqlCompletionService` in `BeharDB.Core`. Given document text, caret offset, dialect and metadata source, return a replacement span and ranked items with display name, kind, source and insertion text. Add a controller in `BeharDB.App/Views` that uses AvaloniaEdit's existing `CompletionWindow` and `ICompletionData`. Wire it to `QueryTabView` alongside `SqlHighlighting.Install`. Keep TextMate responsible for highlighting and the existing `TextChanged` handler responsible for updating `SqlText`.

**Checkpoint** — With a connected tree and an unexpanded schema, Ctrl+Space completes a table or view. No query has run, the tab's execution session is still unopened, and switching the selected tree connection does not change the suggestions.

### 2. Resolve columns in the current statement

1. Add a PostgreSQL context reader behind an optional dialect interface. Return the active identifier span, prefix, qualifier, clause and visible relation references. Keep offsets in editor coordinates. Reuse the quoting and comment rules in `PostgreSqlDialect` where practical. Its `SplitStatements` trims text and omits empty statements, so retain caret boundaries separately. Cover escaped `E'…'` strings, doubled quotes, nested comments, dollar-quoted bodies and semicolons inside literals. Leave execution splitting behavior unchanged.
2. Scan both sides of the caret within the active statement. Recognize simple `FROM` and `JOIN` sources, optional `AS`, comma joins and the `UPDATE` target. Track parentheses and clause boundaries so keywords cannot become aliases. Resolve unquoted names using PostgreSQL lowercase folding and quoted names exactly. Resolve unqualified relations in effective path order. In expression positions, resolve aliases before relation names and respect alias hiding. Skip uncertain scopes and unknown qualifiers instead of guessing a source.
3. Suggest visible columns in `SELECT`, `ON`, `WHERE`, `GROUP BY`, `ORDER BY` and `UPDATE … SET`. Load only the referenced relations, or just the matched source after an alias dot. Reuse the column catalog SQL with parameters on a pooled `_dataSource` command. The existing `GetColumnsAsync` uses `_connection` and can collide with a running query. Leave its table-editing behavior intact. Never execute, prepare or explain editor text for completion.
4. Match the typed prefix against raw names, rank exact matches before longer prefixes, then sort deterministically by name and source. Preserve distinct sources in self-joins. Qualify ambiguous columns with the visible alias or relation. Use `ISqlDialect.QuoteIdentifier` separately for each new identifier component. Preserve an existing qualifier verbatim. Replace the entire identifier under the caret, including any closing quote or suffix, in one undoable document edit.

**Checkpoint** — The examples above pass with Ctrl+Space, including editing before `FROM`. Quoted names with spaces, embedded quotes or dots round-trip. A second statement cannot inherit the first statement's aliases.

### 3. Add automatic triggers and protect editor responsiveness

- Keep an in-memory cache per query tab and source session. Cache schemas and path once, relations per schema and columns per exact schema/relation pair. Share in-flight loads for identical keys. Filter locally as the prefix changes. Avoid crawling every schema or loading all columns. Start with a 60-second expiry, a 150 ms typing delay and a 100-item display limit applied after ranking. Measure and tune these defaults.
- Invalidate on source change or disposal, matching tree refresh, disconnect, profile edit or deletion, and successful restore. Invalidate after a script that may change the catalog, including a partially successful script. A simple first implementation can expire the matching profile's caches after every nonempty run. Use a generation counter so old loads cannot refill a cleared cache.
- Trigger from user input in the editor. Bypass the delay for Ctrl+Space and a qualifying dot. Ignore programmatic tab loads, selections and decimal points. Cancel superseded requests, bound metadata wait time and check tab, source generation, document version and caret again before displaying or committing. Never block the UI thread. Dismiss on focus loss. Cancel pending work and detach handlers on data-context change, view removal or tab close. Reattach when the editor becomes active again.
- Keep completion failures separate from query results, messages and run status. On timeout, permission failure or disconnect, dismiss automatic suggestions quietly. For explicit requests give brief feedback and allow retry. Never cache a failed lookup as an empty result. Cancelling completion must never call `Queries.CancelAsync`.
- Coordinate `QueryTabView.OnPreviewKeyDown` with `MainWindow.axaml` key bindings. Escape dismisses an open popup first. A subsequent Escape retains query cancellation. F5 and Ctrl+Enter dismiss completion and run the original selection or script exactly once. Preserve Ctrl+W and normal Tab and Enter behavior outside completion.

**Checkpoint** — Typing `o.` immediately requests matching columns. Switching tabs while a request is pending never shows results in the new tab. Run and Cancel work even if the metadata server is slow.

**Known boundary** — Pooled metadata reflects the saved connection's default environment and committed catalog. Session-local changes such as `SET search_path`, temporary tables and uncommitted DDL can differ. Use explicit schema qualification for relation insertions and document this limitation in the initial release.

### 4. Verify and document

| Test location | Cases required before release |
| --- | --- |
| `tests/BeharDB.Core.Tests` | Table-driven caret examples, empty and unfinished statements, quoted identifiers, alias shadowing, duplicate columns, self-joins, path order, no suggestions or I/O inside comments and strings. |
| `tests/BeharDB.Providers.ContractTests/Fakes.cs` | Add schema-aware fixtures, request counters and delayed or failing reads. Verify warm prefix changes make zero additional reads, late results are discarded and retries work. |
| `tests/BeharDB.Providers.PostgreSql.Tests` | Use the existing Testcontainers fixture for duplicate names across schemas, non-default path, views, materialized views, mixed-case columns and catalog changes. Read completion metadata during a running statement and verify the statement remains independently cancellable. |
| `tests/BeharDB.App.Tests` | Extend `ShortcutTests` and `QueryTabTests` for actual key routing, focus, one-step undo, selection execution, lazy connection, switching profiles, closing during a load and reconnecting. Verify table SQL preview behavior is unchanged. |

Run from the repository root with Docker available for the second command.

```powershell
dotnet test .\BeharDB.slnx --filter 'Category!=Integration'
dotnet test .\tests\BeharDB.Providers.PostgreSql.Tests\BeharDB.Providers.PostgreSql.Tests.csproj --filter 'Category=Integration'
```

Manually try a large catalog in both themes. Check popup position near the editor edges, keyboard-only use and uninterrupted typing with a slow connection. Target under 50 ms from explicit invocation to a visible list on a warm cache with 10,000 relations. Record cold and warm timings separately. Add Ctrl+Space and dismissal behavior to `HelpDialog.Shortcuts` in `HelpDialog.axaml.cs`, and document the connection requirement, examples and session limitations in `README.md`.
