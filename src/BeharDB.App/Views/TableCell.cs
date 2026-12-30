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
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly CellLink? _link;
    private readonly Button? _linkButton;
    private ResultRow? _row;

    /// <param name="link">For a foreign key column: adds a button that goes to the row the value refers to.</param>
    public TableCell(int column, CellLink? link = null)
    {
        _column = column;
        Children.Add(new Border());
        Children.Add(_text);
        if (link is not null)
        {
            _link = link;
            _linkButton = new Button
            {
                Classes = { "action", "icon", "small", "link" },
                Content = new Avalonia.Controls.Shapes.Path { Classes = { "icon" } },
                HorizontalAlignment = HorizontalAlignment.Right,
                Focusable = false, // the grid keeps the focus, and with it the keys; Ctrl+G does the same
            };
            AutomationProperties.SetName(_linkButton, link.Tip.Title);
            ToolTip.SetTip(_linkButton, link.Tip);
            _linkButton.Click += (_, _) =>
            {
                if (_row is { } row)
                {
                    link.Follow(row, _linkButton);
                }
            };
            Classes.Add("link");
            Children.Add(_linkButton);
        }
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
        _text.Text = CellFormatter.Format(value);
        _text.TextDecorations = row.IsDeleted ? TextDecorations.Strikethrough : null;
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
}

/// <summary>What the cells of a foreign key column need to offer the way to the row they refer to.</summary>
/// <param name="LeadsToRow">False for a value that refers to no row, such as NULL.</param>
/// <param name="Follow">Goes to the row. The control is where a menu can open.</param>
public sealed record CellLink(ActionTip Tip, Func<ResultRow, bool> LeadsToRow, Action<ResultRow, Control> Follow);
