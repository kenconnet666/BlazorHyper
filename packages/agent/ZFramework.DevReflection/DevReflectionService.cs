using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZFramework.Abstractions;
using ZFramework.Observability;

namespace ZFramework.DevReflection;

public sealed class DevReflectionService
{
    private readonly DevReflectionOptions _options;
    private readonly DevObjectHandleRegistry _handles;
    private readonly TimelineStore _timeline;
    private readonly AuditStore _audit;
    private readonly JsonSerializerOptions _json = JsonSerializerOptions.Web;

    public DevReflectionService(
        DevReflectionOptions options,
        DevObjectHandleRegistry handles,
        TimelineStore timeline,
        AuditStore audit)
    {
        options.Validate();
        _options = options;
        _handles = handles;
        _timeline = timeline;
        _audit = audit;
    }

    public IReadOnlyList<ReflectionAssemblyInfo> ListAssemblies()
    {
        EnsureInspect();
        return AssemblyLoadContext.All
            .SelectMany(context => context.Assemblies.Select(assembly => ToAssemblyInfo(context, assembly)))
            .OrderBy(static item => item.Name, StringComparer.Ordinal)
            .ThenBy(static item => item.ModuleVersionId)
            .ToArray();
    }

    public IReadOnlyList<ReflectionTypeInfo> ListTypes(
        string assemblyName,
        Guid moduleVersionId,
        string? namespacePrefix = null)
    {
        EnsureInspect();
        Assembly assembly = ResolveAssembly(assemblyName, moduleVersionId, entryId: null, generation: null);
        return GetLoadableTypes(assembly)
            .Where(type => namespacePrefix is null ||
                           (type.Namespace?.StartsWith(namespacePrefix, StringComparison.Ordinal) ?? false))
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .Select(type => new ReflectionTypeInfo(
                assembly.GetName().Name!,
                assembly.ManifestModule.ModuleVersionId,
                type.FullName ?? type.Name,
                type.IsPublic || type.IsNestedPublic,
                type.IsAbstract,
                type.IsGenericTypeDefinition))
            .ToArray();
    }

    public IReadOnlyList<ReflectionMemberInfo> ListMembers(
        string assemblyName,
        Guid moduleVersionId,
        string typeName,
        ReflectionMemberFlags flags)
    {
        EnsureInspect();
        Type type = ResolveType(assemblyName, moduleVersionId, typeName, entryId: null, generation: null);
        BindingFlags binding = ToBindingFlags(flags);
        return type.GetMembers(binding)
            .OrderBy(static member => member.Name, StringComparer.Ordinal)
            .ThenBy(static member => member.MemberType)
            .Select(member => new ReflectionMemberInfo(
                member.Name,
                member.MemberType.ToString(),
                member.ToString() ?? member.Name,
                IsPublic(member),
                IsStatic(member)))
            .ToArray();
    }

    public DevObjectHandle CreateHandle(object value, PluginOwner? owner = null)
    {
        EnsureInspect();
        return _handles.Add(value, owner);
    }

    public bool ReleaseHandle(string id) => _handles.Release(id);

    public async ValueTask<ReflectionInvocationResult> InvokeAsync(
        ReflectionMethodLocator locator,
        string? instanceHandle,
        JsonArray? arguments,
        bool approved,
        string subject = "trusted-local",
        CancellationToken cancellationToken = default)
    {
        EnsureInvoke(approved);
        string correlation = Guid.NewGuid().ToString("n");
        var stopwatch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.InvocationTimeout);
        _timeline.Add("dev-reflection", "invoke-start", correlation, 0);

