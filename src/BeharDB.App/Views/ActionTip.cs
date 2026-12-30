namespace BeharDB.App.Views;

/// <summary>
/// The content of an action's tooltip: its name, its shortcut and one line about what it does.
/// Drawn by the template in Themes/Actions.axaml.
/// </summary>
public sealed class ActionTip
{
    public string Title { get; set; } = "";

    /// <summary>The shortcut, or empty. Keep in step with <see cref="HelpDialog.Shortcuts"/>.</summary>
    public string Keys { get => _keys; set => _keys = Shortcuts.ForDisplay(value); }

    private string _keys = "";

    public string Details { get; set; } = "";

    /// <summary>What a screen reader or a plain-text fallback gets.</summary>
    public override string ToString() => Title;
}
