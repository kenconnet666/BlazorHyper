using System.Collections.Concurrent;

namespace ZFramework.Observability;

public sealed class SystemControlPlaneRegistry
{
    private readonly ConcurrentDictionary<ControlPlaneId, ObservationRegistration> _observations = new();
    private readonly ConcurrentDictionary<ControlPlaneId, ActionRegistration> _actions = new();

    public IDisposable RegisterObservation(ObservationRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ControlPlaneId id = registration.Descriptor.Id;
        if (!_observations.TryAdd(id, registration))
        {
            throw new InvalidOperationException($"System observation '{id}' is already registered.");
        }
        return new RegistrationLease(() => _observations.TryRemove(
            new KeyValuePair<ControlPlaneId, ObservationRegistration>(id, registration)));
    }

    public IDisposable RegisterAction(ActionRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ControlPlaneId id = registration.Descriptor.Id;
        if (!_actions.TryAdd(id, registration))
        {
            throw new InvalidOperationException($"System action '{id}' is already registered.");
        }
        return new RegistrationLease(() => _actions.TryRemove(
            new KeyValuePair<ControlPlaneId, ActionRegistration>(id, registration)));
    }

    public bool TryGetObservation(
        ControlPlaneId id,
        out ObservationRegistration? registration) =>
        _observations.TryGetValue(id, out registration);

    public bool TryGetAction(
        ControlPlaneId id,
        out ActionRegistration? registration) =>
        _actions.TryGetValue(id, out registration);

    public IReadOnlyList<ObservationRegistration> Observations() => _observations.Values
        .OrderBy(static item => item.Descriptor.Id.Value, StringComparer.Ordinal)
        .ToArray();

    public IReadOnlyList<ActionRegistration> Actions() => _actions.Values
        .OrderBy(static item => item.Descriptor.Id.Value, StringComparer.Ordinal)
        .ToArray();

    private sealed class RegistrationLease(Action remove) : IDisposable
    {
        private Action? _remove = remove;
        public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
    }
}
