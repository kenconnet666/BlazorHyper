namespace Zui.Reactivity;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ReactiveStateAttribute : Attribute;

[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class ReactivePropertyAttribute : Attribute
{
    public string? Name { get; init; }
}

[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ReactiveComputedAttribute(string methodName) : Attribute
{
    public string MethodName { get; } =
        !string.IsNullOrWhiteSpace(methodName)
            ? methodName
            : throw new ArgumentException("A compute method name is required.", nameof(methodName));
}

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class HotStateAttribute : Attribute
{
    public string? Key { get; init; }
}

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class TransientStateAttribute : Attribute;
