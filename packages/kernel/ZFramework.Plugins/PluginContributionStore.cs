using System.Collections.Immutable;
using System.Runtime.Loader;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed class PluginContributionStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ContributionKey, ContributionRegistration> _registrations = [];

    public EffectRegistration Add<TContract>(
        PluginEffectScope effects,
        PluginOwner owner,
        ContributionCatalogId catalog,
        ContributionId id,
        TContract value)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(value);
        AssemblyLoadContext? contractContext = AssemblyLoadContext.GetLoadContext(typeof(TContract).Assembly);
        if (contractContext?.IsCollectible == true)
        {
            throw new InvalidOperationException(
                $"Contribution contract '{typeof(TContract)}' is collectible; use a stable contract type.");
        }

        var key = new ContributionKey(catalog, id);
        var registration = new ContributionRegistration(key, typeof(TContract), value, owner);
        lock (_gate)
        {
            if (_registrations.TryGetValue(key, out ContributionRegistration? existing))
            {
                throw new InvalidOperationException(
                    $"Contribution '{catalog}/{id}' is already owned by '{existing.Owner}'.");
            }

            _registrations.Add(key, registration);
        }

        try
        {
            return effects.Add(
                $"contribution:{catalog}/{id}",
                _ =>
                {
                    lock (_gate)
                    {
                        if (_registrations.TryGetValue(key, out ContributionRegistration? current) &&
                            ReferenceEquals(current, registration))
                        {
                            _registrations.Remove(key);
                        }
                    }

                    return ValueTask.CompletedTask;
                });
        }
        catch
        {
            lock (_gate)
            {
                _registrations.Remove(key);
            }

            throw;
        }
    }

    public ContributionSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new ContributionSnapshot(_registrations.ToImmutableDictionary());
        }
    }

    internal void Import(
        ContributionSnapshot snapshot,
        IReadOnlySet<PluginEntryId> excludedOwners)
    {
        lock (_gate)
        {
            foreach ((ContributionKey key, ContributionRegistration registration) in snapshot.Registrations)
            {
                if (!excludedOwners.Contains(registration.Owner.EntryId))
                {
                    _registrations.Add(key, registration);
                }
            }
        }
    }

    internal readonly record struct ContributionKey(
        ContributionCatalogId Catalog,
        ContributionId Id);

    internal sealed record ContributionRegistration(
        ContributionKey Key,
        Type ContractType,
        object Value,
        PluginOwner Owner);
}

public sealed class ContributionSnapshot
{
    private readonly ImmutableDictionary<PluginContributionStore.ContributionKey,
        PluginContributionStore.ContributionRegistration> _registrations;

    internal ContributionSnapshot(
        ImmutableDictionary<PluginContributionStore.ContributionKey,
            PluginContributionStore.ContributionRegistration> registrations)
    {
        _registrations = registrations;
    }

    internal ImmutableDictionary<PluginContributionStore.ContributionKey,
        PluginContributionStore.ContributionRegistration> Registrations => _registrations;

    public IReadOnlyList<PluginContribution<TContract>> Get<TContract>(
        ContributionCatalogId catalog)
        where TContract : class => _registrations.Values
        .Where(registration => registration.Key.Catalog == catalog)
        .OrderBy(static registration => registration.Key.Id.Value, StringComparer.Ordinal)
        .Select(registration =>
        {
            if (registration.ContractType != typeof(TContract) || registration.Value is not TContract value)
            {
                throw new InvalidOperationException(
                    $"Contribution '{registration.Key.Catalog}/{registration.Key.Id}' is '{registration.ContractType}', not '{typeof(TContract)}'.");
            }

            return new PluginContribution<TContract>(
                registration.Key.Id,
                value,
                registration.Owner);
        })
        .ToArray();
}
