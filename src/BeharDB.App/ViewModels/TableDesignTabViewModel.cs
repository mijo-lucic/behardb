using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>All edits stay local until a specific, reviewed plan is applied.</summary>
public sealed partial class TableDesignTabViewModel : TabViewModel
{
    private readonly TableDesigner _designer;
    private TableStructure? _baseline;
    private TableChangePlan? _review;
    private CancellationTokenSource? _cancel;
    private bool _needsReload;

    // Each edit is a whole draft, so undoing one is going back to the draft before it.
    private readonly Stack<TableDraft> _undo = new();
    private readonly Stack<TableDraft> _redo = new();
    private TableDraft? _current;
    private (object Source, string Property)? _lastEdit;
    private bool _isFilling;
    private IReadOnlyList<KeyChoice> _keys = [];
    private (string Schema, string Table)? _otherName;

    public TableDesignTabViewModel(string schema, string? table, ConnectionProfile profile, ConnectionManager manager)
        : base(table == null ? "New table" : $"Design · {table}", profile, manager)
    {
        Schema = schema;
        Table = table;
        _designer = new TableDesigner(manager, profile);
    }

    public string Schema { get; private set; }
    public string? Table { get; private set; }
    public bool IsNew => Table is null;
    public bool IsApplying { get; private set; }
    public ObservableCollection<DesignColumnViewModel> Columns { get; } = [];
    public ObservableCollection<DesignConstraintViewModel> Constraints { get; } = [];
    public ObservableCollection<string> Schemas { get; } = [];
    public ObservableCollection<string> Owners { get; } = [];
    internal Func<string?>? CheckOpenTabs { get; set; }
    internal Func<TableChangePlan, Task>? Applied { get; set; }
    internal Action<string>? OpenSql { get; set; }

    [ObservableProperty]
    public partial string TableName { get; set; } = "";

    // As in DesignColumnViewModel: a combo box clears these when it leaves the screen.
    public string SchemaName
    {
        get;
        set
        {
            if (value != null && SetProperty(ref field, value)) Edited(this, nameof(SchemaName));
        }
    } = "";

    public string OwnerName
    {
        get;
        set
        {
            if (value != null && SetProperty(ref field, value)) Edited(this, nameof(OwnerName));
        }
    } = "";

    [ObservableProperty]
    public partial string TableComment { get; set; } = "";

    [ObservableProperty]
    public partial string Target { get; set; } = "";

