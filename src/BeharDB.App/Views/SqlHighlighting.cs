using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace BeharDB.App.Views;

internal static class SqlHighlighting
{
    /// <summary>Colours the text of an editor as SQL, to match the light or dark theme it is shown in.</summary>
    public static void Install(TextEditor editor)
    {
        var registry = new RegistryOptions(ThemeName.LightPlus);
        var textMate = editor.InstallTextMate(registry);
        textMate.SetGrammar(registry.GetScopeByLanguageId("sql"));

        // The theme variant is only known once the editor is in a window, and can change while it is open.
        void ApplyTheme() => textMate.SetTheme(registry.LoadTheme(
            editor.ActualThemeVariant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus));
        editor.AttachedToVisualTree += (_, _) => ApplyTheme();
        editor.ActualThemeVariantChanged += (_, _) => ApplyTheme();
    }
}
