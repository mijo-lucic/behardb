using Avalonia.Headless;
using Avalonia.Input;
using BeharDB.App.Views;

namespace BeharDB.App.Tests;

[CollectionDefinition(Name)]
public sealed class AvaloniaTestCollection : ICollectionFixture<AvaloniaTestSession>
{
    public const string Name = "Avalonia";
}

/// <summary>Keys that belong to the system, not to BeharDB, and so differ on a Mac even in the tests.</summary>
public static class SystemKeys
{
    /// <summary>Undo in the editor: Cmd+Z on a Mac, Ctrl+Z elsewhere.</summary>
    public static readonly RawInputModifiers Undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
}

public sealed class AvaloniaTestSession : IDisposable
{
    public AvaloniaTestSession()
    {
        // The tests press Ctrl on every system, a Mac included. The test of the Mac keys turns them on itself.
        Shortcuts.UseMacKeys = false;
    }

    // AvaloniaEdit caches key bindings that must stay on the thread that created them.
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(RenderTests));

    public void Dispose() => Session.Dispose();
}
