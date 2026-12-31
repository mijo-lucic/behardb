using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace BeharDB.App.Views;

public sealed record ShortcutInfo(string Action, string Keys);

public partial class HelpDialog : Window
{
    /// <summary>The list as this system writes the keys: with Cmd on a Mac.</summary>
    public static IReadOnlyList<ShortcutInfo> Shortcuts =>
        All.Select(s => s with { Keys = Views.Shortcuts.ForDisplay(s.Keys) }).ToList();

    /// <summary>Keep in step with the HotKey and KeyBinding entries in the views.</summary>
    private static readonly IReadOnlyList<ShortcutInfo> All =
    [
        new("New connection", "Ctrl+Shift+N"),
        new("Edit connection", "F4"),
        new("Delete connection", "Delete (in the tree)"),
        new("Move a connection up or down", "Alt+Up or Alt+Down (in the tree)"),
        new("Disconnect", "Ctrl+Shift+D"),
        new("Refresh", "Ctrl+R, or F5 in the tree"),
        new("New query", "Ctrl+T or Ctrl+N"),
        new("Open SQL file", "Ctrl+O"),
        new("Save SQL file", "Ctrl+S (in a query)"),
        new("View table data", "Enter or double-click (in the tree)"),
        new("Review table design SQL", "Ctrl+S or F5 (in table design)"),
        new("Reload table data", "F5"),
        new("Sort table data", "Click a column header"),
        new("Filter table data", "Enter (in the filter box)"),
        new("Run the SQL of table data", "F5 or Ctrl+Enter, or stop typing"),
        new("Go to the row of a foreign key", "Ctrl+G, or click the arrow in the cell"),
        new("Edit a cell", "F2 or double-click (in edit mode)"),
        new("Choose a date or timestamp", "Alt+Down (in edit mode)"),
        new("View or edit JSON", "Alt+Down (in a JSON cell)"),
        new("Apply JSON changes to a cell", "Ctrl+S (in the JSON editor)"),
        new("Set a cell to NULL", "Ctrl+0 (in edit mode)"),
        new("Add a row", "Insert (in edit mode)"),
        new("Delete the selected rows", "Delete (in edit mode)"),
        new("Save changed rows", "Ctrl+S (in edit mode)"),
        new("Run query or selection", "F5 or Ctrl+Enter"),
        new("Show SQL suggestions", "Ctrl+Space in a query"),
        new("Accept or dismiss suggestion", "Tab or Enter to accept, Esc to dismiss"),
        new("Cancel query or loading", "Esc"),
        new("Close tab", "Ctrl+W"),
        new("Test connection", "Ctrl+T (in the connection dialog)"),
        new("Keyboard shortcuts", "F1"),
    ];

    public HelpDialog()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
