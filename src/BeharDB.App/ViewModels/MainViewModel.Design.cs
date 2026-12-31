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

    public bool CanDropTable => CanOpenDesign && SessionOf(SelectedNode)?.Profile is { ReadOnly: false };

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

    /// <summary>Shows what dropping the selected table does. It is dropped from there, once confirmed.</summary>
    [RelayCommand(CanExecute = nameof(CanDropTable))]
    private Task DropTableAsync() => CanDropTable && SelectedNode is ObjectNodeViewModel table
        ? ShowDesign(SessionOf(table)!.Profile, table.Node.Schema!, table.Node.Name).DropWhenLoadedAsync() : Task.CompletedTask;

    private static bool SameDatabase(ConnectionProfile a, ConnectionProfile b) =>
        a.Id == b.Id && a.Database == b.Database && a.Host == b.Host && a.Port == b.Port;

    private static bool Matches(TableDataTabViewModel rows, TableDesignTabViewModel design) =>
        SameDatabase(rows.Profile, design.Profile) && rows.Table.Schema == design.Schema
            && rows.Table.Name == (design.Table ?? design.TableName);

    private SessionNodeViewModel? CurrentSession(ConnectionProfile profile) =>
        Connections.OfType<ConnectionNodeViewModel>()
            .SelectMany(c => c.ShowsAllDatabases ? c.Databases.Cast<SessionNodeViewModel>() : [c])
            .FirstOrDefault(s => SameDatabase(s.Profile, profile));

    private TableDesignTabViewModel ShowDesign(ConnectionProfile profile, string schema, string? table)
    {
        if (table != null && Tabs.OfType<TableDesignTabViewModel>().FirstOrDefault(t =>
            t.Profile == profile && t.Schema == schema && t.Table == table) is { } open)
        {
            SelectedTab = open;
            FocusSelectedTab?.Invoke();
            return open;
        }

        var design = new TableDesignTabViewModel(schema, table, profile, _manager);
        design.CheckOpenTabs = () => Tabs.OfType<TableDataTabViewModel>()
            .Any(t => Matches(t, design) && (t.IsRunning || t.HasUnsavedChanges))
            ? "Finish loading and save or discard pending row edits before applying the design." : null;
        design.Applied = plan => RefreshDesignAsync(design, plan);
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
        return design;
    }

    private async Task RefreshDesignAsync(TableDesignTabViewModel design, TableChangePlan plan)
    {
        string oldSchema = plan.Baseline.Target.Schema, oldName = plan.Baseline.Name ?? plan.Draft.Name;
        string newSchema = plan.Draft.Schema ?? oldSchema;
        bool renamed = !plan.Draft.Drop && (newSchema, plan.Draft.Name) != (oldSchema, oldName);
        foreach (var rows in Tabs.OfType<TableDataTabViewModel>().Where(t => SameDatabase(t.Profile, design.Profile)).ToList())
        {
            if (rows.Table.Schema == oldSchema && rows.Table.Name == oldName)
            {
                if (plan.Draft.Drop) rows.StructureChanged("This table was dropped.");
                else if (renamed) rows.StructureChanged($"This table is now {newSchema}.{plan.Draft.Name}. Open it from the object browser.");
                else rows.StructureChanged();
            }
            else if (rows.RefersTo(oldSchema, oldName))
            {
                rows.StructureChanged(); // its links lead to names that may be gone
            }
        }
        foreach (var query in Tabs.OfType<QueryTabViewModel>().Where(t => SameDatabase(t.Profile, design.Profile)).ToList())
            query.InvalidateCompletion();

        var selected = SelectedNode;
        foreach (string name in new[] { oldSchema, newSchema }.Distinct())
        {
            var schema = CurrentSession(design.Profile)?.Children.OfType<ObjectNodeViewModel>().FirstOrDefault(n => n.Node.Name == name);
            if (schema == null) continue;
            bool inSchema = selected is ObjectNodeViewModel && schema.Children.Contains(selected);
            await schema.RefreshAsync();
            if (!inSchema || (SelectedNode is not null && SelectedNode != selected)) continue;
            string title = renamed && selected!.Title == oldName ? plan.Draft.Name : selected!.Title;
            SelectedNode = schema.Children.FirstOrDefault(n => n.Title == title) ?? schema;
        }
    }
}
