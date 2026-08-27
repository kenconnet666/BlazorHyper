using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using ZFramework.DevReflection;

namespace ZFramework.Mcp;

[McpServerToolType]
public sealed class McpDevReflectionTools
{
    [McpServerTool(Name = "dev_reflect_list_assemblies", ReadOnly = true, Idempotent = true)]
    [Description("Lists loaded assemblies, MVIDs, ALCs, and plugin generations in development.")]
    public static IReadOnlyList<ReflectionAssemblyInfo> ListAssemblies(DevReflectionService reflection) =>
        reflection.ListAssemblies();

    [McpServerTool(Name = "dev_reflect_list_types", ReadOnly = true, Idempotent = true)]
    public static IReadOnlyList<ReflectionTypeInfo> ListTypes(
        string assemblyName,
        Guid moduleVersionId,
        string? namespacePrefix,
        DevReflectionService reflection) =>
        reflection.ListTypes(assemblyName, moduleVersionId, namespacePrefix);

    [McpServerTool(Name = "dev_reflect_list_members", ReadOnly = true, Idempotent = true)]
    public static IReadOnlyList<ReflectionMemberInfo> ListMembers(
        string assemblyName,
        Guid moduleVersionId,
        string typeName,
        ReflectionMemberFlags flags,
        DevReflectionService reflection) =>
        reflection.ListMembers(assemblyName, moduleVersionId, typeName, flags);

    [McpServerTool(Name = "dev_reflect_create_instance", Destructive = true)]
    public static DevObjectHandle CreateInstance(
        ReflectionConstructorLocator locator,
        JsonArray? arguments,
        bool approved,
        DevReflectionService reflection,
        McpControlPlaneOptions options) =>
        reflection.CreateInstance(locator, arguments, approved || options.TrustedLocalApproval);

    [McpServerTool(Name = "dev_reflect_invoke", Destructive = true)]
    public static ValueTask<ReflectionInvocationResult> Invoke(
        ReflectionMethodLocator locator,
        string? instanceHandle,
        JsonArray? arguments,
        bool approved,
        DevReflectionService reflection,
        McpControlPlaneOptions options,
        CancellationToken cancellationToken) =>
        reflection.InvokeAsync(
            locator,
            instanceHandle,
            arguments,
            approved || options.TrustedLocalApproval,
            cancellationToken: cancellationToken);

    [McpServerTool(Name = "dev_reflect_get_property", ReadOnly = true)]
    public static JsonNode? GetProperty(
        string handle,
        string property,
        ReflectionMemberFlags flags,
        DevReflectionService reflection) =>
        reflection.GetProperty(handle, property, flags, approved: true);

    [McpServerTool(Name = "dev_reflect_set_property", Destructive = true)]
    public static void SetProperty(
        string handle,
        string property,
        JsonNode? value,
        ReflectionMemberFlags flags,
        bool approved,
        DevReflectionService reflection,
        McpControlPlaneOptions options) =>
        reflection.SetProperty(
            handle,
            property,
            value,
            flags,
            approved || options.TrustedLocalApproval);

    [McpServerTool(Name = "dev_reflect_release_handle", Destructive = true)]
    public static bool ReleaseHandle(string handle, DevReflectionService reflection) =>
        reflection.ReleaseHandle(handle);
}