        try
        {
            Type type = ResolveType(
                locator.AssemblyName,
                locator.ModuleVersionId,
                locator.TypeName,
                locator.EntryId,
                locator.Generation);
            MethodInfo method = ResolveMethod(type, locator);
            if (method.IsGenericMethodDefinition)
            {
                Type[] generic = locator.GenericTypeArguments.Select(ResolveTypeName).ToArray();
                method = method.MakeGenericMethod(generic);
            }

            object? instance = method.IsStatic
                ? null
                : _handles.Get(
                    instanceHandle ?? throw new ArgumentException("Instance handle is required."),
                    locator.EntryId,
                    expectedGeneration: locator.Generation);
            ParameterInfo[] parameters = method.GetParameters();
            object?[] invocationArguments = ConvertArguments(parameters, arguments);
            object? raw;
            try
            {
                raw = method.Invoke(instance, invocationArguments);
            }
            catch (TargetInvocationException exception)
            {
                throw new ReflectionInvocationException(locator, exception.InnerException ?? exception);
            }

            object? value = await AwaitResultAsync(raw, method.ReturnType, timeout.Token).ConfigureAwait(false);
            var refOut = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            for (int index = 0; index < parameters.Length; index++)
            {
                if (parameters[index].ParameterType.IsByRef || parameters[index].IsOut)
                {
                    refOut[parameters[index].Name ?? index.ToString()] = Serialize(invocationArguments[index]);
                }
            }

            DevObjectHandle? handle = value is null || IsScalar(value.GetType())
                ? null
                : _handles.Add(value, ResolveOwner(locator));
            JsonNode? serialized = Serialize(value);
            if (serialized is not null &&
                System.Text.Encoding.UTF8.GetByteCount(serialized.ToJsonString()) > _options.MaximumResultBytes)
            {
                serialized = new JsonObject
                {
                    ["truncated"] = true,
                    ["handle"] = handle?.Id,
                    ["runtimeType"] = value?.GetType().FullName
                };
            }

            _audit.Add(subject, "dev_reflect_invoke", ActionRisk.ArbitraryCodeExecution, correlation, true, null);
            _timeline.Add("dev-reflection", "invoke-complete", correlation, 0, ResolveOwner(locator));
            return new ReflectionInvocationResult(
                serialized,
                handle,
                refOut,
                value?.GetType().FullName,
                correlation,
                stopwatch.Elapsed);
        }
        catch (Exception exception)
        {
            _audit.Add(
                subject,
                "dev_reflect_invoke",
                ActionRisk.ArbitraryCodeExecution,
                correlation,
                false,
                exception.GetType().Name);
            _timeline.Add("dev-reflection", "invoke-failed", correlation, 0);
            throw;
        }
    }

    public JsonNode? GetProperty(
        string handle,
        string property,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        object instance = _handles.Get(handle);
        PropertyInfo info = instance.GetType().GetProperty(property, ToBindingFlags(flags)) ??
                            throw new MissingMemberException(instance.GetType().FullName, property);
        return Serialize(info.GetValue(instance));
    }

    public void SetProperty(
        string handle,
        string property,
        JsonNode? value,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        object instance = _handles.Get(handle);
        PropertyInfo info = instance.GetType().GetProperty(property, ToBindingFlags(flags)) ??
                            throw new MissingMemberException(instance.GetType().FullName, property);
        info.SetValue(instance, ConvertNode(value, info.PropertyType));
    }

    public DevObjectHandle CreateInstance(
        ReflectionConstructorLocator locator,
        JsonArray? arguments,
        bool approved)
    {
        EnsureInvoke(approved);
        Type type = ResolveType(
            locator.AssemblyName,
            locator.ModuleVersionId,
            locator.TypeName,
            locator.EntryId,
            locator.Generation);
        ConstructorInfo[] constructors = type.GetConstructors(ToBindingFlags(locator.Flags))
            .Where(constructor => constructor.GetParameters()
                .Select(parameter =>
                {
                    Type parameterType = parameter.ParameterType.IsByRef
                        ? parameter.ParameterType.GetElementType()!
                        : parameter.ParameterType;
                    return parameterType.FullName ?? parameterType.Name;
                })
                .SequenceEqual(locator.ParameterTypeNames, StringComparer.Ordinal))
            .ToArray();
        if (constructors.Length != 1)
        {
            throw new AmbiguousMatchException(
                $"Constructor locator resolved to {constructors.Length} constructors for '{locator.TypeName}'.");
        }

        object instance = constructors[0].Invoke(ConvertArguments(constructors[0].GetParameters(), arguments));
        return _handles.Add(instance, ResolveOwner(locator.EntryId, locator.Generation));
    }

    public JsonNode? GetField(
        string handle,
        string field,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        object instance = _handles.Get(handle);
        FieldInfo info = instance.GetType().GetField(field, ToBindingFlags(flags)) ??
                         throw new MissingFieldException(instance.GetType().FullName, field);
        return Serialize(info.GetValue(instance));
    }

    public void SetField(
        string handle,
        string field,
        JsonNode? value,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        object instance = _handles.Get(handle);
        FieldInfo info = instance.GetType().GetField(field, ToBindingFlags(flags)) ??
                         throw new MissingFieldException(instance.GetType().FullName, field);
        info.SetValue(instance, ConvertNode(value, info.FieldType));
    }

    public JsonNode? GetStaticProperty(
        ReflectionTypeLocator locator,
        string property,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        Type type = ResolveType(
            locator.AssemblyName,
            locator.ModuleVersionId,
            locator.TypeName,
            locator.EntryId,
            locator.Generation);
        PropertyInfo info = type.GetProperty(property, ToBindingFlags(flags) | BindingFlags.Static) ??
                            throw new MissingMemberException(type.FullName, property);
        return Serialize(info.GetValue(null));
    }

    public void SetStaticProperty(
        ReflectionTypeLocator locator,
        string property,
        JsonNode? value,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        Type type = ResolveType(
            locator.AssemblyName,
            locator.ModuleVersionId,
            locator.TypeName,
            locator.EntryId,
            locator.Generation);
        PropertyInfo info = type.GetProperty(property, ToBindingFlags(flags) | BindingFlags.Static) ??
                            throw new MissingMemberException(type.FullName, property);
        info.SetValue(null, ConvertNode(value, info.PropertyType));
    }

    public JsonNode? GetStaticField(
        ReflectionTypeLocator locator,
        string field,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        Type type = ResolveType(
            locator.AssemblyName,
            locator.ModuleVersionId,
            locator.TypeName,
            locator.EntryId,
            locator.Generation);
        FieldInfo info = type.GetField(field, ToBindingFlags(flags) | BindingFlags.Static) ??
                         throw new MissingFieldException(type.FullName, field);
        return Serialize(info.GetValue(null));
    }

    public void SetStaticField(
        ReflectionTypeLocator locator,
        string field,
        JsonNode? value,
        ReflectionMemberFlags flags,
        bool approved)
    {
        EnsureInvoke(approved);
        Type type = ResolveType(
            locator.AssemblyName,
            locator.ModuleVersionId,
            locator.TypeName,
            locator.EntryId,
            locator.Generation);
        FieldInfo info = type.GetField(field, ToBindingFlags(flags) | BindingFlags.Static) ??
                         throw new MissingFieldException(type.FullName, field);
        info.SetValue(null, ConvertNode(value, info.FieldType));
    }

    public async ValueTask<JsonArray> ReadAsyncEnumerableAsync(
        string handle,
        int maximumItems,
        CancellationToken cancellationToken = default)
    {
        EnsureInspect();
        if (maximumItems is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumItems));
        }

        object enumerable = _handles.Get(handle);
        MethodInfo getEnumerator = enumerable.GetType().GetMethod(
            "GetAsyncEnumerator",
            BindingFlags.Public | BindingFlags.Instance) ??
            throw new InvalidOperationException("Handle does not expose IAsyncEnumerable<T>.");
        object enumerator = getEnumerator.GetParameters().Length == 1
            ? getEnumerator.Invoke(enumerable, [cancellationToken])!
            : getEnumerator.Invoke(enumerable, null)!;
        MethodInfo moveNext = enumerator.GetType().GetMethod("MoveNextAsync")!;
        PropertyInfo current = enumerator.GetType().GetProperty("Current")!;
        var result = new JsonArray();
        try
        {
            while (result.Count < maximumItems)
            {
                object? pending = moveNext.Invoke(enumerator, null);
                object? moved = await AwaitResultAsync(
                    pending,
                    moveNext.ReturnType,
                    cancellationToken).ConfigureAwait(false);
                if (moved is not true)
                {
                    break;
                }

                result.Add(Serialize(current.GetValue(enumerator)));
            }
        }
        finally
        {
            if (enumerator is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync().ConfigureAwait(false);
            }
        }

        return result;
    }

    private object?[] ConvertArguments(ParameterInfo[] parameters, JsonArray? arguments)
    {
        JsonArray supplied = arguments ?? [];
        if (supplied.Count > parameters.Length)
        {
            throw new ArgumentException("Too many reflection arguments.", nameof(arguments));
        }

        var result = new object?[parameters.Length];
        for (int index = 0; index < parameters.Length; index++)
        {
            ParameterInfo parameter = parameters[index];
            Type target = parameter.ParameterType.IsByRef
                ? parameter.ParameterType.GetElementType()!
                : parameter.ParameterType;
            if (parameter.IsOut)
            {
                result[index] = target.IsValueType ? Activator.CreateInstance(target) : null;
            }
            else if (index < supplied.Count)
            {
                result[index] = ConvertNode(supplied[index], target);
            }
            else if (parameter.HasDefaultValue)
            {
                result[index] = parameter.DefaultValue;
            }
            else
            {
                throw new ArgumentException($"Missing argument '{parameter.Name}'.", nameof(arguments));
            }
        }

        return result;
    }

    private object? ConvertNode(JsonNode? node, Type target)
    {
        if (node is JsonObject obj && obj["$handle"]?.GetValue<string>() is string handle)
        {
            object value = _handles.Get(handle);
            return target.IsInstanceOfType(value)
                ? value
                : throw new InvalidCastException($"Handle '{handle}' is not assignable to '{target}'.");
        }

        return node is null ? null : node.Deserialize(target, _json);
    }

    private JsonNode? Serialize(object? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.SerializeToNode(value, value.GetType(), _json);
        }
        catch (NotSupportedException)
        {
            return new JsonObject
            {
                ["runtimeType"] = value.GetType().FullName,
                ["serialization"] = "unsupported"
            };
        }
    }

    private static async ValueTask<object?> AwaitResultAsync(
        object? result,
        Type returnType,
        CancellationToken cancellationToken)
    {
        if (result is Task task)
        {
            await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return returnType.IsGenericType ? returnType.GetProperty("Result")?.GetValue(task) : null;
        }

        if (returnType == typeof(ValueTask) && result is ValueTask valueTask)
        {
            await valueTask.AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            Task valueTaskResult = (Task)returnType.GetMethod("AsTask")!.Invoke(result, null)!;
            await valueTaskResult.WaitAsync(cancellationToken).ConfigureAwait(false);
            return valueTaskResult.GetType().GetProperty("Result")?.GetValue(valueTaskResult);
        }

        return result;
    }

    private MethodInfo ResolveMethod(Type type, ReflectionMethodLocator locator)
    {
        MethodInfo[] matches = type.GetMethods(ToBindingFlags(locator.Flags))
            .Where(method => string.Equals(method.Name, locator.MethodName, StringComparison.Ordinal))
            .Where(method => method.GetGenericArguments().Length == locator.GenericTypeArguments.Count)
            .Where(method => ParameterNames(method).SequenceEqual(locator.ParameterTypeNames, StringComparer.Ordinal))
            .ToArray();
        return matches.Length == 1
            ? matches[0]
            : throw new AmbiguousMatchException(
                $"Method locator resolved to {matches.Length} members: {locator.TypeName}.{locator.MethodName}.");
    }

    private static IEnumerable<string> ParameterNames(MethodInfo method) => method.GetParameters()
        .Select(parameter =>
        {
            Type type = parameter.ParameterType.IsByRef
                ? parameter.ParameterType.GetElementType()!
                : parameter.ParameterType;
            return type.FullName ?? type.Name;
        });

    private Type ResolveType(
        string assemblyName,
        Guid mvid,
        string typeName,
        PluginEntryId? entryId,
        PluginGeneration? generation)
    {
        Assembly assembly = ResolveAssembly(assemblyName, mvid, entryId, generation);
        return assembly.GetType(typeName, throwOnError: true, ignoreCase: false)!;
    }

    private Assembly ResolveAssembly(
        string assemblyName,
        Guid mvid,
        PluginEntryId? entryId,
        PluginGeneration? generation)
    {
        Assembly[] matches = AssemblyLoadContext.All
            .SelectMany(static context => context.Assemblies)
            .Where(assembly => string.Equals(assembly.GetName().Name, assemblyName, StringComparison.Ordinal))
            .Where(assembly => assembly.ManifestModule.ModuleVersionId == mvid)
            .Where(assembly =>
            {
                PluginOwner? owner = ParseOwner(AssemblyLoadContext.GetLoadContext(assembly)?.Name);
                return (entryId is null || owner?.EntryId == entryId) &&
                       (generation is null || owner?.Generation == generation);
            })
            .ToArray();
        return matches.Length == 1
            ? matches[0]
            : throw new InvalidOperationException(
                $"Assembly locator '{assemblyName}/{mvid}' resolved to {matches.Length} assemblies.");
    }

    private static Type ResolveTypeName(string name) =>
        Type.GetType(name, throwOnError: false, ignoreCase: false) ??
        AssemblyLoadContext.All.SelectMany(static context => context.Assemblies)
            .Select(assembly => assembly.GetType(name, throwOnError: false, ignoreCase: false))
            .FirstOrDefault(static type => type is not null) ??
        throw new TypeLoadException(name);

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(static type => type is not null).Select(static type => type!);
        }
    }

    private static ReflectionAssemblyInfo ToAssemblyInfo(AssemblyLoadContext context, Assembly assembly)
    {
        PluginOwner? owner = ParseOwner(context.Name);
        return new ReflectionAssemblyInfo(
            assembly.GetName().Name ?? string.Empty,
            assembly.ManifestModule.ModuleVersionId,
            context.Name ?? "Default",
            context.IsCollectible,
            owner?.Generation,
            owner?.EntryId.Value);
    }

    private static PluginOwner? ParseOwner(string? name)
    {
        if (name is null || !name.StartsWith("BlazorHyper.Plugin:", StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = name.Split(':');
        return parts.Length >= 4 &&
               long.TryParse(parts[2], out long generation) &&
               Guid.TryParseExact(parts[3], "n", out Guid fiber)
            ? new PluginOwner(
                new PluginEntryId(parts[1]),
                new PluginGeneration(generation),
                new FiberId(fiber))
            : null;
    }

    private static PluginOwner? ResolveOwner(ReflectionMethodLocator locator) =>
        ResolveOwner(locator.EntryId, locator.Generation);

    private static PluginOwner? ResolveOwner(
        PluginEntryId? entryId,
        PluginGeneration? generation) => AssemblyLoadContext.All
        .Select(context => ParseOwner(context.Name))
        .FirstOrDefault(owner =>
            owner is not null &&
            (entryId is null || owner.EntryId == entryId) &&
            (generation is null || owner.Generation == generation));

    private static BindingFlags ToBindingFlags(ReflectionMemberFlags flags)
    {
        BindingFlags result = 0;
        if (flags.HasFlag(ReflectionMemberFlags.Public)) result |= BindingFlags.Public;
        if (flags.HasFlag(ReflectionMemberFlags.NonPublic)) result |= BindingFlags.NonPublic;
        if (flags.HasFlag(ReflectionMemberFlags.Instance)) result |= BindingFlags.Instance;
        if (flags.HasFlag(ReflectionMemberFlags.Static)) result |= BindingFlags.Static;
        if (flags.HasFlag(ReflectionMemberFlags.DeclaredOnly)) result |= BindingFlags.DeclaredOnly;
        if (flags.HasFlag(ReflectionMemberFlags.FlattenHierarchy)) result |= BindingFlags.FlattenHierarchy;
        return result;
    }

    private static bool IsPublic(MemberInfo member) => member switch
    {
        MethodBase method => method.IsPublic,
        PropertyInfo property => property.GetMethod?.IsPublic == true || property.SetMethod?.IsPublic == true,
        FieldInfo field => field.IsPublic,
        _ => false
    };

    private static bool IsStatic(MemberInfo member) => member switch
    {
        MethodBase method => method.IsStatic,
        PropertyInfo property => property.GetMethod?.IsStatic == true || property.SetMethod?.IsStatic == true,
        FieldInfo field => field.IsStatic,
        _ => false
    };

    private static bool IsScalar(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) ||
        type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset);

    private void EnsureInspect()
    {
        if (_options.Mode < DevReflectionMode.Inspect)
        {
            throw new InvalidOperationException("Dev Reflection inspect mode is not enabled.");
        }
    }

    private void EnsureInvoke(bool approved)
    {
        if (_options.Mode != DevReflectionMode.Invoke || _options.ApprovalPolicy == DevReflectionApprovalPolicy.Deny)
        {
            throw new InvalidOperationException("Dev Reflection invoke mode is not enabled.");
        }

        if (_options.ApprovalPolicy == DevReflectionApprovalPolicy.Ask && !approved)
        {
            throw new InvalidOperationException("Dev Reflection invocation requires approval.");
        }
    }
}

public sealed class ReflectionInvocationException(
    ReflectionMethodLocator locator,
    Exception cause)
    : Exception(
        $"Reflection invocation failed for '{locator.TypeName}.{locator.MethodName}': {cause.Message}",
        cause);
