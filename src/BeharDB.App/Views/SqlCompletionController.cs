using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using BeharDB.App.ViewModels;
using BeharDB.Core;

namespace BeharDB.App.Views;

/// <summary>Owns the requests and popup for one attached query editor.</summary>
internal sealed class SqlCompletionController : IDisposable
{
    private readonly TextEditor _editor;
    private readonly QueryTabViewModel _tab;
    private readonly TextBlock _hint;
    private CompletionWindow? _window;
    private CancellationTokenSource? _pending;
    private int _generation;

    public SqlCompletionController(TextEditor editor, QueryTabViewModel tab, TextBlock hint)
    {
        _editor = editor;
        _tab = tab;
        _hint = hint;
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.Caret.PositionChanged += OnChanged;
        editor.TextArea.SelectionChanged += OnChanged;
        editor.TextChanged += OnChanged;
        editor.TextArea.LostFocus += OnLostFocus;
        tab.CompletionInvalidated += Dismiss;
    }

    public void Dispose()
    {
        Dismiss();
        _editor.TextArea.TextEntered -= OnTextEntered;
        _editor.TextArea.Caret.PositionChanged -= OnChanged;
        _editor.TextArea.SelectionChanged -= OnChanged;
        _editor.TextChanged -= OnChanged;
        _editor.TextArea.LostFocus -= OnLostFocus;
        _tab.CompletionInvalidated -= Dismiss;
    }

    private void OnChanged(object? sender, EventArgs e) => Dismiss();
    private void OnLostFocus(object? sender, RoutedEventArgs e) => Dismiss();

    private void Dismiss()
    {
        _generation++;
        _pending?.Cancel();
        _pending = null;
        _window?.Hide();
        _window = null;
        _hint.Text = null;
    }

    public bool HandleKey(KeyEventArgs e)
    {
        if (!_editor.TextArea.IsFocused) return false;
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            Request(automatic: false);
            return true;
        }
        if (e.Key == Key.Escape && (_window != null || _pending != null))
        {
            Dismiss();
            return true;
        }
        if (e.Key == Key.F5 || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(Shortcuts.Command))
        {
            Dismiss();
            return false;
        }
        if (e.Key is Key.Enter or Key.Tab && e.KeyModifiers == KeyModifiers.None &&
            _window?.CompletionList is { SelectedItem: not null } list)
        {
            list.RequestInsertion(e);
            return true;
        }
        return false;
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not { Length: 1 } input) return;
        char c = input[0];
        if (c == '.') Request(automatic: true);
        else if (char.IsLetterOrDigit(c) || c is '_' or '$') Request(automatic: true, delay: true);
    }

    private async void Request(bool automatic, bool delay = false)
    {
        Dismiss();
        if (_editor.SelectionLength != 0 || !_editor.TextArea.IsFocused) return;
        var service = _tab.GetCompletionService();
        if (service == null)
        {
            if (!automatic) _hint.Text = "Suggestions are unavailable for this provider.";
            return;
        }

        int generation = _generation;
        int caret = _editor.CaretOffset;
        using var pending = new CancellationTokenSource();
        _pending = pending;
        CompletionResult? result;
        try
        {
            if (delay) await Task.Delay(150, pending.Token);
            string sql = _tab.SqlText;
            result = await Task.Run(() => service.CompleteAsync(sql, caret, automatic, pending.Token), pending.Token);
        }
        catch (Exception)
        {
            if (!automatic && !pending.IsCancellationRequested)
                _hint.Text = "Could not load suggestions. Press Ctrl+Space to retry.";
            return;
        }
        finally
        {
            if (_pending == pending) _pending = null;
        }

        bool Current() => generation == _generation && _editor.CaretOffset == caret && _editor.TextArea.IsFocused;
        if (!Current()) return;
        if (result is not { Items.Count: > 0 })
        {
            if (!automatic) _hint.Text = service.HasCatalog ? "No suggestions here."
                : "Connect in the object browser or run a query to include database names.";
            return;
        }

        var popup = new CompletionWindow(_editor.TextArea)
        {
            StartOffset = result.Start,
            EndOffset = caret,
            MinWidth = 260,
            MaxWidth = 480,
            MaxHeight = 260
        };
        _window = popup;
        popup.Closed += (_, _) => { if (_window == popup) _window = null; };
        var list = popup.CompletionList;
        list.IsFiltering = false; // The service already filtered and ranked the unquoted names.
        foreach (var item in result.Items)
        {
            list.CompletionData.Add(new Suggestion(item, () =>
            {
                if (!Current()) return;
                int length = result.Length;
                if (item.Kind == "Schema" && result.Start + length < _editor.Document.TextLength &&
                    _editor.Document.GetCharAt(result.Start + length) == '.') length++;
                _editor.Document.Replace(result.Start, length, item.InsertText);
                _editor.CaretOffset = result.Start + item.InsertText.Length - item.CaretBack;
                if (item.Kind == "Schema") Request(automatic: true);
            }));
        }
        popup.Show();
        list.SelectedItem = list.CompletionData[0];
    }

    private sealed class Suggestion(CompletionItem item, Action insert) : ICompletionData
    {
        public IImage? Image => null;
        public string Text => item.Name;
        public object Content => item.Source == null
            ? $"{item.Name}    {item.Kind}"
            : $"{item.Name}    {item.Kind} · {item.Source}";
        public object? Description => item.Description;
        public double Priority => 0;
        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs e) => insert();
    }
}
