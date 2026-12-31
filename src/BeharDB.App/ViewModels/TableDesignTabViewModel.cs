using System;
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

    public TableDesignTabViewModel(string schema, string? table, ConnectionProfile profile, ConnectionManager manager)
        : base(table == null ? "New table" : $"Design · {table}", profile, manager)
    {
        Schema = schema;
        Table = table;
        _designer = new TableDesigner(manager, profile);
    }

    public string Schema { get; }
    public string? Table { get; private set; }
    public bool IsNew => Table is null;
    public bool IsApplying { get; private set; }
    public ObservableCollection<DesignColumnViewModel> Columns { get; } = [];
    internal Func<string?>? CheckOpenTabs { get; set; }
    internal Func<Task>? Applied { get; set; }
    internal Action<string>? OpenSql { get; set; }

    [ObservableProperty]
    public partial string TableName { get; set; } = "";

    [ObservableProperty]
    public partial string Target { get; set; } = "";

    [ObservableProperty]
    public partial string Catalog { get; set; } = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsReviewing))]
    public partial string Preview { get; private set; } = "";

    public bool IsReviewing => Preview.Length > 0;
    public bool CanInspect => _baseline != null && !IsRunning && !_needsReload;
    public bool TableNameReadOnly => !IsNew || !CanEdit;
    public bool CanEdit => _baseline is { InspectionReason: null } && !Profile.ReadOnly && !_needsReload && !IsRunning;
    private bool CanReview => CanEdit && HasUnsavedChanges;
    private bool CanApply => CanReview && _review != null;
    private bool CanReload => !IsRunning;
    public override ICommand PrimaryCommand => ReviewCommand;
    public override ICommand StopCommand => CancelCommand;

    protected override void NotifyCommandsChanged()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanInspect));
        OnPropertyChanged(nameof(TableNameReadOnly));
        ReloadCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        ReviewCommand.NotifyCanExecuteChanged();
        AddColumnCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private TableDraft Draft() => new(TableName, [.. Columns.Select(c => c.ToDraft())]);

    partial void OnTableNameChanged(string value) => Edited();

    private void Edited()
    {
        if (_baseline is null || IsRunning) return;
        ClearReview();
        HasUnsavedChanges = TableName != (_baseline.Name ?? "")
            || !_baseline.ToDraft().Columns.SequenceEqual(Columns.Select(c => c.ToDraft()));
        StatusText = HasUnsavedChanges ? "Changes are local. Review SQL before applying." : "No pending changes.";
        NotifyCommandsChanged();
    }

    private void ClearReview()
    {
        _review = null;
        Preview = "";
    }

    [RelayCommand(CanExecute = nameof(CanReload))]
    private void Back()
    {
        ClearReview();
        if (!_needsReload) StatusText = "Changes are local. Review SQL before applying.";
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

    private async Task LoadAsync(CancellationToken ct)
    {
        var baseline = await _designer.ReadAsync(Schema, Table, ct);
        ct.ThrowIfCancellationRequested();
        _baseline = baseline;
        _needsReload = false;
        ClearReview();
        TableName = Table ?? "";
        Columns.Clear();
        foreach (var column in baseline.Columns) Columns.Add(Row(column));
        HasUnsavedChanges = false;
        Target = $"{Profile.Name}  /  {baseline.Target.Database}  /  {Schema}     ·     {baseline.Target.Role}"
            + (baseline.Owner != null ? $"     ·     Owner {baseline.Owner}" : "");
        Catalog = "Constraints\n" + (baseline.Constraints.IsEmpty ? "None" :
            string.Join("\n", baseline.Constraints.Select(c => $"{c.Name}    {c.Definition}")))
            + "\n\nKnown dependencies\n" + (baseline.Dependencies.IsEmpty ? "None found" :
            string.Join("\n", baseline.Dependencies));
        StatusText = Profile.ReadOnly ? "Read-only connection." : baseline.InspectionReason
            ?? (IsNew ? "Name the table and add columns. Primary key order follows column order."
                : "Rename existing columns or add new ones. Other properties are shown for inspection.");
    }

    private DesignColumnViewModel Row(StructureColumn? column) =>
        new(column, _designer.ColumnTypes, IsNew, Profile.ReadOnly || _baseline?.InspectionReason != null,
            Edited, row => { Columns.Remove(row); Edited(); });

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddColumn()
    {
        Columns.Add(Row(null));
        Edited();
    }

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Review()
    {
        if (!CanReview) return;
        ClearReview();
        try
        {
            _review = _designer.Plan(_baseline!, Draft());
            Preview = _review.Sql;
            StatusText = IsNew ? "Review the SQL. Apply creates this table in a separate transaction."
                : "Apply takes an exclusive table lock. A rename can break queries that use the old name.";
        }
        catch (InvalidOperationException ex) { StatusText = ex.Message; }
        NotifyCommandsChanged();
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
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
        using var request = _cancel = new CancellationTokenSource();
        IsApplying = true;
        IsRunning = true;
        StatusText = "Applying changes…";
        try
        {
            await _designer.ApplyAsync(plan, request.Token);
            _cancel = null;
            ClearReview();
            _needsReload = true;
            HasUnsavedChanges = false;
            Table = plan.Draft.Name;
            Title = $"Design · {Table}";
            OnPropertyChanged(nameof(IsNew));
            try
            {
                if (Applied != null) await Applied();
                await LoadAsync(CancellationToken.None);
                StatusText = "Changes applied.";
            }
            catch (Exception ex) { StatusText = $"Applied, but refresh failed. Reload the design. {ex.Message}"; }
        }
        catch (SaveOutcomeUnknownException)
        {
            _needsReload = true;
            StatusText = "Connection lost during commit. Changes may have been applied. Check the database before reloading.";
            if (IsNew)
            {
                Table = plan.Draft.Name;
                OnPropertyChanged(nameof(IsNew));
            }
            try
            {
                if (Applied != null) await Applied();
            }
            catch (Exception ex) { StatusText += $" Refresh failed. {ex.Message}"; }
        }
        catch (StructureConflictException ex)
        {
            _needsReload = true;
            StatusText = ex.Message;
        }
        catch (OperationCanceledException) { StatusText = "Cancelled. No changes applied."; }
        catch (Exception ex) { StatusText = ex.Message; }
        finally
        {
            _cancel = null;
            IsApplying = false;
            IsRunning = false;
        }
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
