namespace ZFramework.Abstractions;

public readonly record struct CapabilityId
{
    public CapabilityId(string contract, string? qualifier = null)
    {
        Contract = StableId.Validate(contract, nameof(contract));
        Qualifier = qualifier is null ? null : StableId.Validate(qualifier, nameof(qualifier));
    }

    public string Contract { get; }
    public string? Qualifier { get; }
    public override string ToString() => Qualifier is null ? Contract : $"{Contract}:{Qualifier}";
}

public sealed record Capability<TContract>(CapabilityId Id)
    where TContract : class;

public enum CapabilityRequirementKind
{
    Required,
    Optional
}

public enum OptionalCapabilityChangePolicy
{
    Notify,
    ReloadConsumer
}

public sealed record CapabilityDeclaration(
    CapabilityId Id,
    string ContractAssembly,
    string ContractType);

public sealed record CapabilityRequirement(
    CapabilityId Id,
    CapabilityRequirementKind Kind,
    OptionalCapabilityChangePolicy ChangePolicy = OptionalCapabilityChangePolicy.Notify);
