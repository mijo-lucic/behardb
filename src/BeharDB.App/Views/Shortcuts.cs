using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Input;

namespace BeharDB.App.Views;

/// <summary>
/// The shortcuts are written with Ctrl, as on Windows and Linux. On a Mac they use Cmd instead,
/// except Ctrl+Space, because Cmd+Space opens Spotlight.
/// A Mac keyboard has no Insert key, and its delete key is Backspace, so there Cmd+I adds and Cmd+Delete deletes,
/// as in the Finder. Insert and Delete keep working, for a PC keyboard and for fn+Delete.
/// </summary>
public static partial class Shortcuts
{
    /// <summary>Tests turn it on to see the Mac keys on any system.</summary>
    public static bool UseMacKeys { get; set; } = OperatingSystem.IsMacOS();

    /// <summary>The modifier of the app's shortcuts: Cmd on a Mac, Ctrl elsewhere.</summary>
    public static KeyModifiers Command => UseMacKeys ? KeyModifiers.Meta : KeyModifiers.Control;

    public static KeyGesture Gesture(string keys)
    {
        var gesture = KeyGesture.Parse(keys);
        return UseMacKeys && gesture.Key != Key.Space && gesture.KeyModifiers.HasFlag(KeyModifiers.Control)
            ? new KeyGesture(gesture.Key, (gesture.KeyModifiers & ~KeyModifiers.Control) | KeyModifiers.Meta)
            : gesture;
    }

    /// <summary>The Delete key, or Cmd+Delete on a Mac.</summary>
    public static bool IsDelete(Key key, KeyModifiers modifiers) =>
        (key == Key.Delete && modifiers == KeyModifiers.None) || (UseMacKeys && key == Key.Back && modifiers == KeyModifiers.Meta);

    /// <summary>The Insert key, or Cmd+I on a Mac.</summary>
    public static bool IsInsert(Key key, KeyModifiers modifiers) =>
        (key == Key.Insert && modifiers == KeyModifiers.None) || (UseMacKeys && key == Key.I && modifiers == KeyModifiers.Meta);

    /// <summary>On a Mac, gives each plain Delete or Insert binding a twin on Cmd+Delete or Cmd+I with the same command.</summary>
    public static void AddMacKeys(IList<KeyBinding> bindings)
    {
        if (!UseMacKeys)
        {
            return;
        }
        foreach (var binding in bindings.ToList())
        {
            Key? mac = binding.Gesture switch
            {
                { Key: Key.Delete, KeyModifiers: KeyModifiers.None } => Key.Back,
                { Key: Key.Insert, KeyModifiers: KeyModifiers.None } => Key.I,
                _ => null,
            };
            if (mac is { } key)
            {
                var twin = new KeyBinding { Gesture = new KeyGesture(key, KeyModifiers.Meta) };
                twin.Bind(KeyBinding.CommandProperty, binding.GetObservable(KeyBinding.CommandProperty));
                twin.Bind(KeyBinding.CommandParameterProperty, binding.GetObservable(KeyBinding.CommandParameterProperty));
                bindings.Add(twin);
            }
        }
    }

    /// <summary>A shortcut such as "Ctrl+S to save", as this system writes it: "Cmd+S to save" on a Mac.</summary>
    public static string ForDisplay(string keys) =>
        UseMacKeys ? InsertKey().Replace(DeleteKey().Replace(ForProse(keys), "Cmd+Delete"), "Cmd+I") : keys;

    /// <summary>
    /// A sentence that names shortcuts, as in "Ctrl+O opens a file": Cmd, and Option for Alt, on a Mac. Unlike <see cref="ForDisplay"/>
    /// it leaves the words Delete and Insert alone, since a sentence may mean the action and not the key.
    /// </summary>
    public static string ForProse(string text) =>
        UseMacKeys ? CtrlNotSpace().Replace(text, "Cmd+").Replace("Alt+", "Option+") : text;

    [GeneratedRegex(@"Ctrl\+(?!Space)")]
    private static partial Regex CtrlNotSpace();

    [GeneratedRegex(@"(?<!\+)\bDelete\b")]
    private static partial Regex DeleteKey();

    [GeneratedRegex(@"(?<!\+)\bInsert\b")]
    private static partial Regex InsertKey();
}

/// <summary>A shortcut in XAML, as in HotKey="{views:Shortcut Ctrl+S}", that becomes Cmd+S on a Mac.</summary>
public sealed class ShortcutExtension(string keys)
{
    public string Keys { get; } = keys;

    public KeyGesture ProvideValue(IServiceProvider serviceProvider) => Shortcuts.Gesture(Keys);
}

/// <summary>A text that names a shortcut, as in ToolTip.Tip="{views:ShortcutText 'Save (Ctrl+S)'}".</summary>
public sealed class ShortcutTextExtension(string text)
{
    public string Text { get; } = text;

    public string ProvideValue(IServiceProvider serviceProvider) => Shortcuts.ForDisplay(Text);
}
