using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZFramework.Abstractions;

namespace ZFramework.Observability;

public static class PluginControlPlaneExtensions
{
    public static EffectRegistration AddObservation<TRequest, TResponse>(
        this IPluginContext context,
        ObservationDescriptor descriptor,
        Func<TRequest, ObservationContext, ValueTask<TResponse>> read,
        JsonSerializerOptions? json = null)
    {
        ValidateStableContract<TRequest>();
        ValidateStableContract<TResponse>();
        ArgumentNullException.ThrowIfNull(read);
        JsonSerializerOptions options = json ?? JsonSerializerOptions.Web;
        return context.Contributions.Add(
            ControlPlaneCatalogs.Observations,
            new ContributionId(descriptor.Id.Value),
            new ObservationRegistration(
                descriptor,
                async (node, invocation) =>
                {
                    TRequest request = node is null
                        ? default!
                        : node.Deserialize<TRequest>(options)!;
                    TResponse response = await read(request, invocation).ConfigureAwait(false);
                    return JsonSerializer.SerializeToNode(response, options);
                }));
    }

    public static EffectRegistration AddAction<TRequest, TResponse>(
        this IPluginContext context,
        ActionDescriptor descriptor,
        Func<TRequest, ActionContext, ValueTask<TResponse>> execute,
        JsonSerializerOptions? json = null)
    {
        ValidateStableContract<TRequest>();
        ValidateStableContract<TResponse>();
        ArgumentNullException.ThrowIfNull(execute);
        JsonSerializerOptions options = json ?? JsonSerializerOptions.Web;
        return context.Contributions.Add(
            ControlPlaneCatalogs.Actions,
            new ContributionId(descriptor.Id.Value),
            new ActionRegistration(
                descriptor,
                async (node, invocation) =>
                {
                    TRequest request = node is null
                        ? default!
                        : node.Deserialize<TRequest>(options)!;
                    TResponse response = await execute(request, invocation).ConfigureAwait(false);
                    return JsonSerializer.SerializeToNode(response, options);
                }));
    }

    public static EffectRegistration AddInspector(
        this IPluginContext context,
        InspectorDescriptor descriptor) =>
        context.Contributions.Add(
            ControlPlaneCatalogs.Inspectors,
            new ContributionId(descriptor.Id.Value),
            descriptor);

    public static EffectRegistration AddCommand(
        this IPluginContext context,
        CommandDescriptor descriptor) =>
        context.Contributions.Add(
            ControlPlaneCatalogs.Commands,
            new ContributionId(descriptor.Id.Value),
            descriptor);

    private static void ValidateStableContract<T>()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(T).Assembly)?.IsCollectible == true)
        {
            throw new InvalidOperationException(
                $"Control-plane wire type '{typeof(T)}' belongs to a collectible plugin assembly.");
        }
    }
}
