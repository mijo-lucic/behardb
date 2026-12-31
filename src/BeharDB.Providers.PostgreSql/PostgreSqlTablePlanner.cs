using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using BeharDB.Providers.Abstractions;

namespace BeharDB.Providers.PostgreSql;

/// <summary>
/// Turns the difference between a table and its draft into ordered statements. Each statement uses the names that
/// are in effect when it runs. Everything in a statement is a quoted name, a quoted literal or a word chosen here.
/// </summary>
internal sealed class PostgreSqlTablePlanner
{
    internal static readonly ImmutableArray<string> Expressions =
        ["now()", "clock_timestamp()", "CURRENT_DATE", "CURRENT_USER", "gen_random_uuid()"];

    // These give each existing row a value of its own, which rewrites the table.
    private static readonly ImmutableArray<string> VolatileExpressions = ["clock_timestamp()", "gen_random_uuid()"];

    private readonly TableStructure _before;
    private readonly TableDraft _draft;
    private readonly ImmutableArray<ChangeStep>.Builder _steps = ImmutableArray.CreateBuilder<ChangeStep>();
    private readonly List<string> _warnings = [];
    private readonly List<string> _confirmations = [];
    private string _table;

    private PostgreSqlTablePlanner(TableStructure before, TableDraft draft)
    {
        _before = before;
        _draft = draft;
        _table = QuoteTable(before.Target.Schema, before.Name ?? draft.Name);
    }

    internal static TableChangePlan Plan(TableStructure baseline, TableDraft draft)
    {
        if (baseline.InspectionReason is { } reason) throw new InvalidOperationException(reason);
        var planner = new PostgreSqlTablePlanner(baseline, draft);
        string? requiredName = null;
        if (draft.Drop)
        {
            requiredName = planner.DropTable();
        }
        else
        {
            planner.Check();
            if (baseline.IsNew) planner.Create();
            else planner.Alter();
        }
        planner.WarnAboutLocks();
        return new TableChangePlan(baseline, draft, planner._steps.ToImmutable())
        {
            Warnings = [.. planner._warnings],
            Confirmations = [.. planner._confirmations],
            RequiredName = requiredName,
        };
    }

    private static string Quote(string name) => PostgreSqlDialect.Instance.QuoteIdentifier(name);

    private static string QuoteTable(string schema, string name) => PostgreSqlDialect.Instance.QuoteTable(schema, name);

    private static string Literal(string text) => text.Contains('\0')
        ? throw new InvalidOperationException("Values and comments cannot contain a zero byte.")
        : PostgreSqlDialect.QuoteLiteral(text);

    private static string List(IEnumerable<string> names) => string.Join(", ", names.Select(Quote));

    private void Step(string description, string sql, TableLock tableLock = TableLock.AccessExclusive, bool readsRows = false) =>
        _steps.Add(new ChangeStep(description, sql) { Lock = tableLock, ReadsRows = readsRows });

    private void AlterTable(string description, string action, TableLock tableLock = TableLock.AccessExclusive, bool readsRows = false) =>
        Step(description, $"ALTER TABLE {_table} {action}", tableLock, readsRows);

    private string DropTable()
    {
        if (_before.IsNew) throw new InvalidOperationException("The table does not exist yet.");
        // Something can depend on a column in a way that would block its removal, and still belong to the table.
        var own = _before.Dependents.Where(d => d.Automatic).Select(d => d.ObjectId).Append(_before.RelationId).ToHashSet();
        Block($"the table {_before.Name}", _before.Dependents.Where(d => !own.Contains(d.ObjectId)));
        string rows = _before.EstimatedRows is { } count
            ? string.Create(CultureInfo.InvariantCulture, $"about {count:N0} rows") : "an unknown number of rows";
        _confirmations.Add($"The table {_before.Target.Schema}.{_before.Name} and {rows} are deleted. Only a backup can bring them back."
            + AlsoRemoved(_before.Dependents.Where(d => d.Automatic)));
        Step($"Drop {_before.Name}", $"DROP TABLE {_table} RESTRICT");
        return $"{_before.Target.Schema}.{_before.Name}";
    }

