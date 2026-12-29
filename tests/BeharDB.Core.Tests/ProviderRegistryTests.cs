using BeharDB.Providers.Abstractions;

namespace BeharDB.Core.Tests;

public class ProviderRegistryTests
{
    [Fact]
    public void Finds_provider_by_id_ignoring_case()
    {
        var fake = new FakeProvider("fake");
        var registry = new ProviderRegistry([fake]);

        Assert.Same(fake, registry.Get("FAKE"));
        Assert.Single(registry.All);
    }

    [Fact]
    public void Unknown_id_throws()
    {
        var registry = new ProviderRegistry([]);

        Assert.Throws<KeyNotFoundException>(() => registry.Get("missing"));
    }

    [Fact]
    public void Duplicate_id_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => new ProviderRegistry([new FakeProvider("a"), new FakeProvider("A")]));
    }

    private sealed class FakeProvider(string id) : IDatabaseProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public ProviderCapabilities Capabilities => ProviderCapabilities.None;
        public ISqlDialect Dialect => throw new NotSupportedException();

        public Task<IDbSession> OpenSessionAsync(ConnectionProfile profile, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ServerInfo> TestConnectionAsync(ConnectionProfile profile, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
