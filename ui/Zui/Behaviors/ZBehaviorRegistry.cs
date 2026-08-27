namespace Zui.Behaviors;

public sealed class ZBehaviorRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Registration> _registrations = new(StringComparer.Ordinal);

    public ZBehaviorRegistry()
    {
        foreach (ZBehaviorDescriptor descriptor in ZBuiltInBehaviors.Descriptors)
        {
            _registrations.Add(descriptor.Id, new Registration(Guid.Empty, descriptor, Permanent: true));
        }
    }

    public IDisposable Register<TOptions>(
        ZBehavior<TOptions> behavior,
        string modulePath,
        string exportName,
        string revision,
        string owner)
    {
        ZBehaviorId.Validate(behavior.Id);
        ValidateModulePath(modulePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportName);
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var descriptor = new ZBehaviorDescriptor(
            behavior.Id,
            modulePath,
            exportName,
            revision,
            owner);
        Guid token = Guid.NewGuid();
        lock (_gate)
        {
            if (_registrations.ContainsKey(behavior.Id))
            {
                throw new InvalidOperationException($"Behavior '{behavior.Id}' is already registered.");
            }

            _registrations.Add(behavior.Id, new Registration(token, descriptor, Permanent: false));
        }

        return new RegistrationLease(this, behavior.Id, token);
    }

    public ZBehaviorDescriptor Resolve(string id)
    {
        ZBehaviorId.Validate(id);
        lock (_gate)
        {
            return _registrations.TryGetValue(id, out Registration? registration)
                ? registration.Descriptor
                : throw new KeyNotFoundException($"Behavior '{id}' is not registered.");
        }
    }

    public IReadOnlyList<ZBehaviorDescriptor> Snapshot()
    {
        lock (_gate)
        {
            return _registrations.Values
                .Select(static registration => registration.Descriptor)
                .OrderBy(static descriptor => descriptor.Id, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public int ForgetOwner(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        lock (_gate)
        {
            string[] ids = _registrations
                .Where(pair => !pair.Value.Permanent &&
                               StringComparer.Ordinal.Equals(pair.Value.Descriptor.Owner, owner))
                .Select(static pair => pair.Key)
                .ToArray();
            foreach (string id in ids) _registrations.Remove(id);
            return ids.Length;
        }
    }

    private void Unregister(string id, Guid token)
    {
        lock (_gate)
        {
            if (_registrations.TryGetValue(id, out Registration? registration) &&
                !registration.Permanent && registration.Token == token)
            {
                _registrations.Remove(id);
            }
        }
    }

    private static void ValidateModulePath(string modulePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modulePath);
        string decoded;
        try { decoded = Uri.UnescapeDataString(modulePath); }
        catch (UriFormatException exception)
        {
            throw new ArgumentException("Behavior module path encoding is invalid.", nameof(modulePath), exception);
        }
        if (!(modulePath.StartsWith("./", StringComparison.Ordinal) ||
              modulePath.StartsWith("/", StringComparison.Ordinal)) ||
            modulePath.StartsWith("//", StringComparison.Ordinal) ||
            Uri.TryCreate(modulePath, UriKind.Absolute, out _) ||
            decoded.Contains('\\') || decoded.Contains('?') || decoded.Contains('#') ||
            decoded.Any(char.IsControl) ||
            decoded.Split('/', StringSplitOptions.RemoveEmptyEntries).Contains("..", StringComparer.Ordinal) ||
            !(decoded.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
              decoded.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                "Behavior modules must use an application-relative, same-origin path.",
                nameof(modulePath));
        }
    }

    private sealed record Registration(Guid Token, ZBehaviorDescriptor Descriptor, bool Permanent);

    private sealed class RegistrationLease(ZBehaviorRegistry registry, string id, Guid token) : IDisposable
    {
        private ZBehaviorRegistry? _registry = registry;
        public void Dispose() => Interlocked.Exchange(ref _registry, null)?.Unregister(id, token);
    }
}
