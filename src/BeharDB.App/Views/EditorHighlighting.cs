using System;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace BeharDB.App.Views;

internal static class EditorHighlighting
{
    /// <summary>Colours the text of an editor to match its language and the light or dark theme.</summary>
    public static IDisposable Install(TextEditor editor, string language)
    {
        var registry = new RegistryOptions(ThemeName.LightPlus);
        var textMate = editor.InstallTextMate(registry);
        textMate.SetGrammar(registry.GetScopeByLanguageId(language));

        // The theme variant is only known once the editor is in a window, and can change while it is open.
        void ApplyTheme() => textMate.SetTheme(registry.LoadTheme(
            editor.ActualThemeVariant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus));
        editor.AttachedToVisualTree += (_, _) => ApplyTheme();
        editor.ActualThemeVariantChanged += (_, _) => ApplyTheme();
        return textMate;
    }
}
