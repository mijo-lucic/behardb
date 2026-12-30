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

        // Columns are only known when a result arrives, so they are built here, not in XAML. The old rows go first:
        // they may have fewer values than the new columns, whose cells would then read past their end.
        Grid.ItemsSource = null;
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

        bool hasLinks = result.Links?.Targets.Any(t => t is not null) == true;
        for (int i = 0; i < result.Columns.Count; i++)
        {
            var column = result.Columns[i];
            var binding = new Binding($"[{i}]") { Converter = CellConverter.Instance };
            int index = i;
            var link = CreateLink(result, i);
            // A text column cannot edit a value it reaches through an index, so editing needs a template. A link does too,
            // and then the other columns follow, so that all cells look the same.
            DataGridColumn gridColumn = result.Edits is null && !hasLinks
                ? new DataGridTextColumn { Binding = binding }
                : new DataGridTemplateColumn
                {
                    CellTemplate = new FuncDataTemplate<ResultRow>((_, _) => new TableCell(index, link)),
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
        Grid.ItemsSource = result.Rows;
        ReportSelection();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FinishCellEdit(); // another tab was selected
        base.OnDetachedFromVisualTree(e);
    }

    // ---- foreign keys ----

    private CellLink? CreateLink(ResultSetViewModel result, int column) => result.Links?.Targets[column] is not { } target
        ? null
        : new CellLink(
            new ActionTip { Title = $"Go to {target}", Keys = "Ctrl+G", Details = "Opens the row that this value refers to, in a tab of its own." },
            row => result.Links?.Find(row, column).Count > 0, // not a copy of the links: a refresh replaces them
            (row, cell) => FollowLink(row, column, cell));

    /// <summary>Goes to the row that the current cell refers to. Returns false when it refers to none.</summary>
    public bool FollowCurrentLink() =>
        Grid.SelectedItem is ResultRow row && Grid.CurrentColumn is { } column && FollowLink(row, Grid.Columns.IndexOf(column), Grid);

    private bool FollowLink(ResultRow row, int column, Control placement)
    {
        if (_result is not { } result)
        {
            return false;
        }
        FinishCellEdit(); // the text of an open editor may be the key
        var links = result.Links?.Find(row, column) ?? [];
        if (links.Count == 0)
        {
            return false;
        }

        if (links.Count == 1)
        {
            result.FollowLink?.Invoke(links[0]);
            return true;
        }

        var menu = new MenuFlyout();
        foreach (var link in links)
        {
            // Not the text itself as header: a menu takes the underscore of a name for an access key.
            var item = new MenuItem { Header = new TextBlock { Text = link.ToString() } };
            item.Click += (_, _) => result.FollowLink?.Invoke(link);
            menu.Items.Add(item);
        }
        menu.ShowAt(placement, showAtPointer: placement is not DataGrid);
        return true;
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
            Grid.Columns[i].HeaderTemplate = HeaderTemplate(
                arrow, isNumber: _result is not null && IsNumber(_result.Columns[i]), hasLink: _result?.Links?.Targets[i] is not null);
        }
    }

    // The arrow is in the template and not in the header text, which is copied to the clipboard with the cells.
    private static FuncDataTemplate<string> HeaderTemplate(string? arrow, bool isNumber, bool hasLink) => new((name, _) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = isNumber ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        Spacing = 6,
        Margin = new Thickness(0, 0, isNumber && hasLink ? 16 : 0, 0), // ends where the numbers end, before their links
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
