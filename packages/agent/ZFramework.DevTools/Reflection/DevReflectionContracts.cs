using System.Text.Json.Nodes;
using ZFramework.Abstractions;

namespace ZFramework.DevReflection;

public enum DevReflectionMode
{
    Off,
    Inspect,
    Invoke
}

public enum DevReflectionApprovalPolicy
{
    Ask,
    TrustedLocal,
    Deny
}

[Flags]
public enum ReflectionMemberFlags
{
    Public = 1,
    NonPublic = 2,
    Instance = 4,
    Static = 8,
    DeclaredOnly = 16,
    FlattenHierarchy = 32
}

public sealed record DevReflectionOptions(
    DevReflectionMode Mode,
    DevReflectionApprovalPolicy ApprovalPolicy,
    bool IsDevelopment,
    bool IsLoopbackOrStdio,
    TimeSpan HandleTimeToLive,
    TimeSpan InvocationTimeout,
    int MaximumResultBytes)
{
    public static DevReflectionOptions Off { get; } = new(
        DevReflectionMode.Off,
        DevReflectionApprovalPolicy.Deny,
        false,
        true,
        TimeSpan.FromMinutes(5),
        TimeSpan.FromSeconds(10),
        1024 * 1024);

    public void Validate()
    {
        if (!IsDevelopment && Mode != DevReflectionMode.Off)
        {
            throw new InvalidOperationException("Dev Reflection must be Off outside Development.");
        }

        if (!IsLoopbackOrStdio && Mode == DevReflectionMode.Invoke)
        {
            throw new InvalidOperationException("Remote reflection invoke is disabled by default.");
        }

        if (HandleTimeToLive <= TimeSpan.Zero || InvocationTimeout <= TimeSpan.Zero || MaximumResultBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(DevReflectionOptions));
        }
    }
}

public sealed record ReflectionAssemblyInfo(
    string Name,
    Guid ModuleVersionId,
    string LoadContext,
    bool IsCollectible,
    PluginGeneration? Generation,
    string? PluginEntryId);

public sealed record ReflectionTypeInfo(
    string AssemblyName,
    Guid ModuleVersionId,
    string FullName,
    bool IsPublic,
    bool IsAbstract,
    bool IsGeneric);

public sealed record ReflectionMemberInfo(
    string Name,
    string Kind,
    string Signature,
    bool IsPublic,
    bool IsStatic);

public sealed record ReflectionMethodLocator(
    string AssemblyName,
    Guid ModuleVersionId,
    string TypeName,
    string MethodName,
    IReadOnlyList<string> GenericTypeArguments,
    IReadOnlyList<string> ParameterTypeNames,
    ReflectionMemberFlags Flags,
    PluginEntryId? EntryId,
    PluginGeneration? Generation);

public sealed record ReflectionConstructorLocator(
    string AssemblyName,
    Guid ModuleVersionId,
    string TypeName,
    IReadOnlyList<string> ParameterTypeNames,
    ReflectionMemberFlags Flags,
    PluginEntryId? EntryId,
    PluginGeneration? Generation);

public sealed record ReflectionTypeLocator(
    string AssemblyName,
    Guid ModuleVersionId,
    string TypeName,
    PluginEntryId? EntryId,
    PluginGeneration? Generation);

public sealed record DevObjectHandle(
    string Id,
    PluginEntryId? EntryId,
    PluginGeneration? Generation,
    string RuntimeType,
    DateTimeOffset ExpiresAt);

public sealed record ReflectionInvocationResult(
    JsonNode? Value,
    DevObjectHandle? Handle,
    IReadOnlyDictionary<string, JsonNode?> RefOut,
    string? RuntimeType,
    string CorrelationId,
    TimeSpan Duration);
