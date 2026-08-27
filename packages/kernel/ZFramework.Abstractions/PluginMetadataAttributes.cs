namespace ZFramework.Abstractions;

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class PluginDefinitionAttribute(
    string id,
    string version,
    string hostApi,
    Type entryType,
    PluginGrade grade = PluginGrade.LivePlugin) : Attribute
{
    public string Id { get; } = id;
    public string Version { get; } = version;
    public string HostApi { get; } = hostApi;
    public Type EntryType { get; } = entryType;
    public PluginGrade Grade { get; } = grade;
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class PluginDependencyAttribute(
    string pluginId,
    string version,
    PluginDependencyKind kind = PluginDependencyKind.Required,
    string? entryId = null) : Attribute
{
    public string PluginId { get; } = pluginId;
    public string Version { get; } = version;
    public PluginDependencyKind Kind { get; } = kind;
    public string? EntryId { get; } = entryId;
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class PluginProvidesCapabilityAttribute(
    string contract,
    Type contractType,
    string? qualifier = null) : Attribute
{
    public string Contract { get; } = contract;
    public Type ContractType { get; } = contractType;
    public string? Qualifier { get; } = qualifier;
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class PluginRequiresCapabilityAttribute(
    string contract,
    CapabilityRequirementKind kind = CapabilityRequirementKind.Required,
    OptionalCapabilityChangePolicy changePolicy = OptionalCapabilityChangePolicy.Notify,
    string? qualifier = null) : Attribute
{
    public string Contract { get; } = contract;
    public CapabilityRequirementKind Kind { get; } = kind;
    public OptionalCapabilityChangePolicy ChangePolicy { get; } = changePolicy;
    public string? Qualifier { get; } = qualifier;
}
