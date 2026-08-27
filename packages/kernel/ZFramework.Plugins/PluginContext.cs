using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed class PluginContext : IPluginContext, IPluginContributionWriter
{
    private readonly PluginCapabilityStore _capabilities;
    private readonly PluginContributionStore _contributions;
    private readonly HashSet<CapabilityId> _declaredProvides;
    private readonly Dictionary<CapabilityId, CapabilityRequirementKind> _declaredRequires;

    internal PluginContext(
        PluginOwner owner,
        PluginProfileEntry entry,
        PluginEffectScope effects,
        PluginCapabilityStore capabilities,
        PluginContributionStore contributions)
    {
        Owner = owner;
        Entry = entry;
        Effects = effects;
        _capabilities = capabilities;
        _contributions = contributions;
        _declaredProvides = entry.Manifest.Provides
            .Select(static declaration => declaration.Id)
            .ToHashSet();
        _declaredRequires = entry.Manifest.Requires
            .ToDictionary(static requirement => requirement.Id, static requirement => requirement.Kind);
    }

    public PluginOwner Owner { get; }
    public PluginProfileEntry Entry { get; }
    public IEffectScope Effects { get; }
    public IPluginContributionWriter Contributions => this;

    public EffectRegistration Add<TContract>(
        ContributionCatalogId catalog,
        ContributionId id,
        TContract value)
        where TContract : class =>
        _contributions.Add((PluginEffectScope)Effects, Owner, catalog, id, value);

    public EffectRegistration Provide<TContract>(
        Capability<TContract> capability,
        TContract value)
        where TContract : class
    {
        ValidateContract<TContract>(capability.Id);
        if (!_declaredProvides.Contains(capability.Id))
        {
            throw new InvalidOperationException(
                $"Plugin '{Entry.EntryId}' did not declare provided capability '{capability.Id}'.");
        }

        return _capabilities.Provide((PluginEffectScope)Effects, Owner, capability, value);
    }

    public TContract Require<TContract>(Capability<TContract> capability)
        where TContract : class
    {
        ValidateRequirement(capability.Id, CapabilityRequirementKind.Required);
        return _capabilities.Get(capability) ?? throw new MissingCapabilityException(
            Entry.EntryId,
            capability.Id);
    }

    public TContract? Get<TContract>(Capability<TContract> capability)
        where TContract : class
    {
        if (!_declaredRequires.ContainsKey(capability.Id))
        {
            throw new InvalidOperationException(
                $"Plugin '{Entry.EntryId}' did not declare capability requirement '{capability.Id}'.");
        }

        ValidateContract<TContract>(capability.Id);
        return _capabilities.Get(capability);
    }

    private void ValidateRequirement(CapabilityId id, CapabilityRequirementKind expected)
    {
        if (!_declaredRequires.TryGetValue(id, out CapabilityRequirementKind actual) || actual != expected)
        {
            throw new InvalidOperationException(
                $"Plugin '{Entry.EntryId}' must declare '{id}' as {expected} before using this operation.");
        }
    }

    private void ValidateContract<TContract>(CapabilityId id)
        where TContract : class
    {
        CapabilityDeclaration? declaration = Entry.Manifest.Provides
            .FirstOrDefault(candidate => candidate.Id == id);
        declaration ??= Entry.Manifest.Requires
            .Where(candidate => candidate.Id == id)
            .Select(candidate => new CapabilityDeclaration(
                candidate.Id,
                typeof(TContract).Assembly.GetName().Name ?? string.Empty,
                typeof(TContract).FullName ?? typeof(TContract).Name))
            .FirstOrDefault();

        if (declaration is not null &&
            (!string.Equals(
                 declaration.ContractAssembly,
                 typeof(TContract).Assembly.GetName().Name,
                 StringComparison.Ordinal) ||
             !string.Equals(
                 declaration.ContractType,
                 typeof(TContract).FullName,
                 StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"Capability '{id}' manifest contract does not match '{typeof(TContract)}'.");
        }
    }
}

public sealed class MissingCapabilityException(
    PluginEntryId consumer,
    CapabilityId capability)
    : InvalidOperationException(
        $"Plugin '{consumer}' requires missing capability '{capability}'.")
{
    public PluginEntryId Consumer { get; } = consumer;
    public CapabilityId Capability { get; } = capability;
}
