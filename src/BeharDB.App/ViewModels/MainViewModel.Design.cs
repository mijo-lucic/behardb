using System.Linq;
using System.Threading.Tasks;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool SupportsDesign(ConnectionProfile profile) =>
        _manager.Providers.Get(profile.ProviderId) is ITableDesignProvider;

    public bool CanNewTable => SelectedNode is ObjectNodeViewModel { Node.Kind: DbObjectKind.Schema }
        && SessionOf(SelectedNode)?.Profile is { ReadOnly: false } profile && SupportsDesign(profile);

    public bool CanOpenDesign => SelectedNode is ObjectNodeViewModel { Node: { Kind: DbObjectKind.Table, Schema: not null } }
        && SessionOf(SelectedNode)?.Profile is { } profile && SupportsDesign(profile);

    [RelayCommand(CanExecute = nameof(CanNewTable))]
    private void NewTable()
    {
        if (CanNewTable && SelectedNode is ObjectNodeViewModel schema)
            ShowDesign(SessionOf(schema)!.Profile, schema.Node.Name, null);
    }

    [RelayCommand(CanExecute = nameof(CanOpenDesign))]
    private void OpenDesign()
    {
        if (CanOpenDesign && SelectedNode is ObjectNodeViewModel table)
            ShowDesign(SessionOf(table)!.Profile, table.Node.Schema!, table.Node.Name);
    }

    private static bool SameDatabase(ConnectionProfile a, ConnectionProfile b) =>
        a.Id == b.Id && a.Database == b.Database && a.Host == b.Host && a.Port == b.Port;

    private static bool Matches(TableDataTabViewModel rows, TableDesignTabViewModel design) =>
        SameDatabase(rows.Profile, design.Profile) && rows.Table.Schema == design.Schema
            && rows.Table.Name == (design.Table ?? design.TableName);

    private SessionNodeViewModel? CurrentSession(ConnectionProfile profile) =>
        Connections.OfType<ConnectionNodeViewModel>()
            .SelectMany(c => c.ShowsAllDatabases ? c.Databases.Cast<SessionNodeViewModel>() : [c])
            .FirstOrDefault(s => SameDatabase(s.Profile, profile));

    private void ShowDesign(ConnectionProfile profile, string schema, string? table)
    {
        if (table != null && Tabs.OfType<TableDesignTabViewModel>().FirstOrDefault(t =>
            t.Profile == profile && t.Schema == schema && t.Table == table) is { } open)
        {
            SelectedTab = open;
            FocusSelectedTab?.Invoke();
            return;
        }

        var design = new TableDesignTabViewModel(schema, table, profile, _manager);
        design.CheckOpenTabs = () => Tabs.OfType<TableDataTabViewModel>()
            .Any(t => Matches(t, design) && (t.IsRunning || t.HasUnsavedChanges))
            ? "Finish loading and save or discard pending row edits before applying the design." : null;
        design.Applied = () => RefreshDesignAsync(design);
        design.OpenSql = sql =>
        {
            string title = $"Design SQL {++_tabCounter}";
            var session = CurrentSession(profile);
            var query = session?.Profile == profile
                ? new QueryTabViewModel(title, session, _manager)
                : new QueryTabViewModel(title, profile, _manager);
            query.SqlText = sql;
            AddTab(query);
        };
        AddTab(design);
        design.ReloadCommand.Execute(null);
    }

    private async Task RefreshDesignAsync(TableDesignTabViewModel design)
    {
        foreach (var rows in Tabs.OfType<TableDataTabViewModel>().Where(t => Matches(t, design)).ToList())
            rows.StructureChanged();
        foreach (var query in Tabs.OfType<QueryTabViewModel>().Where(t => SameDatabase(t.Profile, design.Profile)).ToList())
            query.InvalidateCompletion();

        var session = CurrentSession(design.Profile);
        var schema = session?.Children.OfType<ObjectNodeViewModel>().FirstOrDefault(n => n.Node.Name == design.Schema);
        if (schema == null) return;
        var selected = SelectedNode;
        bool inSchema = selected is ObjectNodeViewModel && schema.Children.Contains(selected);
        await schema.RefreshAsync();
        if (inSchema && (SelectedNode is null || SelectedNode == selected))
            SelectedNode = schema.Children.FirstOrDefault(n => n.Title == selected!.Title) ?? schema;
    }
}
