using System.Collections.Immutable;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed class PluginCapabilityStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<CapabilityId, CapabilityRegistration> _registrations = [];

    public EffectRegistration Provide<TContract>(
        PluginEffectScope effects,
        PluginOwner owner,
        Capability<TContract> capability,
        TContract value)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(capability);
        ArgumentNullException.ThrowIfNull(value);

        var registration = new CapabilityRegistration(
            capability.Id,
            typeof(TContract),
            value,
            owner);
        lock (_gate)
        {
            if (_registrations.TryGetValue(capability.Id, out CapabilityRegistration? existing))
            {
                throw new InvalidOperationException(
                    $"Capability '{capability.Id}' is already provided by '{existing.Owner}'.");
            }

            _registrations.Add(capability.Id, registration);
        }

        try
        {
            return effects.Add(
                $"capability:{capability.Id}",
                _ =>
                {
                    lock (_gate)
                    {
                        if (_registrations.TryGetValue(capability.Id, out CapabilityRegistration? current) &&
                            ReferenceEquals(current, registration))
                        {
                            _registrations.Remove(capability.Id);
                        }
                    }

                    return ValueTask.CompletedTask;
                });
        }
        catch
        {
            lock (_gate)
            {
                _registrations.Remove(capability.Id);
            }

            throw;
        }
    }

    public TContract? Get<TContract>(Capability<TContract> capability)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(capability);
        lock (_gate)
        {
            if (!_registrations.TryGetValue(capability.Id, out CapabilityRegistration? registration))
            {
                return null;
            }

            if (registration.ContractType != typeof(TContract) || registration.Value is not TContract typed)
            {
                throw new InvalidOperationException(
                    $"Capability '{capability.Id}' was registered as '{registration.ContractType}' and cannot be read as '{typeof(TContract)}'.");
            }

            return typed;
        }
    }

    public CapabilitySnapshot Snapshot()
    {
        lock (_gate)
        {
            return new CapabilitySnapshot(
                _registrations.ToImmutableDictionary(
                    static pair => pair.Key,
                    static pair => pair.Value));
        }
    }

    internal void Import(
        CapabilitySnapshot snapshot,
        IReadOnlySet<PluginEntryId> excludedOwners)
    {
        lock (_gate)
        {
            foreach ((CapabilityId id, CapabilityRegistration registration) in snapshot.Registrations)
            {
                if (!excludedOwners.Contains(registration.Owner.EntryId))
                {
                    _registrations.Add(id, registration);
                }
            }
        }
    }

    public sealed record CapabilityRegistration(
        CapabilityId Id,
        Type ContractType,
        object Value,
        PluginOwner Owner);
}

public sealed class CapabilitySnapshot(
    ImmutableDictionary<CapabilityId, PluginCapabilityStore.CapabilityRegistration> registrations)
{
    internal ImmutableDictionary<CapabilityId, PluginCapabilityStore.CapabilityRegistration> Registrations =>
        registrations;
    public IReadOnlyCollection<CapabilityId> Ids => [.. registrations.Keys];

    public TContract? Get<TContract>(Capability<TContract> capability)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(capability);
        if (!registrations.TryGetValue(capability.Id, out var registration))
        {
            return null;
        }

        return registration.ContractType == typeof(TContract) && registration.Value is TContract value
            ? value
            : throw new InvalidOperationException(
                $"Capability '{capability.Id}' has contract '{registration.ContractType}', not '{typeof(TContract)}'.");
    }
}