    private void WarnAboutLocks()
    {
        if (_before.IsNew || _steps.Count == 0) return;
        string rows = _before.EstimatedRows is { } count
            ? string.Create(CultureInfo.InvariantCulture, $" It has about {count:N0} rows.") : "";
        string time = _steps.Any(s => s.ReadsRows) ? $" Checking or rewriting rows takes longer on a large table.{rows}" : "";
        _warnings.Add(_steps.Max(s => s.Lock) switch
        {
            TableLock.AccessExclusive => "Other sessions cannot read or change the table until the changes are applied.",
            TableLock.ShareRowExclusive => "Other sessions can read the table but not change it until the changes are applied.",
            _ => "Other sessions can read and change rows while this runs.",
        } + time);
    }

    private static void Block(string what, IEnumerable<StructureDependent> dependents)
    {
        var blockers = dependents.Select(d => d.Description).Distinct().ToList();
        if (blockers.Count > 0)
            throw new InvalidOperationException($"Cannot remove {what}, because this depends on it: {string.Join(", ", blockers)}. Change that first.");
    }

    private static string AlsoRemoved(IEnumerable<StructureDependent> dependents)
    {
        var names = dependents.Select(d => d.Description).Distinct().ToList();
        return names.Count == 0 ? "" : $" Also removed: {string.Join(", ", names)}.";
    }

    // --- Validation ---

    private IEnumerable<DraftColumn> KeptColumns => _draft.Columns.Where(c => !c.Removed);

    private IEnumerable<DraftConstraint> NewConstraints => _draft.Constraints.Skip(_before.Constraints.Length);

    /// <summary>The constraints that the removal of a column takes along.</summary>
    private HashSet<uint> _lostWithColumn = [];

