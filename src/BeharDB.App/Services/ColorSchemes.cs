using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent2;

namespace BeharDB.App.Services;

/// <summary>The accent and window ground Fluent gets in one theme.</summary>
public sealed record FluentColors(Color Accent, Color Region);

/// <summary>A colour scheme from design/palette.mjs. Its brushes are in Themes/Colors/&lt;Name&gt;.axaml.</summary>
/// <param name="Swatch">The colour shown for the scheme in the menu.</param>
public sealed record ColorScheme(string Id, string Name, Color Swatch, FluentColors Light, FluentColors Dark);

public static partial class ColorSchemes
{
    public static ColorScheme Default => All[0];

    /// <summary>The scheme with this id, or the default for an id that is unknown, for example from a newer version.</summary>
    public static ColorScheme Find(string? id) =>
        All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Default;
}

/// <summary>Theme modes, as kept in settings.</summary>
public static class ThemeModes
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    public static ThemeVariant ToVariant(string? mode) => mode switch
    {
        Light => ThemeVariant.Light,
        Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}

/// <summary>Applies a theme mode and a colour scheme to the running app; open windows follow at once.</summary>
public static class AppTheme
{
    /// <summary>The id of the scheme whose brushes are merged; App.axaml starts with the default.</summary>
    private static string? Current { get; set; } = ColorSchemes.Default.Id;

    public static void Apply(Application app, string mode, ColorScheme scheme)
    {
        app.RequestedThemeVariant = ThemeModes.ToVariant(mode);

        // Brushes of the interface: swap the colour dictionary that App.axaml merges.
        var merged = app.Resources.MergedDictionaries;
        int index = merged.ToList().FindIndex(IsColorDictionary);
        if (index < 0)
        {
            throw new InvalidOperationException("App.axaml merges no dictionary from Themes/Colors.");
        }
        if (!Equals(Current, scheme.Id))
        {
            // A fresh copy each time: a dictionary that was merged once can keep its owner and refuse to come back.
            var colors = (IResourceProvider)AvaloniaXamlLoader.Load(new Uri($"avares://BeharDB.App/Themes/Colors/{scheme.Name}.axaml"));
            merged.RemoveAt(index);
            merged.Insert(index, colors);
            Current = scheme.Id;
        }

        // Fluent's controls: buttons, checkboxes, focus and selection take its accent.
        var fluent = app.Styles.OfType<Fluent2Theme>().Single();
        Set(fluent, ThemeVariant.Light, scheme.Light);
        Set(fluent, ThemeVariant.Dark, scheme.Dark);
    }

    private static void Set(Fluent2Theme fluent, ThemeVariant variant, FluentColors colors)
    {
        var palette = fluent.Palettes[variant];
        palette.Accent = colors.Accent;
        palette.RegionColor = colors.Region;
    }

    /// <summary>Compiled XAML merges the dictionary itself, not a ResourceInclude, so it is known by its brushes.</summary>
    private static bool IsColorDictionary(IResourceProvider provider) =>
        provider is ResourceDictionary dictionary
        && dictionary.ThemeDictionaries.Values.Any(theme => theme is IResourceDictionary d && d.ContainsKey("BeharAccentBrush"));
}
