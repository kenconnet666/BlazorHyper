using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Observability;

public sealed class ObservationService(
    PluginGenerationManager generations,
    TimelineStore timeline)
{
    public async ValueTask<ObservationEnvelope> ReadAsync(
        ControlPlaneId id,
        JsonNode? request,
        ControlPlaneCaller caller,
        CancellationToken cancellationToken = default)
    {
        PluginRuntimeSnapshot snapshot = generations.Current;
        PluginContribution<ObservationRegistration> contribution = Single(
            snapshot.Contributions.Get<ObservationRegistration>(ControlPlaneCatalogs.Observations),
            id);
        ObservationDescriptor descriptor = contribution.Value.Descriptor;
        EnsureScope(caller, descriptor.RequiredScope);
        string correlation = Guid.NewGuid().ToString("n");
        timeline.Add("observation", "start", correlation, snapshot.Revision, contribution.Owner);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(descriptor.Timeout);
        if (!snapshot.Fibers.TryGetValue(contribution.Owner.EntryId, out PluginFiber? fiber))
        {
            throw new InvalidOperationException("Observation owner is not active.");
        }

        await using PluginGenerationLease lease = fiber.Leases.Acquire(
            PluginLeaseKind.Resource,
            correlation,
            descriptor.Id.Value);
        JsonNode? response = await contribution.Value.Read(
            request?.DeepClone(),
            new ObservationContext(correlation, contribution.Owner, timeout.Token));
        (JsonNode? redacted, int removed) = JsonRedactor.Redact(response);
        (JsonNode? bounded, bool truncated) = JsonBudget.Apply(
            redacted,
            descriptor.MaximumResponseBytes);
        timeline.Add("observation", "complete", correlation, snapshot.Revision, contribution.Owner);
        return Envelope(
            snapshot,
            bounded,
            truncated,
            new RedactionSummary(removed, descriptor.Classification),
            correlation);
    }

    private static PluginContribution<ObservationRegistration> Single(
        IReadOnlyList<PluginContribution<ObservationRegistration>> registrations,
        ControlPlaneId id) => registrations.SingleOrDefault(item => item.Value.Descriptor.Id == id) ??
                              throw new KeyNotFoundException($"Observation '{id}' is not registered.");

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
    PluginOwner Owner,
    bool FromIdempotencyCache,
    DateTimeOffset CompletedAt);

public sealed class ActionService
{
    private readonly PluginGenerationManager _generations;
    private readonly TimelineStore _timeline;
    private readonly AuditStore _audit;
    private readonly ConcurrentDictionary<string, CacheEntry> _idempotency = new(StringComparer.Ordinal);

    public ActionService(
        PluginGenerationManager generations,
        TimelineStore timeline,
        AuditStore audit)
    {
        _generations = generations;
        _timeline = timeline;
        _audit = audit;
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
        PluginContribution<ActionRegistration> contribution = snapshot.Contributions
            .Get<ActionRegistration>(ControlPlaneCatalogs.Actions)
            .SingleOrDefault(item => item.Value.Descriptor.Id == id) ??
            throw new KeyNotFoundException($"Action '{id}' is not registered.");
        ActionDescriptor descriptor = contribution.Value.Descriptor;
        string policyCorrelation = Guid.NewGuid().ToString("n");
        try
        {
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
                contribution.Owner);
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
        _timeline.Add("action", "start", correlation, snapshot.Revision, contribution.Owner);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(descriptor.Timeout);
        try
        {
            if (!snapshot.Fibers.TryGetValue(contribution.Owner.EntryId, out PluginFiber? fiber))
            {
                throw new InvalidOperationException("Action owner is not active.");
            }

            await using PluginGenerationLease lease = fiber.Leases.Acquire(
                PluginLeaseKind.ApiRequest,
                correlation,
                descriptor.Id.Value);
            JsonNode? response = await contribution.Value.Execute(
                request?.DeepClone(),
                new ActionContext(correlation, contribution.Owner, invocation.DryRun, timeout.Token));
            (JsonNode? redacted, _) = JsonRedactor.Redact(response);
            var result = new ActionResult(
                redacted,
                correlation,
                contribution.Owner,
                false,
                DateTimeOffset.UtcNow);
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
            _timeline.Add("action", "complete", correlation, snapshot.Revision, contribution.Owner);
            return result;
        }
        catch (Exception exception)
        {
            _audit.Add(caller.Subject, id.Value, descriptor.Risk, correlation, false, exception.GetType().Name);
            _timeline.Add("action", "failed", correlation, snapshot.Revision, contribution.Owner);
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
