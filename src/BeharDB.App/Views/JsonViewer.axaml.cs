using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using AvaloniaEdit.Folding;
using BeharDB.App.ViewModels;

namespace BeharDB.App.Views;

public partial class JsonViewer : Window
{
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        MaxDepth = 256,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private string _baseline = "";

    public JsonViewer() => InitializeComponent();

    public JsonViewer(string name, string? json, bool editable = false) : this()
    {
        ColumnName.Text = name;
        if (editable)
        {
            Title = "Edit JSON";
            Editor.IsReadOnly = false;
            Cancel.Content = "Cancel";
            Apply.IsVisible = true;
            ToolTip.SetTip(Apply, Shortcuts.ForDisplay("Apply to the table (Ctrl+S)"));
            AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        }
        var highlighting = EditorHighlighting.Install(Editor, "json");
        var folds = FoldingManager.Install(Editor.TextArea);
        Closed += (_, _) =>
        {
            FoldingManager.Uninstall(folds);
            highlighting.Dispose();
        };
        Opened += (_, _) => Editor.TextArea.Focus();

        Find.Click += (_, _) =>
        {
            Editor.SearchPanel.Open();
            Editor.SearchPanel.Reactivate();
        };
        Copy.Click += OnCopyClick;

        string? formatted = null;
        if (json is not null)
        {
            try
            {
                // Use the document directly so repeated keys and large numbers survive formatting.
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = Indented.MaxDepth });
                formatted = JsonSerializer.Serialize(document.RootElement, Indented);
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
            {
                // Keep the exact text available for copying or repair.
                Status.Text = error is JsonException { LineNumber: { } line, BytePositionInLine: { } position }
                    ? $"Cannot format JSON at line {line + 1}, byte {position + 1}. Showing original text."
                    : "Cannot format JSON. Showing original text.";
            }
        }
        else
        {
            Status.Text = "Enter a JSON value.";
        }

        Original.IsChecked = formatted is null;
        Original.IsEnabled = formatted is not null;
        void Display()
        {
            bool original = Original.IsChecked == true;
            folds.Clear();
            _baseline = (original ? json : formatted) ?? "";
            Editor.Text = _baseline;
            if (!original)
            {
                AddFoldings(folds);
            }
            if (formatted is not null)
            {
                Status.Text = $"{(original ? "Original" : "Formatted")}  ·  {Editor.Document.TextLength:N0} characters";
            }
            Editor.ScrollToHome();
        }

        Original.IsCheckedChanged += (_, _) => Display();
        Display();
        if (editable)
        {
            Editor.TextChanged += (_, _) =>
            {
                ValidationError.IsVisible = false;
                // Switching representations would replace the draft. Allow it again after undo.
                bool changed = Editor.Document.TextLength != _baseline.Length || Editor.Text != _baseline;
                Original.IsEnabled = formatted is not null && !changed;
                Status.Text = changed ? "Apply to update the cell, then save the table." : "No changes.";
            };
        }
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && e.KeyModifiers == Shortcuts.Command)
        {
            e.Handled = true;
            ApplyDraft();
        }
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => ApplyDraft();

    private void ApplyDraft()
    {
        string text = Editor.Text;
        if (JsonCell.Validate(text) is { } error)
        {
            Status.Text = "";
            ValidationError.Text = error.Message;
            ValidationError.IsVisible = true;
            // JSON reports a UTF-8 byte position. The editor uses UTF-16 character offsets.
            var line = Editor.Document.GetLineByNumber(Math.Min(error.Line, Editor.Document.LineCount));
            var bytes = Encoding.UTF8.GetBytes(Editor.Document.GetText(line));
            Editor.CaretOffset = line.Offset + Encoding.UTF8.GetCharCount(bytes, 0, Math.Min(error.ByteIndex, bytes.Length));
            Editor.TextArea.Caret.BringCaretToView();
            Editor.TextArea.Focus();
            return;
        }
        // Opening a formatted view and clicking Apply must not rewrite the original cell.
        Close(text == _baseline ? null : text);
    }

    private void AddFoldings(FoldingManager folds)
    {
        // In the indented output an opening delimiter at the end of a line cannot be inside a string.
        var openings = new Stack<int>();
        var document = Editor.Document;
        foreach (var line in document.Lines)
        {
            if (line.Length == 0)
            {
                continue;
            }
            int end = line.EndOffset - 1;
            if (document.GetCharAt(end) is '{' or '[')
            {
                openings.Push(end);
            }
            else if (openings.TryPeek(out int start))
            {
                int first = line.Offset;
                while (first < end && document.GetCharAt(first) == ' ')
                {
                    first++;
                }
                if (document.GetCharAt(first) is '}' or ']')
                {
                    folds.CreateFolding(start + 1, first);
                    openings.Pop();
                }
            }
        }
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null)
        {
            Status.Text = "Clipboard unavailable.";
            return;
        }
        try
        {
            await Clipboard.SetTextAsync(Editor.Text);
            Status.Text = "Copied to clipboard.";
        }
        catch (Exception)
        {
            Status.Text = "Could not copy to the clipboard.";
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
