namespace ZFramework.Abstractions;

public interface IPlugin
{
    ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken);

    ValueTask StartAsync(IPluginContext context, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    ValueTask<PluginHealth> ProbeAsync(
        IPluginContext context,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(PluginHealth.Healthy());

    ValueTask<PluginHotState?> CaptureHotStateAsync(
        IPluginContext context,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult<PluginHotState?>(null);

    ValueTask RestoreHotStateAsync(
        IPluginContext context,
        PluginHotState state,
        CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}

public interface IPluginContext
{
    PluginOwner Owner { get; }
    PluginProfileEntry Entry { get; }
    IEffectScope Effects { get; }
    IPluginContributionWriter Contributions { get; }

    EffectRegistration Provide<TContract>(
        Capability<TContract> capability,
        TContract value)
        where TContract : class;

    TContract Require<TContract>(Capability<TContract> capability)
        where TContract : class;

    TContract? Get<TContract>(Capability<TContract> capability)
        where TContract : class;
}

public interface IEffectScope : IAsyncDisposable
{
    PluginOwner Owner { get; }
    EffectRegistration Add(
        string kind,
        Func<CancellationToken, ValueTask> undo);
    IEffectScope CreateChild(string name);
}

public abstract class EffectRegistration : IAsyncDisposable
{
    public abstract EffectId Id { get; }
    public abstract PluginOwner Owner { get; }
    public abstract string Kind { get; }
    public abstract ValueTask DisposeAsync();
}

public sealed record PluginHealth(bool IsHealthy, string? Reason)
{
    public static PluginHealth Healthy() => new(true, null);
    public static PluginHealth Unhealthy(string reason) =>
        new(false, !string.IsNullOrWhiteSpace(reason)
            ? reason
            : throw new ArgumentException("An unhealthy probe requires a reason.", nameof(reason)));
}

public sealed record PluginHotState(string SchemaVersion, System.Text.Json.Nodes.JsonObject Data)
{
    public PluginHotState DeepCopy() =>
        new(
            SchemaVersion,
            Data.DeepClone().AsObject());
}
