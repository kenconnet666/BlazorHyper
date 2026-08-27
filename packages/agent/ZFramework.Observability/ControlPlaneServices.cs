using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Observability;

public sealed class ObservationService
{
    private readonly PluginGenerationManager _generations;
    private readonly TimelineStore _timeline;
    private readonly SystemControlPlaneRegistry _system;

    public ObservationService(
        PluginGenerationManager generations,
        TimelineStore timeline,
        SystemControlPlaneRegistry? system = null)
    {
        _generations = generations;
        _timeline = timeline;
        _system = system ?? new SystemControlPlaneRegistry();
    }

    public async ValueTask<ObservationEnvelope> ReadAsync(
        ControlPlaneId id,
        JsonNode? request,
        ControlPlaneCaller caller,
        CancellationToken cancellationToken = default)
    {
        PluginRuntimeSnapshot snapshot = _generations.Current;
        PluginContribution<ObservationRegistration>? contribution = snapshot.Contributions
            .Get<ObservationRegistration>(ControlPlaneCatalogs.Observations)
            .SingleOrDefault(item => item.Value.Descriptor.Id == id);
        bool hasSystem = _system.TryGetObservation(id, out ObservationRegistration? system);
        if (contribution is not null && hasSystem)
        {
            throw new InvalidOperationException($"Observation '{id}' is registered by both system and plugin.");
        }
        ObservationRegistration registration = contribution?.Value ?? system ??
            throw new KeyNotFoundException($"Observation '{id}' is not registered.");
        PluginOwner? owner = contribution?.Owner;
        ObservationDescriptor descriptor = registration.Descriptor;
        JsonBudget.EnsureWithin(request, descriptor.MaximumRequestBytes, "Observation request");
        EnsureScope(caller, descriptor.RequiredScope);
        string correlation = Guid.NewGuid().ToString("n");
        _timeline.Add("observation", "start", correlation, snapshot.Revision, owner);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(descriptor.Timeout);
        PluginGenerationLease? lease = null;
        if (owner is not null)
        {
            if (!snapshot.Fibers.TryGetValue(owner.EntryId, out PluginFiber? fiber))
            {
                throw new InvalidOperationException("Observation owner is not active.");
            }
            lease = fiber.Leases.Acquire(
                PluginLeaseKind.Resource,
                correlation,
                descriptor.Id.Value);
        }
        JsonNode? response;
        try
        {
            response = await registration.Read(
                request?.DeepClone(),
                new ObservationContext(correlation, owner, timeout.Token));
        }
        finally
        {
            if (lease is not null)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
        (JsonNode? redacted, int removed) = JsonRedactor.Redact(response);
        (JsonNode? bounded, bool truncated) = JsonBudget.Apply(
            redacted,
            descriptor.MaximumResponseBytes);
        _timeline.Add("observation", "complete", correlation, snapshot.Revision, owner);
        return Envelope(
            snapshot,
            bounded,
            truncated,
            new RedactionSummary(removed, descriptor.Classification),
            correlation);
    }

    internal static ObservationEnvelope Envelope(
        PluginRuntimeSnapshot snapshot,
        JsonNode? data,
        bool truncated,
        RedactionSummary redaction,
        string correlation) => new(
        data,
        snapshot.Revision,
        snapshot.Fibers.ToDictionary(
            static pair => pair.Key.Value,
            static pair => pair.Value.Owner.Generation.Value,
            StringComparer.Ordinal),
        0,
        DateTimeOffset.UtcNow,
        truncated,
        null,
        redaction,
        correlation);

    internal static void EnsureScope(ControlPlaneCaller caller, string? required)
    {
        if (required is not null && !caller.Scopes.Contains(required))
        {
            throw new UnauthorizedAccessException($"Scope '{required}' is required.");
        }
    }
}

public sealed record ActionInvocationOptions(
    bool DryRun = false,
    string? IdempotencyKey = null);

public sealed record ActionResult(
    JsonNode? Data,
    string CorrelationId,
    PluginOwner? Owner,
    bool FromIdempotencyCache,
    DateTimeOffset CompletedAt,
    bool Truncated = false);

public sealed class ActionService
{
    private readonly PluginGenerationManager _generations;
    private readonly TimelineStore _timeline;
    private readonly AuditStore _audit;
    private readonly SystemControlPlaneRegistry _system;
    private readonly ConcurrentDictionary<string, CacheEntry> _idempotency = new(StringComparer.Ordinal);

    public ActionService(
        PluginGenerationManager generations,
        TimelineStore timeline,
        AuditStore audit,
        SystemControlPlaneRegistry? system = null)
    {
        _generations = generations;
        _timeline = timeline;
        _audit = audit;
        _system = system ?? new SystemControlPlaneRegistry();
    }

