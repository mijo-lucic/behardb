using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using BeharDB.App.Services;
using BeharDB.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BeharDB.App.ViewModels;

/// <summary>
/// The theme menu: light, dark or the system setting, and a colour scheme that works in both.
/// A choice applies at once and is kept for the next start.
/// </summary>
public sealed partial class AppearanceViewModel : ViewModelBase
{
    private readonly IAppSettingsStore _store;
    private readonly Action<string, ColorScheme> _apply;
    private AppSettings _settings;

    public AppearanceViewModel(IAppSettingsStore store, Action<string, ColorScheme> apply)
    {
        _store = store;
        _apply = apply;
        _settings = store.Load();

        Modes =
        [
            new(this, "theme", ThemeModes.System, "Follow system", null),
            new(this, "theme", ThemeModes.Light, "Light", null),
            new(this, "theme", ThemeModes.Dark, "Dark", null),
        ];
        // Immutable brushes belong to no thread, so a view model made off the UI thread (as in tests) is fine.
        Schemes = ColorSchemes.All.Select(s => new AppearanceItem(this, "color", s.Id, s.Name, new ImmutableSolidColorBrush(s.Swatch))).ToList();
        // One flat menu: the modes, a separator ("-" is drawn as one), then the colour schemes.
        Items = [.. Modes, new AppearanceItem(this, "", "", "-", null), .. Schemes];
        Mark();
    }

    public IReadOnlyList<AppearanceItem> Modes { get; }

    public IReadOnlyList<AppearanceItem> Schemes { get; }

    public IReadOnlyList<AppearanceItem> Items { get; }

    public string Theme => _settings.Theme;

    public ColorScheme Scheme => ColorSchemes.Find(_settings.ColorScheme);

    /// <summary>Applies what was chosen last time; called once at start, before the window opens.</summary>
    public void ApplySaved() => _apply(Theme, Scheme);

    internal void Select(AppearanceItem item)
    {
        _settings = Modes.Contains(item) ? _settings with { Theme = item.Id }
            : Schemes.Contains(item) ? _settings with { ColorScheme = item.Id }
            : _settings;
        Mark();
        _apply(Theme, Scheme);
        try
        {
            // Load again: the file also holds settings that are not this view model's.
            _store.Save(_store.Load() with { Theme = _settings.Theme, ColorScheme = _settings.ColorScheme });
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            // The choice still applies for this run.
        }
    }

    private void Mark()
    {
        string mode = Modes.Any(m => m.Id == _settings.Theme) ? _settings.Theme : ThemeModes.System;
        foreach (var item in Modes)
        {
            item.IsChecked = item.Id == mode;
        }
        foreach (var item in Schemes)
        {
            item.IsChecked = item.Id == Scheme.Id;
        }
    }
}

/// <summary>One entry of the theme menu.</summary>
public sealed partial class AppearanceItem(AppearanceViewModel owner, string group, string id, string header, IBrush? swatch) : ObservableObject
{
    /// <summary>The radio group: checking a colour must not uncheck the theme mode.</summary>
    public string Group { get; } = group;

    public string Id { get; } = id;

    public string Header { get; } = header;

    /// <summary>The colour of a scheme, drawn beside its name; null for the modes.</summary>
    public IBrush? Swatch { get; } = swatch;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [RelayCommand]
    private void Select() => owner.Select(this);
}
