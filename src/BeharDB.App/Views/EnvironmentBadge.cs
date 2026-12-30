using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using BeharDB.App.Services;

namespace BeharDB.App.Views;

/// <summary>
/// The environment of a connection: its short code, or its name where there is room, on its colour.
/// Hidden for a connection without one.
/// </summary>
public sealed class EnvironmentBadge : Border
{
    public static readonly StyledProperty<ConnectionEnvironment?> EnvironmentProperty =
        AvaloniaProperty.Register<EnvironmentBadge, ConnectionEnvironment?>(nameof(Environment));

    public static readonly StyledProperty<bool> ShowNameProperty =
        AvaloniaProperty.Register<EnvironmentBadge, bool>(nameof(ShowName));

    private readonly TextBlock _text = new()
    {
        FontSize = 10,
        FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public EnvironmentBadge()
    {
        CornerRadius = new CornerRadius(3);
        Padding = new Thickness(4, 1);
        MinWidth = 44; // one width for all codes, so that names line up in the tree
        VerticalAlignment = VerticalAlignment.Center;
        Child = _text;
        // The window ground on the colour: the pair that design/palette.mjs checks, whatever is behind the badge.
        _text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("BeharSurfaceAppBrush");
        Update();
    }

    public ConnectionEnvironment? Environment
    {
        get => GetValue(EnvironmentProperty);
        set => SetValue(EnvironmentProperty, value);
    }

    /// <summary>Show the full name instead of the code.</summary>
    public bool ShowName
    {
        get => GetValue(ShowNameProperty);
        set => SetValue(ShowNameProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EnvironmentProperty || change.Property == ShowNameProperty)
        {
            Update();
        }
    }

    private void Update()
    {
        var environment = Environment ?? ConnectionEnvironment.None;
        IsVisible = environment.Id is not null;
        _text.Text = ShowName ? environment.Name : environment.Code;
        this[!BackgroundProperty] = new DynamicResourceExtension(environment.BrushKey);
        ToolTip.SetTip(this, $"Environment: {environment.Name}");
        AutomationProperties.SetName(this, environment.Name);
    }
}
