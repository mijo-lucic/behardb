using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using BeharDB.Core;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// The tables of one schema and the foreign keys between them, as boxes and lines. It reads the schema
/// once and then lets go of its connection, so an open diagram holds nothing on the server.
/// </summary>
public sealed partial class ErDiagramTabViewModel : TabViewModel
{
    private CancellationTokenSource? _loading;

    public ErDiagramTabViewModel(string schema, ConnectionProfile profile, ConnectionManager manager)
        : base($"ER {schema}", profile, manager)
    {
        Schema = schema;
    }

    public string Schema { get; }

    public override string? TitleTip => $"ER diagram of the schema {Schema}";

    /// <summary>What was read last; null until the first read ends.</summary>
    [ObservableProperty]
    public partial SchemaDiagram? Diagram { get; private set; }

    /// <summary>Set by the main view model: shows the rows of a table of the diagram.</summary>
    public Action<DbObjectNode>? OpenTable { get; set; }

    public override ICommand PrimaryCommand => ReloadCommand;

    public override ICommand StopCommand => CancelCommand;

    protected override void NotifyCommandsChanged()
    {
        ReloadCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private bool CanReload => !IsRunning;

    /// <summary>Reads the schema again, for tables and keys added since.</summary>
    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task ReloadAsync()
    {
        using var loading = new CancellationTokenSource();
        _loading = loading;
        IsRunning = true;
        StatusText = $"Reading the schema {Schema}…";
        try
        {
            var session = await GetSessionAsync(loading.Token);
            if (session.Metadata is not IDiagramMetadata metadata)
            {
                StatusText = "This database cannot draw ER diagrams.";
                return;
            }
            var diagram = await metadata.GetSchemaDiagramAsync(Schema, loading.Token);
            Diagram = diagram;
            StatusText = Describe(diagram);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped.";
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            _loading = null;
            IsRunning = false;
            // The diagram needs nothing more from the server until it is read again.
            await DropSessionAsync();
        }
    }

    private bool CanCancel => IsRunning;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _loading?.Cancel();

    /// <summary>Shows the rows of a table that the diagram drew, as the tree does.</summary>
    public void Open(string table) => OpenTable?.Invoke(new DbObjectNode(DbObjectKind.Table, table, Schema));

    private static string Describe(SchemaDiagram diagram)
    {
        if (diagram.Tables.Count == 0)
        {
            return $"The schema {diagram.Schema} has no tables.";
        }
        string tables = diagram.Tables.Count == 1 ? "1 table" : $"{diagram.Tables.Count} tables";
        string keys = diagram.References.Count == 1 ? "1 foreign key" : $"{diagram.References.Count} foreign keys";
        return $"{tables}, {keys}.";
    }

    public override async ValueTask DisposeAsync()
    {
        _loading?.Cancel();
        await base.DisposeAsync();
    }
}
