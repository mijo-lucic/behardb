using BeharDB.Providers.Abstractions;

namespace BeharDB.Core;

/// <summary>The database engines available in this build, looked up by provider id.</summary>
public sealed class ProviderRegistry
{
    private readonly Dictionary<string, IDatabaseProvider> _providers = new(StringComparer.OrdinalIgnoreCase);

    public ProviderRegistry(IEnumerable<IDatabaseProvider> providers)
    {
        foreach (var provider in providers)
        {
            if (!_providers.TryAdd(provider.Id, provider))
            {
                throw new ArgumentException($"Provider id '{provider.Id}' is registered twice.", nameof(providers));
            }
        }
    }

    public IReadOnlyCollection<IDatabaseProvider> All => _providers.Values;

    public IDatabaseProvider Get(string id) =>
        _providers.TryGetValue(id, out var provider)
            ? provider
            : throw new KeyNotFoundException($"No database provider with id '{id}' is installed.");
}
