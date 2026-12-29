using Avalonia.Headless;

namespace BeharDB.App.Tests;

[CollectionDefinition(Name)]
public sealed class AvaloniaTestCollection : ICollectionFixture<AvaloniaTestSession>
{
    public const string Name = "Avalonia";
}

public sealed class AvaloniaTestSession : IDisposable
{
    // AvaloniaEdit caches key bindings that must stay on the thread that created them.
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(RenderTests));

    public void Dispose() => Session.Dispose();
}
