namespace ZFramework.Abstractions;

public readonly record struct ContributionCatalogId
{
    public ContributionCatalogId(string value)
    {
        Value = StableId.Validate(value, nameof(value));
    }

    public string Value { get; }
    public override string ToString() => Value;
}

public readonly record struct ContributionId
{
    public ContributionId(string value)
    {
        Value = StableId.Validate(value, nameof(value));
    }

    public string Value { get; }
    public override string ToString() => Value;
}

public interface IPluginContributionWriter
{
    EffectRegistration Add<TContract>(
        ContributionCatalogId catalog,
        ContributionId id,
        TContract value)
        where TContract : class;
}

public sealed record PluginContribution<TContract>(
    ContributionId Id,
    TContract Value,
    PluginOwner Owner)
    where TContract : class;
