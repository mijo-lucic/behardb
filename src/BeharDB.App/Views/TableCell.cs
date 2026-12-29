using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

/// <summary>
/// Shows one cell of an editable table. Its style classes tell the state of the cell: "null", "edited",
/// "added", "deleted" and "failed". They are drawn in Themes/TableCell.axaml.
/// </summary>
public sealed class TableCell : Panel
{
    private readonly int _column;
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private ResultRow? _row;

    public TableCell(int column)
    {
        _column = column;
        Children.Add(new Border());
        Children.Add(_text);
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
    }
}
