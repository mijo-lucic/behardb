# Database DDL, Table Design View, privileges and transactions

**Implementation plan for BeharDB** · Baseline `fa1c0a0` · PostgreSQL, Npgsql 11, .NET 10 and Avalonia

[Roadmap](#delivery-sequence) · [Designer](#table-design-view) · [DDL](#ddl-coverage-and-rules) · [Execution](#provider-and-execution-design) · [Databases](#database-and-schema-administration) · [DCL](#dcl-permissions-and-roles) · [TCL](#tcl-transaction-controls-in-the-query-tab) · [Testing](#verification-and-rollout)

Give users a way to change a database visually, see the exact SQL and its consequences, and decide when to apply it. Keep handwritten SQL available throughout. The first useful release should let someone create a table, reopen its design, rename a column without losing its values, and see the change in an existing data tab.

**The central decision is who owns the transaction.** Each designer or permissions Apply owns a short, independent transaction. Each query tab controls only its own session. Creating and dropping a database use separate maintenance commands. A Rollback button in one tab can never undo a committed change in another.

## Delivery sequence

**Current implementation.** The designer covers the table-specific work in 0–3. See the [design contracts](../src/BeharDB.Providers.Abstractions/TableDesign.cs), [coordinator](../src/BeharDB.Core/TableDesigner.cs), [catalog reader](../src/BeharDB.Providers.PostgreSql/PostgreSqlStructureReader.cs), [planner](../src/BeharDB.Providers.PostgreSql/PostgreSqlTablePlanner.cs), [executor](../src/BeharDB.Providers.PostgreSql/PostgreSqlTableDesign.cs) and [designer](../src/BeharDB.App/Views/TableDesignTabView.axaml). The transaction-state prototype, database and schema administration and permissions remain planned work.

To try it, create a table with an identity primary key, insert a row through the data tab, then add a text column with a literal default and rename a different column in one review. Apply, refresh the data tab and verify the original row. To exercise conflict detection, change the same table in a separate query tab between Review and Apply. The designer should refuse to apply the outdated draft.

The designer writes only ordinary permanent tables in UTF-8 databases. It supports a fixed list of [built-in types](../src/BeharDB.Providers.PostgreSql/PostgreSqlType.cs) with a length or precision, literal defaults and a short list of default expressions. Review shows the object changes. Apply handles locking and transaction boundaries internally. Opening the SQL in a query tab copies just the object statements, which follow that tab's normal transaction behavior.

**How increment 3 was built.** These choices are not obvious from the sections below.

- A plan carries its warnings, what the user has to accept, and the name to type before a drop. The [coordinator](../src/BeharDB.Core/TableDesigner.cs) checks the approval, so a caller without the dialog cannot skip it.
- The lock is the strongest that a step of the plan needs. Comments and validation leave other sessions free to read and write. Waiting for a lock ends after 5 seconds, a statement after 15 minutes.
- Any type change that is not known to hold every old value asks for acceptance, with or without an explicit cast: an assignment from numeric to integer rounds as well.
- The planner refuses a removal when `pg_depend` names something that needs the object. RESTRICT is the second line of defence. PostgreSQL 13 removes a computed column silently with its source, so the planner refuses that itself.
- After the statements, the table is read again inside the transaction and compared with the draft. PostgreSQL 18 lists NOT NULL as constraints. Those are shown but not edited, since the column says the same.
- Column names that are exchanged are refused with an explanation. A foreign key of a new table to itself needs the table to exist first.

Still open from this increment: focusing the field that a failed step belongs to, server notices during Apply, `NULLS NOT DISTINCT`, and opening a renamed table from its old data tab.

Each row is a releasable increment or an internal prerequisite. Split the provider work and its integration tests from the Avalonia changes within each increment. Sizes indicate relative engineering effort, including tests.

| ID | Depends on | Deliverable | Exit criterion | Size |
| --- | --- | --- | --- | --- |
| 0 | — | Capability contracts, target identity, change notifications, transaction-state prototype | A fake provider can opt out. Two databases on one profile stay separate. Record the supported way to observe transaction state or select the fallback below. | M |
| 1 | 0 | Catalog reader and inspect-only Design tab | Reopen existing tables with composite keys, generated columns and unfamiliar features. No edits produce zero SQL. | M |
| 2 | 1 | First writable designer, shared review and execution | Create a table with a primary key, add a nullable column and rename it. Fail step two and prove step one rolled back. | L |
| 3 | 2 | Full column changes, constraints, table move and destructive actions | Preserve rows across changes, reject stale drafts, explain dependencies and handle lock contention. | L |
| 4 | 2 | Database and schema administration | Create, alter and drop in the right database. Ordinary deletion leaves other sessions connected on refusal. Restore still works. | M |
| 5 | 2 | Data control language (DCL) for existing objects | Grant, delegate and revoke with distinct direct and effective access. Verify with a second login. | L |
| 6 | 5 | Role membership, group roles and default privileges | A future table gets the intended privileges. Existing tables keep their grants. | M |
| 7 | 0 | Transaction control language (TCL) in query tabs | Recover from an error with a savepoint, handle typed transaction SQL, and protect open work on close and restart. | L |

Start the transaction-state prototype immediately. Increment 7 can ship independently of the designer. Deliver 4 and 5 once the review flow from 2 exists. Until 7 can detect open transactions, require users to close affected query tabs explicitly before database rename or drop, warning that closing rolls back open work. Keep the more destructive actions in 3 unavailable until the conflict and rollback tests pass.

## Table Design View

Add **New table…** to a schema, **Design table…** and **Drop table…** to tables, and **Design** beside the data tab's table name. Keep double-click opening rows. Reuse an existing design tab for the same session target and relation identity. Give each unsaved new table its own draft. On a read-only connection allow inspection and copying definitions.

```text
Design · sales.orders                       Shop Dev / shop · DEV · app_owner
Schema [sales ▾]   Table [orders             ]          [Revert] [Review SQL]

 Columns     Constraints     Dependencies     Changes (3)
 ────────────────────────────────────────────────────────────────────────────
    Name             Type              Nullable   Default       Key
    id               bigint               no      identity      PK
 ~  customer_id      bigint               no                    FK
 +  status           varchar(20)          no      'new'
    created_at       timestamptz          no      now()
 [+ Column] [Remove] [Undo] [Redo]

 Selected · customer_id       Renamed from buyer_id · 1 foreign key uses it
 Pending · rename column, add column, add check           No changes applied
```

| Surface | Behavior |
| --- | --- |
| Header | Pin the profile, actual database, schema, table, current role and environment. Show the owner separately. Changing tree selection never retargets a draft. |
| Columns | Edit name, searchable type and modifiers, nullability, default, identity and comment. Open details for type conversion. Mark additions, edits and pending removals with text or icons as well as color. Allow reordering new columns before creation. Preserve physical order on existing tables. |
| Constraints | Show name, kind, ordered columns, reference or predicate, actions, deferral and validation. A key badge opens its constraint. Use paired local and referenced column selectors for composite keys, with explicit up/down controls. |
| Dependencies | Separate outgoing references, incoming references and objects affected by a drop. Link to related tables. Distinguish an incomplete result from an empty one. |
| Changes | Show before/after values, implicit effects, blocking errors and warnings. Selecting an issue focuses its field. Undo one operation or revert the entire draft. Removing a new item cancels its addition. |
| Review | Show the exact ordered SQL, transaction boundaries, target, likely lock/scan/rewrite impact and irreversible effects. Offer **Copy**, **Open in query tab**, **Back** and **Apply**. Export creates an unsaved, unexecuted script with its own session. Editing it severs the link to Apply. |

Use `TableDesignTabViewModel : TabViewModel`, `TableDesignTabView.axaml` and `ITabView.FocusContent`. Wire the tree commands in `MainViewModel`, menu and tab template in `MainWindow.axaml`, and shortcuts through `Shortcuts`. Use a dedicated grid of column drafts. The row editor has different identity and save rules.

Commit the active cell into the draft before validation. Let Tab and Shift+Tab navigate, Insert add, Delete mark removal outside a text editor, and Escape cancel a cell edit or a cancellable operation. Ctrl/Cmd+S and F5 open Review in this tab. Only explicit Apply executes. Give controls accessible names, visible focus, keyboard alternatives and inline error text. Keep SQL preview read-only and free of the data grid's automatic query execution.

Track `Loading → Clean → Dirty → Reviewing → Applying → Clean`. Editing invalidates a review. On error keep the draft and focus the failing step. On stale metadata offer **Compare**, **Copy draft SQL** and **Reload and discard** with confirmation. On uncertain outcome require reconciliation. Close, refresh, exit and update restart must protect the draft, including an unfinished cell edit.

### Example acceptance scenario

Start with a populated `sales.orders` table. Its `buyer_id` references `sales.customers(id)`. Rename that column, add a status with a literal default, and add a named check. Review should contain these three object changes, inside the transaction described below.

```sql
ALTER TABLE "sales"."orders" RENAME COLUMN "buyer_id" TO "customer_id";
ALTER TABLE "sales"."orders" ADD COLUMN "status" varchar(20) DEFAULT 'new' NOT NULL;
ALTER TABLE "sales"."orders" ADD CONSTRAINT "orders_status_check"
    CHECK ("status" IN ('new', 'paid', 'cancelled'));
```

The old values and foreign key must survive. Existing rows read `new`. A second connection sees the new shape only after commit. A clean grid can follow the renamed foreign key. If the check instead excludes `new`, the entire change fails and the original table remains intact. Reopening a successful design produces an empty diff.

## DDL coverage and rules

| Object | Create | Alter | Drop and safeguards |
| --- | --- | --- | --- |
| Database | Name, optional owner and connection limit, server defaults otherwise | Rename, transfer ownership, change connection limit | Dedicated maintenance flow below. Never present a database drop as reversible. |
| Schema | Name and optional owner | Rename or transfer ownership | Empty schema only in the guided flow. List known contents on refusal. |
| Table | Permanent ordinary table, columns, constraints, optional comment | Rename, move schema, change owner or comment and edit structure | Show a dependency report and require the qualified name. Include the loss of rows, indexes, triggers and owned sequences. |
| Column | Built-in type, length or precision/scale where applicable, nullable, literal or supported expression default, integer identity, comment | Rename, change type, set/drop default or NOT NULL, change identity mode and comment | Show values at risk and every known automatic removal. Explicitly acknowledge affected local objects. |
| Constraint | Named primary key, unique, foreign key and check, including composite keys | Rename, validate, change supported FK deferral options. Replace a changed definition explicitly when required. | Identify the backing index and referencing keys. Block unplanned dependent drops. |

**Validation before review**

- Validate names using the server's identifier byte limit and encoding. Reject empty names, NULs, truncation, duplicate final names and collisions with existing relations or backing indexes. Preserve case and whitespace between quotes. Generate collision-free suggested constraint names and keep them stable across previews.
- Allow one primary key. Keep its columns non-nullable and explain any required nullability changes. A unique constraint and a standalone unique index have different lifecycles. Keep them distinct. Preserve existing null semantics and deferrability.
- Match FK column counts and order. Offer eligible non-deferrable keys and valid non-partial unique indexes on simple columns, excluding included columns. Support self-reference and cross-schema targets, match simple/full, update/delete actions and legal deferral combinations. Flag incompatible types and ineffective SET NULL or SET DEFAULT actions. Let PostgreSQL decide final compatibility. [CREATE TABLE](https://www.postgresql.org/docs/18/sql-createtable.html)
- Separate no default, a literal string, SQL NULL and an expression. Disallow a user default on identity or generated columns. Changing a default leaves existing rows alone. For a populated table needing a required column without a safe value, guide the user through nullable add, explicit backfill in a query tab, verification and a separate SET NOT NULL.
- Warn on narrowing, lossy conversions, index rebuilds and table rewrites. Offer supported explicit casts via USING. Deal with incompatible defaults separately by showing drop, conversion and approved restoration. Never invent a data conversion or a backfill. For large tables offer a separate **Add without validating existing rows** for CHECK and FK, followed later by **Validate**. Explain that new writes are checked in between. [ALTER TABLE](https://www.postgresql.org/docs/18/sql-altertable.html)
- Use RESTRICT where supported. Dropping a column can still remove local constraints and indexes automatically. Refuse the guided operation if the impact cannot be represented safely. Keep recursive CASCADE in handwritten SQL. [Column removal](https://www.postgresql.org/docs/18/sql-altertable.html) and [dependency tracking](https://www.postgresql.org/docs/18/ddl-depend.html)

**Scope boundary.** Inspect partitioned tables, partitions, inheritance hierarchies, system and extension objects, views and materialized views without offering structural edits. Show generated expressions, exclusion constraints, custom types, standalone indexes, triggers and policies. Preserve features outside the editor's model. Block operations that would rewrite or remove them without full support. Defer partition management, arbitrary storage settings, physical column reordering, concurrent index builds and a general migration history service.

## Provider and execution design

Keep Npgsql and SQL generation in `BeharDB.Providers.PostgreSql`. Use optional interfaces as BeharDB already does for database administration and completion. The following names are proposed. The existing [provider contracts](../src/BeharDB.Providers.Abstractions/IDatabaseProvider.cs) remain usable by older providers and test doubles.

| Layer | Implementation responsibility |
| --- | --- |
| `BeharDB.Providers.Abstractions` | Add separate `IStructureReader`, `IPrivilegeReader`, `IChangePlanner`, `IChangeExecutor` and `ITransactionControl` contracts. Expose supported operations by object kind and server version. Keep `TableColumn` and `ForeignKey` lightweight for the data grid. |
| `BeharDB.Core` | Add a change coordinator that pins the target, validates capabilities and the current saved profile, serializes Apply and publishes results. Route administrative writes through [ConnectionManager](../src/BeharDB.Core/ConnectionManager.cs). Expose only inspection through [ReadOnlySession](../src/BeharDB.Core/ReadOnlySession.cs). |
| PostgreSQL provider | Add catalog readers, typed operations, PostgreSQL validators, renderer and executor. Compose them in `PostgreSqlSession`. Extend the maintenance service separately. Use a dedicated short-lived writable session for each Apply. |
| `BeharDB.App` | Own drafts, validation presentation, review dialogs, confirmations and navigation. Share a review view model between DDL and DCL. Pass a reviewed plan handle to Core. Never execute the contents of a preview text box. |

### 1. Read a consistent baseline

Load a design on demand in a short read-only, repeatable-read transaction. Close it before editing starts. Read the actual database, user, server version, schema and relation identities. Scope OIDs to the connected target and the lifetime of the draft. Track profile ID, connection settings revision and database separately because **Show all databases** reuses a profile ID. Exclude credentials from identifiers and logs.

- Read `pg_namespace`, `pg_class`, `pg_inherits`, `pg_attribute`, `pg_type`, `pg_attrdef` and comments. Skip dropped and system attributes. Retain type identity, modifiers, collation, identity options and generated/default expressions. Use `format_type` and `pg_get_expr` for display.
- Read `pg_constraint` by OID, including both sides of foreign keys. Pair `conkey` and `confkey` by ordinality. Join `pg_index` for backing and candidate keys. Retain actions, match mode, deferrability, validation, enforcement and `pg_get_constraintdef`. Version-gate catalog fields. Reconcile PostgreSQL 18 not-null constraint records with `attnotnull` so one rule never generates two edits. [Constraint catalog](https://www.postgresql.org/docs/18/catalog-pg-constraint.html)
- Inspect `pg_depend`, rewrite rules, relevant indexes, owned sequences and incoming FK edges. Track object class, OID and subobject number together. Report known effects and uncertainty, since dynamic SQL and external clients may refer to a name without a catalog dependency. Load column/type choices lazily and cancel obsolete requests.

### 2. Plan from identities and intent

1. Keep an immutable baseline and an editable draft keyed by relation OID, column attribute number and constraint OID. Assign local IDs to new objects. Reference those IDs in keys and structured expressions. A rename retains identity. Dropping and adding the same name creates a different identity and requires a loss warning.
2. Normalize and compare structured fields. Ignore UI ordering for existing columns, formatting of unchanged server expressions and volatile statistics. Never regenerate the complete table from a partial model. Reject a no-op Apply.
3. Build an ordered graph of operations. Remove only explicitly approved blockers first, then handle moves and renames, required default changes, column changes, keys, dependent FKs, validation, comments and finally ownership transfers. Resolve references against the names in effect at each step. For swaps use checked temporary names inside the transaction or reject the cycle with a precise message. Block changes requiring unplanned edits on another table.
4. Produce an immutable `ChangePlan` with target, baseline fingerprint, draft revision, ordered steps, affected objects, warnings, required confirmations and execution mode. Each step holds the SQL, source field ID and expected postcondition. Preview and execution consume the same steps. A changed draft, target, role or baseline voids approval.

**SQL construction.** Quote each identifier component with `PostgreSqlDialect.QuoteIdentifier`. Parameterize catalog values. For utility statements render literals using a tested PostgreSQL literal encoder with fixed string settings, types from catalog identities and bounded modifiers, and keywords from enums. Pin a trusted search path and qualify application objects. Never concatenate free-form type names, predicates or defaults. Start with typed literals, built-in defaults, cast choices and a small expression tree for comparisons, IN, null tests and boolean groups. Preserve existing opaque expressions. Send custom expressions to a new query tab for manual authoring. Execute each generated step as one driver-enforced statement, following [PostgreSqlQueryExecutor](../src/BeharDB.Providers.PostgreSql/PostgreSqlQueryExecutor.cs). The script splitter alone cannot validate expression boundaries.

### 3. Apply and recover

1. Before connecting, require an unchanged, writable target. Existing tabs retain profile snapshots after edits. Invalidate pending administration approvals when a profile is edited, removed or made read-only. Recheck the actual endpoint, database and role after connecting. Do not let provider options silently override the intended database. Reject a second Apply while the first is running.
2. Show the target, known blockers and expected effects **before** acquiring locks. Require an exact name for a destructive drop and separate confirmation for ownership transfer or forced disconnect. Offer the existing backup workflow. The environment badge is informational.
3. For transactional changes begin at READ COMMITTED, set local lock and statement timeouts, then lock affected existing tables in stable order using the strongest mode required by their planned operations. Avoid an unconditional exclusive lock for validation or privilege edits. Reread the relevant catalog state **after** acquiring locks. Compare identities, structure and dependencies, including name reuse. On mismatch roll back and show a diff. For objects without a suitable explicit lock, recheck just before execution, use strict commands, verify identity and postconditions before commit where possible, and surface residual races. [PostgreSQL locking](https://www.postgresql.org/docs/18/sql-lock.html)
4. Execute one step at a time. Map server severity, SQLSTATE, detail, hint, position and object names to the step and field. Capture warnings. On error, timeout or cancellation before commit, roll back with an independent cleanup token. Dispose a broken session. Report lock contention with a retry option that starts a fresh review. Never retry writes automatically.
5. Verify the intended catalog changes inside the transaction. Check cancellation once more, then disable Stop and send a non-cancellable commit, following [PostgreSqlTableWriter](../src/BeharDB.Providers.PostgreSql/PostgreSqlTableWriter.cs). Distinguish server rejection at commit from transport loss after dispatch. Return `Applied`, `Rejected`, `Conflict`, `Cancelled` or `OutcomeUnknown`. For unknown outcomes reconnect and compare actual objects and grants to the baseline and intended result before allowing another plan.
6. After confirmed success publish a targeted change and reload the baseline. If refresh fails, show **Applied — refresh failed** with a read-only retry. Do not leave Apply enabled for that plan. Undo operates on drafts only. A committed drop may require restoring a backup.

### 4. Keep open tabs consistent

- Route changes by profile revision and effective database to the relevant tree and tabs, including tabs whose original tree node was replaced. Refresh affected parents, preserve selection by identity and call `SessionNodeViewModel.InvalidateCatalog` for completion. Also invalidate related FK links, privilege displays and other affected designers.
- A clean [table data tab](../src/BeharDB.App/ViewModels/TableDataTabViewModel.cs) reloads keys, columns and links before editing again. Offer to reopen a renamed table. Disable a dropped target. Never replay custom SQL automatically. If rows or a design are dirty, preserve their contents, mark them stale, block stale saves and offer copying or explicit discard/reload. Protect a pending save against a racing Apply.
- For handwritten SQL keep conservative completion invalidation after partial scripts. Refresh committed metadata on transaction end or explicit refresh. External changes still require a fresh baseline check. A transaction in another tab may itself be blocking Apply.

## Database and schema administration

Extend [IDatabaseAdmin](../src/BeharDB.Providers.Abstractions/DatabaseAdmin.cs) with an optional companion for richer requests. Reuse [PostgreSqlDatabases](../src/BeharDB.Providers.PostgreSql/PostgreSqlDatabases.cs) and the existing Create/Delete menu under **Show all databases**. Add **Database properties…** and schema actions for the selected database in either tree mode.

- Issue CREATE DATABASE and DROP DATABASE individually outside transaction blocks on a non-pooled connection to a different database. Use the existing maintenance selection and explain missing CONNECT access. Handle rename from another database too. Keep one reviewed database operation per Apply, with explicit success or uncertain outcome. [CREATE DATABASE](https://www.postgresql.org/docs/18/sql-createdatabase.html), [ALTER DATABASE](https://www.postgresql.org/docs/18/sql-alterdatabase.html) and [DROP DATABASE](https://www.postgresql.org/docs/18/sql-dropdatabase.html)
- Replace the interactive path's current unconditional force behavior with ordinary DROP by default. Offer **Disconnect other sessions** as an explicit, version-gated action. Warn that disconnections may occur even if deletion fails. Never escalate automatically or silently terminate sessions on older servers. Preserve the existing restore-replace contract and test it separately.
- Before rename or drop, identify affected tabs and tree sessions. Resolve local open transactions, active commands and dirty edits first. Close idle connections to that database. Refuse template/system targets in the guided flow. Recheck the expected database OID and name immediately before dispatch. Explain that an external race cannot be fully excluded for standalone commands.
- Refresh the database list after success. If a saved profile targets the old name, offer to update only its database field while preserving the secret, or leave it disconnected. Never redirect a tab to another database silently. Run schema changes through the transactional executor and report affected tables and tabs.

## DCL permissions and roles

### Object permissions

Open **Permissions…** from a database, schema, table or view and from the designer for a saved table. Add a sequence picker in the dialog because the current tree reader omits sequences. Display the target, connected role, grantor and owner. Select a grantee, including PUBLIC, and show a matrix with **Direct**, **Can grant**, **Effective** and **Source** columns. Only explicit edits to direct grants produce SQL.

| Target | Allowed privileges in the first editor |
| --- | --- |
| Database | CONNECT, CREATE, TEMPORARY |
| Schema | USAGE, CREATE |
| Table or view | SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER and MAINTAIN where supported. Explain operation limits on views. |
| Individual columns | SELECT, INSERT, UPDATE, REFERENCES |
| Sequence | USAGE, SELECT, UPDATE |

1. Read `pg_roles`, `pg_auth_members`, owners and object ACLs. Expand with `aclexplode`. Resolve a NULL ACL using the appropriate built-in `acldefault` and distinguish that from an explicitly empty ACL. Label default-derived entries. Preserve grantor, grantee, object, column, privilege and grant option in each row. Represent PUBLIC as a special grantee, distinct from any quoted role name. [Privilege functions](https://www.postgresql.org/docs/18/functions-info.html)
2. Ask PostgreSQL for effective access with the appropriate `has_*_privilege` and `pg_has_role` functions. Explain inherited, PUBLIC, owner and superuser effects where known. Flag missing schema USAGE, necessary sequence access and row-level security. A positive privilege check alone cannot promise that every row is visible. Ownership changes belong to DDL. [Privileges](https://www.postgresql.org/docs/18/ddl-priv.html)
3. Render minimal GRANT, GRANT WITH GRANT OPTION, REVOKE GRANT OPTION FOR and REVOKE statements. Use explicit privilege lists and RESTRICT. Disable delegation to PUBLIC. Warn prominently about broad grants, losing one's own access and downstream grants. Avoid implicit SET ROLE or editing another grantor's entries. Block dependent revocations unless resolved explicitly. [GRANT](https://www.postgresql.org/docs/18/sql-grant.html) and [REVOKE](https://www.postgresql.org/docs/18/sql-revoke.html)
4. Preview column-level consequences. Revoking SELECT on one column cannot override table SELECT. Revoking table SELECT can also remove corresponding column grants. Show those effects and require review of any proposed re-grants to preserve selected columns. Compare both table and column ACLs before commit.
5. Use a fresh baseline and the shared transactional executor. Capture PostgreSQL warnings about ungranted or unrevoked privileges. Roll back a partial result if the requested direct changes or expected grant options do not match. After commit reread effective access, invalidate affected metadata and explain surviving access paths. Never revoke unrelated memberships to make an effective checkbox clear.

**Acceptance example.** Give `analyst` SELECT through `report_readers` and directly. Revoke the direct grant. The direct checkbox clears, effective SELECT remains, and the UI names the group when its membership is visible. Verify with a real analyst session. Repeat with PUBLIC and with a downstream grant that makes RESTRICT fail.

### Roles and future objects

- Add a server-level **Roles** view. List login capability and memberships, create NOLOGIN group roles, rename managed groups, grant or revoke membership and ADMIN OPTION. Support membership INHERIT and SET options only on compatible versions. Check cycles and show the cluster-wide impact. Read back membership and refresh access displays across known databases. [Role membership](https://www.postgresql.org/docs/18/role-membership.html)
- For DROP ROLE show ownership and grant dependencies across databases where visible, refuse protected/current roles, and let PostgreSQL refuse unresolved dependencies. Never issue DROP OWNED or REASSIGN OWNED implicitly. Leave password entry, elevated role attributes and login provisioning outside this editor. [DROP ROLE](https://www.postgresql.org/docs/18/sql-droprole.html)
- Add a separate **Default privileges** editor backed by `pg_default_acl`. Select the creating role, database, global or per-schema scope, and object class, initially tables and sequences. Show the exact ALTER DEFAULT PRIVILEGES statement and explain that schema grants add to global defaults. Test creation by the selected role and a different role. [ALTER DEFAULT PRIVILEGES](https://www.postgresql.org/docs/18/sql-alterdefaultprivileges.html)

## TCL transaction controls in the query tab

Keep today's autocommit behavior on a new writable tab. Add **Begin**, **Commit**, **Rollback**, **Savepoint**, **Rollback to…** and **Release…** to `QueryTabView`. Show transaction state and elapsed time even when the messages pane is hidden. Choose server default, Read Committed, Repeatable Read or Serializable and optional READ ONLY at Begin. A later optional manual mode may begin lazily before the next script. The first release uses explicit Begin to avoid surprising users running standalone maintenance commands. [Transaction options](https://www.postgresql.org/docs/18/sql-set-transaction.html)

### Establish the source of truth first

[QueryRunner](../src/BeharDB.Core/QueryRunner.cs) already executes scripts in order on one session and stops on failure. [QueryTabViewModel](../src/BeharDB.App/ViewModels/QueryTabViewModel.cs) lazily opens that session and streams events through a channel. Put transaction operations on that same physical connection under a single execution gate. Use one mechanism for both typed and toolbar commands, preferably explicit PostgreSQL transaction SQL. Do not mix a long-lived driver transaction object with independent typed COMMITs.

- Prototype against the pinned Npgsql package. PostgreSQL reports idle, in transaction and failed transaction at ReadyForQuery. The installed driver's XML documents this status on an internal connector. Verify public support before relying on it. Do not use reflection or infer state from the first SQL keyword, affected rows or connection-open status. [Protocol status](https://www.postgresql.org/docs/18/protocol-message-formats.html) and [Npgsql connection API](https://www.npgsql.org/doc/api/Npgsql.NpgsqlConnection.html)
- If public driver status is unavailable, test a separate short-lived observer reading `pg_stat_activity` for the pinned backend PID, database and backend start time on the same server after the reader drains. Establish identity before user SQL. Use fresh snapshots, bounded retries for transient active state and a session generation check. Avoid injecting probes into the user's transaction. Measure the extra round trip and connection demand. [Activity states](https://www.postgresql.org/docs/18/monitoring-stats.html)
- If pooling proxies, permissions, disabled tracking, timeouts or ambiguous identity prevent reliable observation, display **Unknown** and keep explicit SQL available. Disable state-dependent actions and warn on close. Ship mixed toolbar and SQL control only for configurations that pass the state tests. An idle backend alone cannot establish whether the preceding transaction committed or rolled back.

### State and recovery

| Observed state | Behavior |
| --- | --- |
| Disconnected / idle | Allow Begin on a writable profile. Open lazily. Disable Commit, Rollback and savepoint actions. |
| In transaction | Keep the tab's connection pinned. Enable Commit, Rollback and savepoints. Show a warning after a configurable idle interval. Never auto-commit on inactivity. |
| Failed transaction | Disable Commit and ordinary Run actions. Offer Rollback or Rollback to a valid savepoint. Keep a path to run explicit recovery SQL, including a typed savepoint name. |
| Running / cancelling | Block overlapping commands. Cancel the current statement, drain the reader, then reconcile state. Hold the gate until the producer stops. |
| Committing | Disable cancellation after dispatch. A deferred constraint failure is a server rejection. Loss of the reply means the outcome is unknown. |
| Unknown / connection lost | Preserve editor text and messages. Do not replay SQL or restore a transaction on a new session. Offer a status retry if connected or explicit reconnect if lost. Warn when a commit may have been sent. |

- Reconcile at the end of every script or selection, on errors, after cancellation, at the row limit and after toolbar actions. Stop the producer before it starts the next statement when Stop or truncation is requested. The current channel can read ahead, so cancellation of only the active command is insufficient. Test a long SELECT followed by a write. Preserve earlier committed statements when a later autocommitted statement fails.
- Generate unique quoted savepoint names. Rollback to a savepoint retains it and removes later ones. Release removes it and later ones. Track only confirmed names. Invalidate the picker on ambiguous typed controls, duplicate names, transaction chaining or session replacement. Permit explicit name entry for manual savepoints. [ROLLBACK TO](https://www.postgresql.org/docs/18/sql-rollback-to.html) and [RELEASE](https://www.postgresql.org/docs/18/sql-release-savepoint.html)
- On tab close, app exit and update restart, check active, failed, uncertain and in-flight work independently of the file dirty flag. Extend `MainWindow.OnClosing`, `MainViewModel.ConfirmExitAsync` and tab close handling. Offer **Return to tab** or **Roll back and close** for open work. Ask separately about unsaved files. Wait for in-flight commit resolution. Never silently commit. Tree disconnect and idle sweeping continue to leave query tabs alone.
- Keep read-only profiles on their existing per-statement protection, including SET handling. Disable manual TCL controls there. Row saves, designer changes and permissions remain independent. Explain that relation browsing and completion show committed metadata, even while the current tab can query its own uncommitted changes.

## Verification and rollout

Use the existing [test workflow](../.github/workflows/tests.yml) and [PostgreSQL fixture](../tests/BeharDB.Providers.PostgreSql.Tests/PostgreSqlFixture.cs). Keep cross-platform unit tests. Run the integration suite on PostgreSQL 18 and add a PostgreSQL 17 job for the catalog differences. Exercise older supported branches explicitly before enabling their controls. This proposal does not set a new minimum server version.

| Test home | Required coverage |
| --- | --- |
| `BeharDB.Providers.ContractTests` and `BeharDB.Core.Tests` | Extend fakes for optional capabilities. Verify read-only denial even on direct service calls, changed profiles, identical schema names on different databases, stale plan rejection, duplicate Apply and safe cancellation. |
| `BeharDB.Providers.PostgreSql.Tests` unit | Golden SQL for create, rename, move, swap, add, change type, constrain and drop. Exercise embedded quotes, reserved words, dots, Unicode byte limits, literals with backslashes and semicolons, unsupported expressions, name collisions and deterministic zero diffs. |
| PostgreSQL integration — DDL | Execute plans on populated tables and compare catalog identities, data, defaults, comments, constraints and dependencies after commit or rollback. Cover schema and database lifecycle, non-owner denials, composite and self FKs, invalid existing rows, validation, stale same-name replacement, a dependent view, implicit index loss, lock timeout and a second session holding a transaction. |
| PostgreSQL integration — DCL | Use an owner, limited grantor, inheriting member and unrelated login. Verify actual SELECT and denied writes, NULL versus empty ACL, PUBLIC, column grants, grant-option-only revocation, membership, defaults, concurrent ACL edits and warnings on partial grants. |
| PostgreSQL integration — TCL | Check visibility from a second connection before/after commit, rollback of DDL and data, deferred failure, savepoint recovery, cancellation, row limit, typed BEGIN/END/ABORT, AND CHAIN, read-only profiles, lost session and failed observation. Simulate lost commit acknowledgement at the driver boundary and assert there is no replay. |
| `BeharDB.App.Tests` | Use headless Avalonia and view model tests for tree selection, keyboard focus, dirty drafts, stale grids, preview equality, read-only access, confirmation cancellation, failed Apply, close/restart with a clean file and open transaction, and tab isolation. Render at minimum window size in light and dark themes. |

Run from the repository root, with Docker available for integration tests.

```shell
dotnet test BeharDB.slnx --filter 'Category!=Integration'
dotnet test tests/BeharDB.Providers.PostgreSql.Tests/BeharDB.Providers.PostgreSql.Tests.csproj --filter 'Category=Integration'
```

**Release gate.** Require the tests for each increment, a manual two-session walkthrough and updated README, help, shortcuts and release notes. Extend the current in-use database deletion test to cover both refusal and opted-in force. Keep restore-replace, row-save atomicity, read-only scripts, IntelliSense and tree idle tests green. Record operation kind, duration, step and SQLSTATE for diagnostics without saving SQL text, credentials or row values.

**Fallback.** Gate each editor independently by provider capability. If a version fails round-trip or state tests, retain inspection and SQL export and suppress the affected write controls. Preserve access to recovery actions for already-open transactions. Disabling a feature cannot reverse committed database changes.