    [ObservableProperty]
    public partial string Catalog { get; set; } = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsReviewing))]
    public partial string Preview { get; private set; } = "";

    /// <summary>What the changes on review do beside the statements themselves.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <summary>What the user has to accept before Apply.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NeedsAcknowledgement))]
    public partial IReadOnlyList<string> Confirmations { get; private set; } = [];

    /// <summary>What another session changed, once Apply found that the design is out of date.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Differences { get; private set; } = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool Acknowledged { get; set; }

    /// <summary>The name typed to confirm that the table is dropped.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial string TypedName { get; set; } = "";

    public bool NeedsAcknowledgement => Confirmations.Count > 0;
    public string? RequiredName => _review?.RequiredName;
    public bool IsDropping => RequiredName != null;
    public string ApplyText => IsDropping ? "Drop table" : "Apply changes";
    public bool IsReviewing => Preview.Length > 0;
    public bool CanInspect => _baseline != null && !IsRunning && !_needsReload;
    public bool TableNameReadOnly => !CanEdit;
    public bool CanEdit => _baseline is { InspectionReason: null } && !Profile.ReadOnly && !_needsReload && !IsRunning;
    public bool CanChangeSchema => CanEdit && !IsNew;
    private bool CanDrop => CanEdit && !IsNew;
    private bool CanReview => CanEdit && HasUnsavedChanges;
    private bool CanApply => CanEdit && _review != null && Approval.Covers(_review);
    private bool CanExport => !IsRunning && _review != null;
    private bool CanReload => !IsRunning;
    private bool CanUndo => CanEdit && _undo.Count > 0;
    private bool CanRedo => CanEdit && _redo.Count > 0;
    private PlanApproval Approval => new(Acknowledged, TypedName?.Trim());
    public override ICommand PrimaryCommand => ReviewCommand;
    public override ICommand StopCommand => CancelCommand;

    protected override void NotifyCommandsChanged()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanInspect));
        OnPropertyChanged(nameof(TableNameReadOnly));
        OnPropertyChanged(nameof(CanChangeSchema));
        ReloadCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        ReviewCommand.NotifyCanExecuteChanged();
        AddColumnCommand.NotifyCanExecuteChanged();
        AddConstraintCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DropCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private string CurrentOwner => _baseline?.Owner ?? _baseline?.Target.Role ?? "";

    private TableDraft Draft() => new(TableName ?? "", [.. Columns.Select(c => c.ToDraft())])
    {
        Schema = SchemaName == Schema ? null : SchemaName,
        Owner = OwnerName == CurrentOwner ? null : OwnerName,
        Comment = string.IsNullOrEmpty(TableComment) ? null : TableComment,
        Constraints = [.. Constraints.Select(c => c.ToDraft())],
    };

    partial void OnTableNameChanged(string value) => Edited(this, nameof(TableName));

    partial void OnTableCommentChanged(string value) => Edited(this, nameof(TableComment));

    /// <summary>Fields that are typed into: a run of keys in one of them is undone at once.</summary>
    private static readonly HashSet<string> Typed =
    [
        nameof(TableName), nameof(TableComment), nameof(DesignColumnViewModel.Name), nameof(DesignColumnViewModel.Type),
        nameof(DesignColumnViewModel.DefaultLiteral), nameof(DesignColumnViewModel.Comment), nameof(DesignConstraintPart.Values),
    ];

    private void Edited(object source, string property)
    {
        if (_baseline is null || IsRunning || _isFilling) return;
        var draft = Draft();
        if (draft == _current) return;
        if (_lastEdit != (source, property) || !Typed.Contains(property)) _undo.Push(_current!);
        _redo.Clear();
        _lastEdit = (source, property);
        DraftChanged(draft);
    }

    private void DraftChanged(TableDraft draft)
    {
        _current = draft;
        ClearReview();
        HasUnsavedChanges = draft != _baseline!.ToDraft();
        StatusText = HasUnsavedChanges ? "Changes are local. Review SQL before applying." : "No pending changes.";
        NotifyCommandsChanged();
    }

    private void ClearReview() => Show(null);

    /// <summary>Puts a plan on review, or takes the last one away. What the user accepted never carries over.</summary>
    private void Show(TableChangePlan? plan)
    {
        _review = plan;
        Acknowledged = false;
        TypedName = "";
        Differences = [];
        Warnings = plan is null ? [] : [.. plan.Warnings.Distinct()];
        Confirmations = plan is null ? [] : [.. plan.Confirmations];
        Preview = plan?.Sql ?? "";
        OnPropertyChanged(nameof(RequiredName));
        OnPropertyChanged(nameof(IsDropping));
        OnPropertyChanged(nameof(ApplyText));
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => GoTo(_undo, _redo);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => GoTo(_redo, _undo);

    private void GoTo(Stack<TableDraft> from, Stack<TableDraft> to)
    {
        if (!from.TryPop(out var draft)) return;
        to.Push(_current!);
        _lastEdit = null;
        Fill(draft);
        DraftChanged(draft);
    }

    /// <summary>Shows a draft of the current table in the fields.</summary>
    private void Fill(TableDraft draft)
    {
        _isFilling = true;
        try
        {
            var baseline = _baseline!;
            var clean = baseline.ToDraft();
            var more = Columns.Select(c => c.ShowsMore).ToList();
            TableName = draft.Name;
            SchemaName = draft.Schema ?? Schema;
            OwnerName = draft.Owner ?? CurrentOwner;
            TableComment = draft.Comment ?? "";
            Constraints.Clear();
            Columns.Clear();
            for (int i = 0; i < draft.Columns.Length; ++i)
            {
                bool exists = i < baseline.Columns.Length;
                var row = Row(exists ? baseline.Columns[i] : null, exists ? clean.Columns[i] : null, draft.Columns[i]);
                row.ShowsMore = i < more.Count && more[i];
                Columns.Add(row);
            }
            for (int i = 0; i < draft.Constraints.Length; ++i)
                Constraints.Add(Row(i < baseline.Constraints.Length ? baseline.Constraints[i] : null, draft.Constraints[i]));
        }
        finally { _isFilling = false; }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Back()
    {
        ClearReview();
        StatusText = HasUnsavedChanges ? "Changes are local. Review SQL before applying." : "No pending changes.";
        NotifyCommandsChanged();
    }

    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task ReloadAsync()
    {
        if (IsRunning || !await ConfirmCloseAsync()) return;
        ClearReview();
        using var request = _cancel = new CancellationTokenSource();
        IsRunning = true;
        StatusText = "Reading table design…";
        try
        {
            await LoadAsync(request.Token);
        }
        catch (OperationCanceledException) { StatusText = "Reload cancelled."; }
        catch (Exception ex) { StatusText = ex.Message; }
        finally
        {
            _cancel = null;
            IsRunning = false;
        }
    }

    private async Task<TableStructure> ReadAsync(CancellationToken ct)
    {
        try
        {
            return await _designer.ReadAsync(Schema, Table, ct);
        }
        catch (StructureConflictException) when (_otherName != null)
        {
            // The answer to a commit got lost, and the table does have the name that commit gave it.
            var structure = await _designer.ReadAsync(_otherName.Value.Schema, _otherName.Value.Table, ct);
            SetName(_otherName.Value.Schema, _otherName.Value.Table);
            return structure;
        }
    }

    private void SetName(string schema, string table)
    {
        Schema = schema;
        Table = table;
        Title = $"Design · {table}";
        OnPropertyChanged(nameof(IsNew));
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var baseline = await ReadAsync(ct);
        string problem = "";
        var choices = DesignChoices.Empty;
        if (baseline.InspectionReason is null && !Profile.ReadOnly)
        {
            try
            {
                choices = await _designer.ReadChoicesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problem = $" Schemas, owners and keys to refer to could not be read: {ex.Message}";
            }
        }
        ct.ThrowIfCancellationRequested();
        _baseline = baseline;
        _needsReload = false;
        _otherName = null;
        ClearReview();
        _undo.Clear();
        _redo.Clear();
        _lastEdit = null;
        _keys = [.. choices.Keys.Select(k => new KeyChoice(k))];
        FillChoices(Schemas, choices.Schemas, Schema);
        FillChoices(Owners, choices.Owners, CurrentOwner);
        _current = baseline.ToDraft();
        Fill(_current);
        HasUnsavedChanges = false;
        Target = $"{Profile.Name}  /  {baseline.Target.Database}  /  {Schema}     ·     {baseline.Target.Role}"
            + (baseline.Owner != null ? $"     ·     Owner {baseline.Owner}" : "");
        Catalog = baseline.Dependencies.IsEmpty ? "Nothing known depends on this table."
            : "Known to depend on this table. Programs and SQL kept in text are not listed.\n\n" + string.Join("\n", baseline.Dependencies);
        StatusText = (Profile.ReadOnly ? "Read-only connection." : baseline.InspectionReason
            ?? (IsNew ? "Name the table and add columns. Primary key order follows column order."
                : "Change columns, constraints or the table itself. Nothing happens until you apply the reviewed SQL.")) + problem;
    }

    private static void FillChoices(ObservableCollection<string> list, IEnumerable<string> names, string current)
    {
        list.Clear();
        foreach (string name in names.Union([current])) list.Add(name);
    }

    private bool IsInspecting => Profile.ReadOnly || _baseline?.InspectionReason != null;

    private DesignColumnViewModel Row(StructureColumn? column, DraftColumn? original, DraftColumn draft) =>
        new(column, original, draft, _designer.ColumnTypes, _designer.DefaultExpressions, IsNew, IsInspecting, Edited, RemoveColumn, MoveUp);

    private DesignConstraintViewModel Row(StructureConstraint? constraint, DraftConstraint draft) =>
        new(constraint, draft, Columns, _keys, () => TableName ?? "", _baseline!.Target.IdentifierBytes,
            self => Constraints.Where(c => c != self && !c.Removed).Select(c => c.Name), IsNew, IsInspecting, Edited,
            row => { Constraints.Remove(row); Edited(Constraints, "Count"); });

    private void RemoveColumn(DesignColumnViewModel row)
    {
        foreach (var constraint in Constraints) constraint.Forget(row);
        Columns.Remove(row);
        Edited(Columns, "Count");
    }

    /// <summary>Only among the new columns: the server keeps the order of those it has.</summary>
    private void MoveUp(DesignColumnViewModel row)
    {
        int index = Columns.IndexOf(row);
        if (index <= _baseline!.Columns.Length) return;
        Columns.Move(index, index - 1);
        Edited(Columns, "Order");
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddColumn()
    {
        Columns.Add(Row(null, null, new DraftColumn(null, "", _designer.ColumnTypes.Contains("text") ? "text" : _designer.ColumnTypes[0])));
        Edited(Columns, "Count");
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddConstraint(ConstraintKind kind)
    {
        var row = Row(null, new DraftConstraint(null, "", kind));
        if (kind != ConstraintKind.ForeignKey) row.AddPartCommand.Execute(null);
        Constraints.Add(row);
        Edited(Constraints, "Count");
        if (kind == ConstraintKind.ForeignKey && _keys.Count == 0)
            StatusText = "No table here has a primary key or unique constraint that a foreign key can refer to.";
    }

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Review()
    {
        if (CanReview) Plan(Draft());
    }

    /// <summary>Reviews dropping the whole table. The draft stays, for when the user goes back.</summary>
    [RelayCommand(CanExecute = nameof(CanDrop))]
    private void Drop()
    {
        if (CanDrop) Plan(_baseline!.ToDraft() with { Drop = true });
    }

    /// <summary>For the menu of the tree, where the design may still have to load.</summary>
    public async Task DropWhenLoadedAsync()
    {
        if (ReloadCommand.ExecutionTask is { } loading) await loading;
        Drop();
    }

    private void Plan(TableDraft draft)
    {
        ClearReview();
        try
        {
            var plan = _designer.Plan(_baseline!, draft);
            if (plan.Steps.IsEmpty)
            {
                StatusText = "These changes leave the table as it is.";
            }
            else
            {
                Show(plan);
                StatusText = IsNew ? "Review the SQL. Apply creates this table in a separate transaction."
                    : "Review the SQL. Apply runs it in a transaction of its own: all of it or nothing.";
            }
        }
        catch (InvalidOperationException ex) { StatusText = ex.Message; }
        NotifyCommandsChanged();
    }

    /// <summary>Also after Apply found the design out of date, so that the work in it is not lost.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private void Export() => OpenSql?.Invoke(Preview);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (!CanApply || _review is not { } plan) return;
        if (CheckOpenTabs?.Invoke() is { } blocker)
        {
            StatusText = blocker;
            return;
        }
        var approval = Approval;
        bool dropped = false;
        using var request = _cancel = new CancellationTokenSource();
        IsApplying = true;
        IsRunning = true;
        StatusText = "Applying changes…";
        try
        {
            await _designer.ApplyAsync(plan, approval, request.Token);
            _cancel = null;
            ClearReview();
            _needsReload = true;
            HasUnsavedChanges = false;
            dropped = plan.Draft.Drop;
            if (!dropped) SetName(plan.Draft.Schema ?? Schema, plan.Draft.Name);
            try
            {
                if (Applied != null) await Applied(plan);
                if (dropped)
                {
                    StatusText = "Table dropped.";
                    return;
                }
                await LoadAsync(CancellationToken.None);
                StatusText = "Changes applied.";
            }
            catch (Exception ex)
            {
                StatusText = dropped ? $"Table dropped, but refresh failed. {ex.Message}"
                    : $"Applied, but refresh failed. Reload the design. {ex.Message}";
            }
        }
        catch (SaveOutcomeUnknownException)
        {
            _needsReload = true;
            StatusText = "Connection lost during commit. Changes may have been applied. Check the database before reloading.";
            if (IsNew) SetName(Schema, plan.Draft.Name);
            else if (!plan.Draft.Drop) _otherName = (plan.Draft.Schema ?? Schema, plan.Draft.Name);
            try
            {
                if (Applied != null) await Applied(plan);
            }
            catch (Exception ex) { StatusText += $" Refresh failed. {ex.Message}"; }
        }
        catch (StructureConflictException ex)
        {
            _needsReload = true;
            StatusText = $"{ex.Message} Open the SQL in a query tab first to keep it.";
            Differences = await CompareAsync(plan.Baseline);
        }
        catch (StructureLockedException ex)
        {
            // Whoever held the table may have changed it, so the next try starts with a new review.
            ClearReview();
            StatusText = ex.Message;
        }
        catch (OperationCanceledException) { StatusText = "Cancelled. No changes applied."; }
        catch (Exception ex) { StatusText = ex.Message; }
        finally
        {
            _cancel = null;
            IsApplying = false;
            IsRunning = false;
            if (dropped) CloseCommand.Execute(null);
        }
    }

    private async Task<IReadOnlyList<string>> CompareAsync(TableStructure baseline)
    {
        try
        {
            return StructureComparison.Describe(baseline, await _designer.ReadAsync(baseline.Target.Schema, baseline.Name, CancellationToken.None));
        }
        catch (StructureConflictException) { return ["There is no table with this name any more."]; }
        catch (Exception ex) { return [$"What changed could not be read: {ex.Message}"]; }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => _cancel?.Cancel();

    public override async Task<bool> ConfirmCloseAsync() => !IsApplying &&
        (!HasUnsavedChanges || (Confirm != null && await Confirm($"Discard pending changes to {Title}?")));

    public override ValueTask DisposeAsync()
    {
        _cancel?.Cancel();
        return base.DisposeAsync();
    }
}
