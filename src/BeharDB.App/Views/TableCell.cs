using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

/// <summary>
/// Shows one cell of a table. Its style classes tell the state of the cell: "null", "edited", "added",
/// "deleted" and "failed", and "link" in a foreign key column. They are drawn in Themes/TableCell.axaml.
/// </summary>
public sealed class TableCell : Panel
{
    private readonly int _column;
    private readonly Control _content;
    private readonly CellAction? _action;
    private readonly Button? _actionButton;
    private readonly CellLink? _link;
    private readonly Button? _linkButton;
    private ResultRow? _row;

    /// <param name="link">For a foreign key column: adds a button that goes to the row the value refers to.</param>
    public TableCell(int column, CellLink? link = null, CheckBox? checkBox = null, CellAction? action = null)
    {
        _column = column;
        Children.Add(new Border());
        _content = checkBox is null ? new TextBlock { VerticalAlignment = VerticalAlignment.Center } : checkBox;
        Children.Add(_content);
        if (action is not null)
        {
            _action = action;
            _actionButton = AddButton(action.Style, action.Tip, action.Open);
            Classes.Add("action");
        }
        if (link is not null)
        {
            _link = link;
            _linkButton = AddButton("link", link.Tip, link.Follow);
        }
    }

    internal bool OpenAction()
    {
        if (_row is null || _action is null || _actionButton is not { IsEffectivelyVisible: true })
        {
            return false;
        }
        _action.Open(_row, _actionButton);
        return true;
    }

    private Button AddButton(string name, ActionTip tip, Action<ResultRow, Control> click)
    {
        var button = new Button
        {
            Classes = { "action", "icon", "small", name },
            Content = new Avalonia.Controls.Shapes.Path { Classes = { "icon" } },
            HorizontalAlignment = HorizontalAlignment.Right,
            Focusable = false, // the grid keeps the focus and the keys
        };
        AutomationProperties.SetName(button, tip.Title);
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) =>
        {
            if (_row is { } row)
            {
                click(row, button);
            }
        };
        Classes.Add(name);
        Children.Add(button);
        return button;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(DataContext as ResultRow);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as ResultRow);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Follow(null); // the row outlives the cell and must not keep it alive
    }

    private void Follow(ResultRow? row)
    {
        if (_row is not null)
        {
            _row.PropertyChanged -= OnRowChanged;
        }
        _row = row;
        if (row is not null)
        {
            row.PropertyChanged += OnRowChanged;
            Update(row);
        }
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Update((ResultRow)sender!);

    private void Update(ResultRow row)
    {
        object? value = row[_column];
        if (_content is CheckBox box)
        {
            // Loaded values are booleans, but pending edits are stored as text.
            box.IsChecked = BooleanValue(value);
            box.Content = box.IsChecked is null ? CellFormatter.Format(value) : null;
        }
        else if (_content is TextBlock text)
        {
            text.Text = CellFormatter.Format(value);
            text.TextDecorations = row.IsDeleted ? TextDecorations.Strikethrough : null;
        }
        Classes.Set("null", value is null or DefaultValue);
        Classes.Set("edited", row.EditOf(_column) is not null);
        Classes.Set("added", row.IsNew);
        Classes.Set("deleted", row.IsDeleted);
        Classes.Set("failed", row.HasFailed);
        if (_linkButton is not null)
        {
            _linkButton.IsVisible = _link!.LeadsToRow(row);
        }
    }

    internal static bool? BooleanValue(object? value) => value switch
    {
        bool b => b,
        string text when bool.TryParse(text, out bool b) => b,
        _ => null,
    };
}

/// <summary>What the cells of a foreign key column need to offer the way to the row they refer to.</summary>
/// <param name="LeadsToRow">False for a value that refers to no row, such as NULL.</param>
/// <param name="Follow">Goes to the row. The control is where a menu can open.</param>
public sealed record CellLink(ActionTip Tip, Func<ResultRow, bool> LeadsToRow, Action<ResultRow, Control> Follow);

public sealed record CellAction(string Style, ActionTip Tip, Action<ResultRow, Control> Open);
