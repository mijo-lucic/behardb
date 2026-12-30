using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using BeharDB.App.ViewModels;
using BeharDB.Providers.Abstractions;

namespace BeharDB.App.Views;

public partial class ResultSetView : UserControl
{
    private const int MaxColumnWidth = 400;

    private ResultSetViewModel? _result;
    private CellEditor? _editor;

    public ResultSetView()
    {
        InitializeComponent();
        Grid.Sorting += OnSorting;
        Grid.BeginningEdit += OnBeginningEdit;
        Grid.PreparingCellForEdit += OnPreparingCellForEdit;
        Grid.CellEditEnding += OnCellEditEnding;
        Grid.SelectionChanged += (_, _) => ReportSelection();
        Grid.CurrentCellChanged += (_, _) => ReportSelection();
    }

    /// <summary>True while a cell editor is open: keys such as Delete then belong to its text.</summary>
    public bool IsEditingCell => _editor is not null;

    public void FocusGrid() => Grid.Focus();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        FinishCellEdit(); // of the result shown until now

        // Columns are only known when a result arrives, so they are built here, not in XAML.
        Grid.Columns.Clear();
        if (_result is not null)
        {
            _result.PropertyChanged -= OnResultPropertyChanged;
            _result.FinishCellEdit = null;
            _result.ShowRow = null;
        }
        _result = DataContext as ResultSetViewModel;
        if (_result is not { } result)
        {
            return;
        }
        result.PropertyChanged += OnResultPropertyChanged;
        result.FinishCellEdit = FinishCellEdit;
        result.ShowRow = ShowRow;
        Grid.CanUserSortColumns = result.SortCommand is not null;
        Grid.IsReadOnly = !result.IsEditable;