    private void Check()
    {
        CheckName(_draft.Name);
        if (_draft.Schema is { } schema)
        {
            if (_before.IsNew && schema != _before.Target.Schema)
                throw new InvalidOperationException("Create the table in the schema it was started in.");
            CheckName(schema);
        }
        if (_draft.Owner is { } owner) CheckName(owner);

        if (_draft.Columns.Length < _before.Columns.Length
            || _before.Columns.Where((c, i) => _draft.Columns[i].Id != c.Id).Any()
            || _draft.Columns.Skip(_before.Columns.Length).Any(c => c.Id.HasValue || c.Removed))
            throw new InvalidOperationException("The draft does not list the columns of the table. Reload the design.");
        if (_draft.Constraints.Length < _before.Constraints.Length
            || _before.Constraints.Where((c, i) => _draft.Constraints[i].Id != c.Id || _draft.Constraints[i].Kind != c.Kind).Any()
            || NewConstraints.Any(c => c.Id.HasValue || c.Removed))
            throw new InvalidOperationException("The draft does not list the constraints of the table. Reload the design.");

        if (!KeptColumns.Any() && (_before.IsNew || _before.Columns.Length > 0))
            throw new InvalidOperationException(_before.IsNew ? "Add at least one column." : "Keep at least one column, or drop the table.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in KeptColumns)
        {
            CheckName(column.Name);
            if (!names.Add(column.Name)) throw new InvalidOperationException($"Duplicate column name “{column.Name}”.");
            if (column.DefaultLiteral != null && column.DefaultExpression != null)
                throw new InvalidOperationException($"Give “{column.Name}” one default.");
        }

        var removed = _draft.Columns.Where(c => c is { Removed: true, Id: not null }).Select(c => c.Id!.Value).ToHashSet();
        _lostWithColumn = _before.Dependents.Where(d => d.Automatic && removed.Contains(d.ColumnId)).Select(d => d.ObjectId).ToHashSet();
        var constraints = new HashSet<string>(StringComparer.Ordinal);
        int primaryKeys = _before.IsNew && KeptColumns.Any(c => c.PrimaryKey) ? 1 : 0;
        for (int i = 0; i < _draft.Constraints.Length; ++i)
        {
            var constraint = _draft.Constraints[i];
            if (i < _before.Constraints.Length) CheckExisting(_before.Constraints[i], constraint);
            if (constraint.Removed || _lostWithColumn.Contains(constraint.Id ?? 0)) continue;
            CheckName(constraint.Name);
            if (!constraints.Add(constraint.Name))
                throw new InvalidOperationException($"Duplicate constraint name “{constraint.Name}”.");
            if (constraint.Kind == ConstraintKind.PrimaryKey) ++primaryKeys;
        }
        if (primaryKeys > 1)
            throw new InvalidOperationException("A table can have one primary key. Remove the existing one first.");
    }

    private void CheckExisting(StructureConstraint before, DraftConstraint after)
    {
        bool changed = after.Removed || after.Name != before.Name || after.Timing != before.Timing || after.Validated != before.Validated;
        if (!changed) return;
        if (!before.CanEdit)
            throw new InvalidOperationException($"“{before.Name}” can only be changed in a query tab.");
        if (after.Removed) return;
        if (_lostWithColumn.Contains(before.Id))
            throw new InvalidOperationException($"“{before.Name}” is removed together with its column. Undo its other changes.");
        if (after.Timing != before.Timing && before.Kind != ConstraintKind.ForeignKey)
            throw new InvalidOperationException("Only a foreign key can change when it is checked. Remove the constraint and add another.");
        if (after.Validated != before.Validated && (before.Validated || !before.Enforced))
            throw new InvalidOperationException($"“{before.Name}” cannot be validated.");
    }

    private void CheckName(string name)
    {
        int limit = _before.Target.IdentifierBytes;
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
            throw new InvalidOperationException("Enter a table name and a name for every column and constraint.");
        if (Encoding.UTF8.GetByteCount(name) > limit)
            throw new InvalidOperationException($"“{name}” exceeds the server limit of {limit} bytes.");
    }

    // --- Statements ---

    private void Create()
    {
        var key = _draft.Columns.Where(c => c.PrimaryKey).ToList();
        if (key.Count == 1 && key[0].Unique)
            throw new InvalidOperationException("A single-column primary key is already unique.");
        var parts = _draft.Columns.Select(ColumnDefinition).ToList();
        if (key.Count > 0) parts.Add($"PRIMARY KEY ({List(key.Select(c => c.Name))})");
        parts.AddRange(Ordered(NewConstraints).Select(ConstraintDefinition));
        Step($"Create {_draft.Name}", $"CREATE TABLE {_table} (\n    {string.Join(",\n    ", parts)}\n)");
        Comments();
        ChangeOwner();
    }

    private void Alter()
    {
        RemoveConstraints();
        RemoveColumns();
        RenameTable();
        Rename("constraint", "RENAME CONSTRAINT", _before.Constraints.Zip(_draft.Constraints)
            .Where(c => !c.Second.Removed && !_lostWithColumn.Contains(c.First.Id)).Select(c => (c.First.Name, c.Second.Name)));
        if (Rename("column", "RENAME COLUMN", _before.Columns.Zip(_draft.Columns)
            .Where(c => !c.Second.Removed).Select(c => (c.First.Name, c.Second.Name))))
            _warnings.Add("Queries, functions and programs that use an old column name stop working. Views and foreign keys follow the rename.");
        foreach (var (before, after) in _before.Columns.Zip(_draft.Columns))
        {
            if (!after.Removed) AlterColumn(before, after);
        }
        AddColumns();
        foreach (var constraint in Ordered(NewConstraints)) AddConstraint(constraint);
        foreach (var (before, after) in _before.Constraints.Zip(_draft.Constraints))
        {
            if (!after.Removed && !_lostWithColumn.Contains(before.Id)) AlterConstraint(before, after);
        }
        Comments();
        ChangeOwner();
    }

    private void RemoveConstraints()
    {
        var removed = _before.Constraints.Zip(_draft.Constraints).Where(c => c.Second.Removed).Select(c => c.First).ToList();
        var ids = removed.Select(c => c.Id).ToHashSet();
        // A foreign key of the table to itself needs the key that may go as well.
        foreach (var constraint in removed.OrderBy(c => c.Kind == ConstraintKind.ForeignKey ? 0 : 1))
        {
            Block($"the constraint {constraint.Name}", _before.Dependents
                .Where(d => d.ConstraintId == constraint.Id && !d.Automatic && !ids.Contains(d.ObjectId)));
            _warnings.Add(constraint.Kind == ConstraintKind.PrimaryKey
                ? $"Without the primary key {constraint.Name}, rows of this table cannot be edited in BeharDB."
                : $"{constraint.Name} no longer protects the rows of this table.");
            AlterTable($"Remove constraint {constraint.Name}", $"DROP CONSTRAINT {Quote(constraint.Name)} RESTRICT");
        }
    }

    private void RemoveColumns()
    {
        var constraints = _before.Constraints.Zip(_draft.Constraints).Where(c => c.Second.Removed).Select(c => c.First.Id).ToHashSet();
        foreach (var (column, after) in _before.Columns.Zip(_draft.Columns))
        {
            if (!after.Removed) continue;
            var dependents = _before.Dependents.Where(d => d.ColumnId == column.Id && !constraints.Contains(d.ObjectId)).ToList();
            // Before PostgreSQL 14 a computed column silently goes with the column it is computed from.
            Block($"the column {column.Name}", dependents.Where(d => !d.Automatic || d.ObjectId == _before.RelationId));
            _confirmations.Add($"The column {column.Name} and all its values are deleted. Only a backup can bring them back."
                + AlsoRemoved(dependents));
            AlterTable($"Remove {column.Name}", $"DROP COLUMN {Quote(column.Name)} RESTRICT");
        }
    }

    private void RenameTable()
    {
        string schema = _before.Target.Schema;
        bool renamed = _draft.Name != _before.Name;
        if (renamed)
        {
            AlterTable($"Rename {_before.Name}", $"RENAME TO {Quote(_draft.Name)}");
            _table = QuoteTable(schema, _draft.Name);
        }
        bool moved = _draft.Schema is { } target && target != schema;
        if (moved)
        {
            AlterTable($"Move to {_draft.Schema}", $"SET SCHEMA {Quote(_draft.Schema!)}");
            _table = QuoteTable(_draft.Schema!, _draft.Name);
        }
        if (renamed || moved)
            _warnings.Add("Queries, functions and programs that use the old table name stop working. Views and foreign keys follow the table.");
    }

    /// <summary>Renames in an order in which each new name is free. Returns whether there was anything to rename.</summary>
    private bool Rename(string what, string action, IEnumerable<(string From, string To)> all)
    {
        var names = all.ToList();
        var occupied = names.Select(n => n.From).ToHashSet(StringComparer.Ordinal);
        var pending = names.Where(n => n.From != n.To).ToList();
        bool any = pending.Count > 0;
        while (pending.Count > 0)
        {
            int next = pending.FindIndex(n => !occupied.Contains(n.To));
            if (next < 0)
                throw new InvalidOperationException($"“{pending[0].To}” is still the name of another {what}. Apply one of the renames with a temporary name first.");
            var (from, to) = pending[next];
            pending.RemoveAt(next);
            occupied.Remove(from);
            occupied.Add(to);
            AlterTable($"Rename {from}", $"{action} {Quote(from)} TO {Quote(to)}");
        }
        return any;
    }

    private void AlterColumn(StructureColumn before, DraftColumn after)
    {
        bool typeChanged = !PostgreSqlType.Same(before.Type, after.Type);
        bool defaultChanged = after.DefaultLiteral != null || after.DefaultExpression != before.DefaultExpression;
        bool modeChanged = after.Identity != before.IsIdentity
            || (after.Identity && after.IdentityAlways != (before.Generation == StructureColumn.IdentityAlways));
        if (after.PrimaryKey != before.PrimaryKeyPosition > 0 || after.Unique)
            throw new InvalidOperationException("Change the keys of an existing table under Constraints.");
        if (before.IsComputed && (typeChanged || defaultChanged || modeChanged || after.Nullable != before.Nullable))
            throw new InvalidOperationException($"“{before.Name}” is computed. Change how in a query tab.");

        string column = Quote(after.Name);
        void Change(string description, string action, bool readsRows = false) =>
            AlterTable($"{description} {after.Name}", $"ALTER COLUMN {column} {action}", readsRows: readsRows);

        var type = PostgreSqlType.Parse(after.Type);
        if (after.Identity && (modeChanged || typeChanged)) CheckIdentity(after, type);
        bool nullable = after.Nullable && !after.Identity;
        if (nullable && !before.Nullable && KeepsPrimaryKey(before))
            throw new InvalidOperationException($"“{after.Name}” is in the primary key, so it cannot be nullable.");

        // Out of the way first: the old default may have no meaning in the new type.
        bool hasDefault = after.DefaultLiteral != null || after.DefaultExpression != null;
        if (defaultChanged && before.DefaultExpression != null && (typeChanged || !hasDefault))
            Change("Remove default of", "DROP DEFAULT");
        if (before.IsIdentity && !after.Identity)
        {
            Change("Remove identity of", "DROP IDENTITY");
            _warnings.Add($"{after.Name} no longer gets a number by itself, and its sequence is removed.");
        }
        if (typeChanged)
        {
            if (type is null) throw UnknownType(after);
            Change("Change type of", $"TYPE {type.Sql}" + (after.ExplicitCast ? $" USING {column}::{type.Sql}" : ""), readsRows: true);
            if (PostgreSqlType.Parse(before.Type) is not { } old || !type.Holds(old))
                _confirmations.Add($"The values of {after.Name} are converted from {before.Type} to {type.Sql}. "
                    + (after.ExplicitCast ? "The explicit cast can shorten or round them without an error."
                        : "This can round them. If a value does not fit, nothing is changed."));
            _warnings.Add($"Changing the type of {after.Name} rebuilds its indexes and can rewrite the table.");
            if (!defaultChanged && before.DefaultExpression != null)
                _warnings.Add($"The default of {after.Name} is converted too. If the server refuses it, choose another default.");
        }
        if (nullable != before.Nullable)
        {
            Change(nullable ? "Allow NULL in" : "Require a value in", nullable ? "DROP NOT NULL" : "SET NOT NULL", readsRows: !nullable);
            if (!nullable) _warnings.Add($"If {after.Name} is NULL in any row, nothing is changed.");
        }
        if (after.Identity && modeChanged)
        {
            string mode = after.IdentityAlways ? "GENERATED ALWAYS" : "GENERATED BY DEFAULT";
            Change("Set identity of", before.IsIdentity ? $"SET {mode}" : $"ADD {mode} AS IDENTITY");
            if (!before.IsIdentity)
                _warnings.Add($"The numbers of {after.Name} start at 1. If rows already have values there, move its sequence on in a query tab before you insert.");
        }
        if (defaultChanged && hasDefault)
        {
            Change("Set default of", $"SET DEFAULT {Default(after)}");
            _warnings.Add($"The new default of {after.Name} is for new rows. Existing rows keep their values.");
        }
    }

    private bool KeepsPrimaryKey(StructureColumn column) => column.PrimaryKeyPosition > 0 &&
        !_before.Constraints.Zip(_draft.Constraints).Any(c => c.First.Kind == ConstraintKind.PrimaryKey
            && (c.Second.Removed || _lostWithColumn.Contains(c.First.Id)));

    private void AddColumns()
    {
        foreach (var column in _draft.Columns.Skip(_before.Columns.Length))
        {
            if (column.PrimaryKey || column.Unique)
                throw new InvalidOperationException("Add keys to an existing table under Constraints.");
            if (!column.Nullable && !column.Identity && column.DefaultLiteral is null && column.DefaultExpression is null)
                throw new InvalidOperationException("Supply a default for a required new column so existing rows have a value.");
            bool rewrites = column.Identity || VolatileExpressions.Contains(column.DefaultExpression ?? "");
            if (rewrites) _warnings.Add($"Adding {column.Name} gives every existing row its own value, which rewrites the table.");
            AlterTable($"Add {column.Name}", $"ADD COLUMN {ColumnDefinition(column)}", readsRows: rewrites);
        }
    }

    private static string ColumnDefinition(DraftColumn column)
    {
        var type = PostgreSqlType.Parse(column.Type) ?? throw UnknownType(column);
        string sql = $"{Quote(column.Name)} {type.Sql}";
        if (column.Identity)
        {
            CheckIdentity(column, type);
            sql += column.IdentityAlways ? " GENERATED ALWAYS AS IDENTITY" : " GENERATED BY DEFAULT AS IDENTITY";
        }
        if (column.DefaultLiteral != null || column.DefaultExpression != null) sql += $" DEFAULT {Default(column)}";
        if (!column.Nullable && !column.PrimaryKey && !column.Identity) sql += " NOT NULL";
        return column.Unique ? sql + " UNIQUE" : sql;
    }

    private static InvalidOperationException UnknownType(DraftColumn column) => new(
        $"Choose a supported type for “{column.Name}”, such as text, varchar(20) or numeric(10,2).");

    private static void CheckIdentity(DraftColumn column, PostgreSqlType? type)
    {
        if (type is not { IsInteger: true } || column.DefaultLiteral != null || column.DefaultExpression != null)
            throw new InvalidOperationException("Identity requires an integer type without a default.");
    }

    private static string Default(DraftColumn column)
    {
        if (column.DefaultLiteral is { } literal) return Literal(literal);
        return Expressions.Contains(column.DefaultExpression!) ? column.DefaultExpression!
            : throw new InvalidOperationException($"Set the default “{column.DefaultExpression}” in a query tab.");
    }

    /// <summary>Keys first, since a foreign key of the table to itself may refer to one.</summary>
    private static IEnumerable<DraftConstraint> Ordered(IEnumerable<DraftConstraint> constraints) => constraints.OrderBy(c => c.Kind switch
    {
        ConstraintKind.PrimaryKey => 0,
        ConstraintKind.Unique => 1,
        ConstraintKind.Check => 2,
        _ => 3,
    });

    private void AddConstraint(DraftConstraint constraint)
    {
        bool foreignKey = constraint.Kind == ConstraintKind.ForeignKey;
        string sql = ConstraintDefinition(constraint);
        if (!constraint.Validated)
        {
            if (!foreignKey && constraint.Kind != ConstraintKind.Check)
                throw new InvalidOperationException("Only a foreign key or a check can be added without checking existing rows.");
            sql += " NOT VALID";
            _warnings.Add($"{constraint.Name} applies to new and changed rows. Existing rows are not checked until you validate it.");
        }
        else
        {
            _warnings.Add($"If existing rows do not meet {constraint.Name}, nothing is changed.");
        }
        if (constraint.Kind == ConstraintKind.PrimaryKey && constraint.Columns.Any(c => _draft.Columns[c].Nullable))
            _warnings.Add($"The columns of {constraint.Name} no longer allow NULL.");
        AlterTable($"Add constraint {constraint.Name}", $"ADD {sql}",
            foreignKey ? TableLock.ShareRowExclusive : TableLock.AccessExclusive, constraint.Validated);
    }

    private string ConstraintDefinition(DraftConstraint constraint)
    {
        string sql = $"CONSTRAINT {Quote(constraint.Name)} " + constraint.Kind switch
        {
            ConstraintKind.PrimaryKey => $"PRIMARY KEY ({KeyColumns(constraint)})",
            ConstraintKind.Unique => $"UNIQUE ({KeyColumns(constraint)})",
            ConstraintKind.ForeignKey => ForeignKey(constraint),
            ConstraintKind.Check => $"CHECK ({Condition(constraint)})",
            _ => throw new InvalidOperationException($"Add “{constraint.Name}” in a query tab."),
        };
        if (constraint.Timing == ConstraintTiming.NotDeferrable) return sql;
        if (constraint.Kind == ConstraintKind.Check) throw new InvalidOperationException("A check cannot be deferred.");
        return $"{sql} {Timing(constraint.Timing)}";
    }

    private static string Timing(ConstraintTiming timing) => timing switch
    {
        ConstraintTiming.InitiallyDeferred => "DEFERRABLE INITIALLY DEFERRED",
        ConstraintTiming.InitiallyImmediate => "DEFERRABLE INITIALLY IMMEDIATE",
        _ => "NOT DEFERRABLE",
    };

    private DraftColumn ColumnAt(int position, DraftConstraint constraint) =>
        position >= 0 && position < _draft.Columns.Length && !_draft.Columns[position].Removed ? _draft.Columns[position]
            : throw new InvalidOperationException($"“{constraint.Name}” uses a column that is missing or removed. Choose another.");

    private string KeyColumns(DraftConstraint constraint)
    {
        if (constraint.Columns.Count == 0)
            throw new InvalidOperationException($"Choose the columns of “{constraint.Name}”.");
        var names = constraint.Columns.Select(c => ColumnAt(c, constraint).Name).ToList();
        if (names.Distinct().Count() != names.Count)
            throw new InvalidOperationException($"“{constraint.Name}” uses a column twice.");
        return List(names);
    }

    private string ForeignKey(DraftConstraint constraint)
    {
        if (constraint.Target is not { } target)
            throw new InvalidOperationException($"Choose the key that “{constraint.Name}” refers to.");
        string columns = KeyColumns(constraint);
        if (target.Columns.Count != constraint.Columns.Count)
            throw new InvalidOperationException($"“{constraint.Name}” needs {target.Columns.Count} column(s) to match the key it refers to.");

        // A table that refers to itself does so by the names this plan gives it.
        bool self = !_before.IsNew && target.RelationId == _before.RelationId;
        string table = self ? _table : QuoteTable(target.Schema, target.Table);
        var referenced = target.Columns.Select(c => !self ? c.Name
            : _draft.Columns.FirstOrDefault(d => d.Id == c.Id && !d.Removed)?.Name
                ?? throw new InvalidOperationException($"“{constraint.Name}” refers to a column that is removed."));

        for (int i = 0; i < target.Columns.Count; ++i)
        {
            var local = ColumnAt(constraint.Columns[i], constraint);
            if (BaseType(local.Type) != BaseType(target.Columns[i].Type))
                _warnings.Add($"{local.Name} is {local.Type}, but {target.Table}.{target.Columns[i].Name} is {target.Columns[i].Type}.");
            foreach (var action in new[] { constraint.OnUpdate, constraint.OnDelete }.Distinct())
            {
                bool required = !local.Nullable || local.PrimaryKey || local.Identity;
                if (required && (action == ReferentialAction.SetNull || (action == ReferentialAction.SetDefault
                    && local.DefaultLiteral is null && local.DefaultExpression is null)))
                    _warnings.Add($"{Action(action)} of {constraint.Name} cannot work: {local.Name} needs a value and would get none.");
            }
        }
        return $"FOREIGN KEY ({columns}) REFERENCES {table} ({List(referenced)})"
            + (constraint.MatchFull ? " MATCH FULL" : "")
            + (constraint.OnUpdate == ReferentialAction.NoAction ? "" : $" ON UPDATE {Action(constraint.OnUpdate)}")
            + (constraint.OnDelete == ReferentialAction.NoAction ? "" : $" ON DELETE {Action(constraint.OnDelete)}");
    }

    private static string BaseType(string type) => PostgreSqlType.Parse(type)?.Name ?? type;

    private static string Action(ReferentialAction action) => action switch
    {
        ReferentialAction.Restrict => "RESTRICT",
        ReferentialAction.Cascade => "CASCADE",
        ReferentialAction.SetNull => "SET NULL",
        ReferentialAction.SetDefault => "SET DEFAULT",
        _ => "NO ACTION",
    };

    private string Condition(DraftConstraint constraint)
    {
        if (constraint.Check is not { Conditions.Count: > 0 } check)
            throw new InvalidOperationException($"Give “{constraint.Name}” a condition.");
        return string.Join(check.MatchAny ? " OR " : " AND ", check.Conditions.Select(c =>
        {
            string column = Quote(ColumnAt(c.Column, constraint).Name);
            bool nullTest = c.Operator is CheckOperator.IsNull or CheckOperator.IsNotNull;
            if (nullTest ? c.Values.Count > 0 : c.Values.Count == 0 || (c.Values.Count > 1 && c.Operator != CheckOperator.In))
                throw new InvalidOperationException($"Give each condition of “{constraint.Name}” the values it compares with.");
            return c.Operator switch
            {
                CheckOperator.IsNull => $"{column} IS NULL",
                CheckOperator.IsNotNull => $"{column} IS NOT NULL",
                CheckOperator.In => $"{column} IN ({string.Join(", ", c.Values.Select(Literal))})",
                CheckOperator.NotEqual => $"{column} <> {Literal(c.Values[0])}",
                CheckOperator.Less => $"{column} < {Literal(c.Values[0])}",
                CheckOperator.LessOrEqual => $"{column} <= {Literal(c.Values[0])}",
                CheckOperator.Greater => $"{column} > {Literal(c.Values[0])}",
                CheckOperator.GreaterOrEqual => $"{column} >= {Literal(c.Values[0])}",
                _ => $"{column} = {Literal(c.Values[0])}",
            };
        }));
    }

    private void AlterConstraint(StructureConstraint before, DraftConstraint after)
    {
        if (after.Timing != before.Timing)
            AlterTable($"Change when {after.Name} is checked", $"ALTER CONSTRAINT {Quote(after.Name)} {Timing(after.Timing)}");
        if (after.Validated != before.Validated)
        {
            AlterTable($"Validate {after.Name}", $"VALIDATE CONSTRAINT {Quote(after.Name)}", TableLock.ShareUpdateExclusive, readsRows: true);
            _warnings.Add($"If existing rows do not meet {after.Name}, nothing is changed.");
        }
    }

    private void Comments()
    {
        void Comment(string what, string target, string? before, string? after)
        {
            if (before != after)
                Step($"Comment on {what}", $"COMMENT ON {target} IS {(after is null ? "NULL" : Literal(after))}", TableLock.ShareUpdateExclusive);
        }

        Comment(_draft.Name, $"TABLE {_table}", _before.Comment, _draft.Comment);
        for (int i = 0; i < _draft.Columns.Length; ++i)
        {
            var column = _draft.Columns[i];
            if (!column.Removed)
                Comment(column.Name, $"COLUMN {_table}.{Quote(column.Name)}",
                    i < _before.Columns.Length ? _before.Columns[i].Comment : null, column.Comment);
        }
    }

    private void ChangeOwner()
    {
        if (_draft.Owner is not { } owner || owner == (_before.Owner ?? _before.Target.Role)) return;
        AlterTable($"Give to {owner}", $"OWNER TO {Quote(owner)}");
        _confirmations.Add($"{owner} becomes the owner. {_before.Target.Role} may no longer be able to change this table.");
    }

    // --- Check of the result ---

    /// <summary>Compares the table that the statements left behind with the draft. Returns what differs, or null.</summary>
    internal static string? FindDifference(TableChangePlan plan, TableStructure after)
    {
        var (before, draft) = (plan.Baseline, plan.Draft);
        if (after.Target.DatabaseId != before.Target.DatabaseId || after.Target.Role != before.Target.Role
            || (!before.IsNew && after.RelationId != before.RelationId)) return "the table itself";
        if (after.Comment != draft.Comment) return "the comment of the table";
        if (draft.Owner != null && after.Owner != draft.Owner) return "the owner";

        var newKey = draft.Constraints.Where(c => c is { Kind: ConstraintKind.PrimaryKey, Id: null }).SelectMany(c => c.Columns).ToHashSet();
        var expected = draft.Columns.Select((column, position) => (column, position)).Where(c => !c.column.Removed).ToList();
        if (!after.Columns.Select(c => c.Name).SequenceEqual(expected.Select(c => c.column.Name))) return "the columns";
        foreach (var ((column, position), actual) in expected.Zip(after.Columns))
        {
            bool nullable = column.Nullable && !(before.IsNew && column.PrimaryKey) && !column.Identity && !newKey.Contains(position);
            if (!PostgreSqlType.Same(column.Type, actual.Type) || nullable != actual.Nullable || column.Comment != actual.Comment
                || column.Identity != actual.IsIdentity
                || (column.Identity && column.IdentityAlways != (actual.Generation == StructureColumn.IdentityAlways))
                || (column.DefaultLiteral ?? column.DefaultExpression) is null != actual.DefaultExpression is null)
                return $"the column {column.Name}";
        }

        var constraints = after.Constraints.ToDictionary(c => c.Name, StringComparer.Ordinal);
        // PostgreSQL 18 also lists NOT NULL as a constraint; the columns have been compared already.
        foreach (var constraint in draft.Constraints.Where(c => c is { Removed: false, Kind: not ConstraintKind.NotNull }))
        {
            bool found = constraints.TryGetValue(constraint.Name, out var actual);
            if (constraint.Id is null)
            {
                if (!found || actual!.Kind != constraint.Kind || actual.Timing != constraint.Timing
                    || (actual.Validated != constraint.Validated && !before.IsNew)
                    || actual.ReferencedRelationId != (constraint.Target?.RelationId ?? 0))
                    return $"the constraint {constraint.Name}";
            }
            else if (found && (actual!.Timing != constraint.Timing || actual.Validated != constraint.Validated))
            {
                return $"the constraint {constraint.Name}";
            }
            else if (!found && !before.Dependents.Any(d => d.ObjectId == constraint.Id
                && draft.Columns.Any(c => c.Removed && c.Id == d.ColumnId)))
            {
                return $"the constraint {constraint.Name}";
            }
        }
        return null;
    }
}
