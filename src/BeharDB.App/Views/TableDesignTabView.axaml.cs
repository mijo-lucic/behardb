using Avalonia.Controls;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class TableDesignTabView : UserControl, ITabView
{
    public TableDesignTabView() => InitializeComponent();

    public void FocusContent()
    {
        if (DataContext is TableDesignTabViewModel { IsNew: true }) NameInput.Focus();
        else Reload.Focus();
    }
}