        for (int i = 0; i < result.Columns.Count; i++)
        {
            var column = result.Columns[i];
            var binding = new Binding($"[{i}]") { Converter = CellConverter.Instance };
            int index = i;
            // A text column cannot edit a value it reaches through an index, so editing needs a template.
            DataGridColumn gridColumn = result.Edits is null
                ? new DataGridTextColumn { Binding = binding }
                : new DataGridTemplateColumn
                {
                    CellTemplate = new FuncDataTemplate<ResultRow>((_, _) => new TableCell(index)),
                    CellEditingTemplate = new FuncDataTemplate<ResultRow>((_, _) => CreateTextBox()),
                    ClipboardContentBinding = binding,
                };
            gridColumn.Header = column.Name;
            gridColumn.MaxWidth = MaxColumnWidth;
            gridColumn.CanUserSort = result.SortCommand is not null;
            if (IsNumber(column))
            {
                gridColumn.CellStyleClasses.Add("number");
            }
            Grid.Columns.Add(gridColumn);
        }
        ShowSortArrow();
        ReportSelection();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FinishCellEdit(); // another tab was selected
        base.OnDetachedFromVisualTree(e);
    }

    // ---- editing ----

    /// <summary>An open cell editor. It remembers its row, because the grid may move on before it closes.</summary>
    private sealed record CellEditor(TableEdits Edits, ResultRow Row, int Column, TextBox TextBox)
    {
        /// <summary>
        /// True once something was typed. Without it, nothing is written: opening and closing an editor
        /// must not turn a NULL into an empty text.
        /// </summary>
        public bool IsTouched { get; set; }
    }

    private TextBox CreateTextBox() => new()
    {
        Theme = Grid.TryFindResource("DataGridCellTextBoxTheme", out var theme) ? theme as ControlTheme : null,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (_result?.Edits is not { } edits || e.Row.DataContext is not ResultRow row)
        {
            e.Cancel = true;
        }
        else if (edits.WhyReadOnly(row, Grid.Columns.IndexOf(e.Column)) is { } reason)
        {
            e.Cancel = true;
            _result.EditRefused?.Invoke(reason);
        }
    }

    private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (_result?.Edits is not { } edits || e.Row.DataContext is not ResultRow row || e.EditingElement is not TextBox textBox)
        {
            return;
        }

        int column = Grid.Columns.IndexOf(e.Column);
        var editor = new CellEditor(edits, row, column, textBox);
        textBox.Text = edits.GetEditText(row, column);
        textBox.PlaceholderText = row[column] is null or DefaultValue ? CellFormatter.Format(row[column]) : null;
        textBox.SelectAll();
        textBox.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty)
            {
                editor.IsTouched = true;
                edits.HasOpenEdit = true;
            }
        };
        _editor = editor;
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) =>
        CloseEditor(keepText: e.EditAction == DataGridEditAction.Commit);

    private void FinishCellEdit()
    {
        CloseEditor(keepText: true);
        Grid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
    }

    private void CloseEditor(bool keepText)
    {
        if (_editor is not { } editor)
        {
            return;
        }
        _editor = null;
        if (keepText && editor.IsTouched)
        {
            editor.Edits.SetText(editor.Row, editor.Column, editor.TextBox.Text ?? "");
        }
        editor.Edits.HasOpenEdit = false;
    }

    private void ShowRow(ResultRow row, int? column)
    {
        Grid.SelectedItem = row;
        var gridColumn = column is { } index ? Grid.Columns[index] : null;
        Grid.ScrollIntoView(row, gridColumn);
        if (gridColumn is not null)
        {
            Grid.CurrentColumn = gridColumn;
            Grid.Focus();
            // The row gets its cells in the next layout pass.
            Dispatcher.UIThread.Post(() => Grid.BeginEdit(), DispatcherPriority.Background);
        }
    }

    private void ReportSelection()
    {
        if (_result is { Edits: not null } result)
        {
            result.SelectedRows = Grid.SelectedItems.OfType<ResultRow>().ToList();
            result.CurrentCell = Grid.SelectedItem is ResultRow row && Grid.CurrentColumn is { } column
                ? (row, Grid.Columns.IndexOf(column))
                : null;
        }
    }

    /// <summary>The grid holds one page only, so it must not sort by itself: the server sorts the whole table.</summary>
    private void OnSorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        if (_result?.SortCommand is { } command && command.CanExecute(e.Column.Header))
        {
            command.Execute(e.Column.Header);
        }
    }

    private void OnResultPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResultSetViewModel.Sort))
        {
            ShowSortArrow();
        }
        else if (e.PropertyName == nameof(ResultSetViewModel.IsEditable))
        {
            Grid.IsReadOnly = !_result!.IsEditable;
        }
    }

    private void ShowSortArrow()
    {
        for (int i = 0; i < Grid.Columns.Count; i++)
        {
            string? arrow = _result?.Sort is { } sort && sort.Name == (string?)Grid.Columns[i].Header
                ? (sort.Descending ? "▼" : "▲")
                : null;
            Grid.Columns[i].HeaderTemplate = HeaderTemplate(arrow, isNumber: _result is not null && IsNumber(_result.Columns[i]));
        }
    }

    // The arrow is in the template and not in the header text, which is copied to the clipboard with the cells.
    private static FuncDataTemplate<string> HeaderTemplate(string? arrow, bool isNumber) => new((name, _) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = isNumber ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        Spacing = 6,
        Children =
        {
            new TextBlock { Text = name },
            new TextBlock { Text = arrow, FontSize = 9, VerticalAlignment = VerticalAlignment.Center, IsVisible = arrow is not null },
        },
    });

    /// <summary>Numbers are set to the right, so that their digits line up.</summary>
    private static bool IsNumber(ColumnInfo column) =>
        column.ClrType == typeof(BigInteger)
        || Type.GetTypeCode(column.ClrType) is >= TypeCode.SByte and <= TypeCode.Decimal;

    private sealed class CellConverter : IValueConverter
    {
        public static readonly CellConverter Instance = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            CellFormatter.Format(value);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
