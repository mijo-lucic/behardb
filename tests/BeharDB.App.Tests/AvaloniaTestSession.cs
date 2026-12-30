using Avalonia.Headless;
using BeharDB.App.Views;

namespace BeharDB.App.Tests;

[CollectionDefinition(Name)]
public sealed class AvaloniaTestCollection : ICollectionFixture<AvaloniaTestSession>
{
    public const string Name = "Avalonia";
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