    public async ValueTask<ActionResult> InvokeAsync(
        ControlPlaneId id,
        JsonNode? request,
        ControlPlaneCaller caller,
        ActionInvocationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ActionInvocationOptions invocation = options ?? new ActionInvocationOptions();
        PluginRuntimeSnapshot snapshot = _generations.Current;
        PluginContribution<ActionRegistration>? contribution = snapshot.Contributions
            .Get<ActionRegistration>(ControlPlaneCatalogs.Actions)
            .SingleOrDefault(item => item.Value.Descriptor.Id == id);
        bool hasSystem = _system.TryGetAction(id, out ActionRegistration? system);
        if (contribution is not null && hasSystem)
        {
            throw new InvalidOperationException($"Action '{id}' is registered by both system and plugin.");
        }
        ActionRegistration registration = contribution?.Value ?? system ??
            throw new KeyNotFoundException($"Action '{id}' is not registered.");
        PluginOwner? owner = contribution?.Owner;
        ActionDescriptor descriptor = registration.Descriptor;
        string policyCorrelation = Guid.NewGuid().ToString("n");
        try
        {
            JsonBudget.EnsureWithin(request, descriptor.MaximumRequestBytes, "Action request");
            foreach (string scope in descriptor.RequiredScopes)
            {
                ObservationService.EnsureScope(caller, scope);
            }

            if (descriptor.RequiresApproval && !caller.Approved)
            {
                throw new ActionApprovalRequiredException(id, descriptor.Risk);
            }

            if (invocation.DryRun && !descriptor.SupportsDryRun)
            {
                throw new InvalidOperationException($"Action '{id}' does not support dry-run.");
            }
        }
        catch (Exception exception)
        {
            _audit.Add(
                caller.Subject,
                id.Value,
                descriptor.Risk,
                policyCorrelation,
                false,
                exception.GetType().Name);
            _timeline.Add(
                "action",
                "denied",
                policyCorrelation,
                snapshot.Revision,
                owner);
            throw;
        }

        string? cacheKey = invocation.IdempotencyKey is null
            ? null
            : $"{caller.Subject}|{id.Value}|{invocation.IdempotencyKey}";
        if (cacheKey is not null && _idempotency.TryGetValue(cacheKey, out CacheEntry? cached) &&
            cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Result with { FromIdempotencyCache = true };
        }

        string correlation = Guid.NewGuid().ToString("n");
        _timeline.Add("action", "start", correlation, snapshot.Revision, owner);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(descriptor.Timeout);
        try
        {
            PluginGenerationLease? lease = null;
            if (owner is not null)
            {
                if (!snapshot.Fibers.TryGetValue(owner.EntryId, out PluginFiber? fiber))
                {
                    throw new InvalidOperationException("Action owner is not active.");
                }
                lease = fiber.Leases.Acquire(
                    PluginLeaseKind.ApiRequest,
                    correlation,
                    descriptor.Id.Value);
            }
            JsonNode? response;
            try
            {
                response = await registration.Execute(
                    request?.DeepClone(),
                    new ActionContext(correlation, owner, invocation.DryRun, timeout.Token));
            }
            finally
            {
                if (lease is not null)
                {
                    await lease.DisposeAsync().ConfigureAwait(false);
                }
            }
            (JsonNode? redacted, _) = JsonRedactor.Redact(response);
            (JsonNode? bounded, bool truncated) = JsonBudget.Apply(
                redacted,
                descriptor.MaximumResponseBytes);
            var result = new ActionResult(
                bounded,
                correlation,
                owner,
                false,
                DateTimeOffset.UtcNow,
                truncated);
            if (cacheKey is not null)
            {
                _idempotency[cacheKey] = new CacheEntry(
                    result,
                    DateTimeOffset.UtcNow.AddMinutes(10));
                if (_idempotency.Count > 10_000)
                {
                    foreach (string expired in _idempotency
                                 .Where(static pair => pair.Value.ExpiresAt <= DateTimeOffset.UtcNow)
                                 .Select(static pair => pair.Key))
                    {
                        _idempotency.TryRemove(expired, out _);
                    }
                }
            }

            _audit.Add(caller.Subject, id.Value, descriptor.Risk, correlation, true, null);
            _timeline.Add("action", "complete", correlation, snapshot.Revision, owner);
            return result;
        }
        catch (Exception exception)
        {
            _audit.Add(caller.Subject, id.Value, descriptor.Risk, correlation, false, exception.GetType().Name);
            _timeline.Add("action", "failed", correlation, snapshot.Revision, owner);
            throw;
        }
    }

    private sealed record CacheEntry(ActionResult Result, DateTimeOffset ExpiresAt);
}

public sealed class ActionApprovalRequiredException(ControlPlaneId id, ActionRisk risk)
    : InvalidOperationException($"Action '{id}' with risk '{risk}' requires explicit approval.");

internal static class JsonRedactor
{
    private static readonly HashSet<string> SensitiveNames = new(
        ["password", "token", "access_token", "refresh_token", "authorization", "cookie",
         "connectionstring", "connection_string", "privatekey", "private_key", "secret"],
        StringComparer.OrdinalIgnoreCase);

    public static (JsonNode? Node, int Removed) Redact(JsonNode? node)
    {
        JsonNode? clone = node?.DeepClone();
        int removed = 0;
        Visit(clone, ref removed);
        return (clone, removed);
    }

    private static void Visit(JsonNode? node, ref int removed)
    {
        if (node is JsonObject obj)
        {
            foreach (string key in obj.Select(static pair => pair.Key).ToArray())
            {
                if (SensitiveNames.Contains(key))
                {
                    obj[key] = "[REDACTED]";
                    removed++;
                }
                else
                {
                    Visit(obj[key], ref removed);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                Visit(item, ref removed);
            }
        }
    }
}

internal static class JsonBudget
{
    public static void EnsureWithin(JsonNode? node, int maximumBytes, string description)
    {
        if (maximumBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        }

        if (node is not null && Encoding.UTF8.GetByteCount(node.ToJsonString()) > maximumBytes)
        {
            throw new ArgumentException(
                $"{description} exceeds the {maximumBytes}-byte budget.",
                nameof(node));
        }
    }

    public static (JsonNode? Node, bool Truncated) Apply(JsonNode? node, int maximumBytes)
    {
        if (maximumBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        }

        if (node is null || Encoding.UTF8.GetByteCount(node.ToJsonString()) <= maximumBytes)
        {
            return (node, false);
        }

        return (new JsonObject
        {
            ["truncated"] = true,
            ["reason"] = "response byte budget exceeded",
            ["maximumBytes"] = maximumBytes
        }, true);
    }
}
