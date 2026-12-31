using System.Linq;
using BeharDB.Providers.Abstractions;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>True when the selected node is a schema of a database that can draw its tables.</summary>
    public bool CanOpenErDiagram => SelectedNode is ObjectNodeViewModel { Node.Kind: DbObjectKind.Schema }
        && SessionOf(SelectedNode)?.Profile is { } profile
        && _manager.Providers.Get(profile.ProviderId)?.Capabilities.HasFlag(ProviderCapabilities.Diagrams) == true;

    /// <summary>Shows the tables of the selected schema and their foreign keys. A schema already drawn gets its tab selected.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenErDiagram))]
    private void OpenErDiagram()
    {
        if (!CanOpenErDiagram || SelectedNode is not ObjectNodeViewModel schema)
        {
            return;
        }
        var profile = SessionOf(schema)!.Profile;
        if (Tabs.OfType<ErDiagramTabViewModel>().FirstOrDefault(t => Equals(t.Profile, profile) && t.Schema == schema.Node.Name) is { } open)
        {
            SelectedTab = open;
            FocusSelectedTab?.Invoke();
            return;
        }

        var diagram = new ErDiagramTabViewModel(schema.Node.Name, profile, _manager);
        diagram.OpenTable = table => ShowTable(
            t => Equals(t.Profile, profile) && t.Table == table && !t.ShowsLink,
            () => new TableDataTabViewModel(table, profile, _manager));
        AddTab(diagram);
        diagram.ReloadCommand.Execute(null);
    }
}
