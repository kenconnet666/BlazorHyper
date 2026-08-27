using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ZFramework.Observability;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddZFrameworkObservability(
        this IServiceCollection services,
        int timelineCapacity = 10_000,
        int auditCapacity = 10_000)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(_ => new TimelineStore(timelineCapacity));
        services.TryAddSingleton(_ => new AuditStore(auditCapacity));
        services.TryAddSingleton<SystemControlPlaneRegistry>();
        services.TryAddSingleton<ObservationService>();
        services.TryAddSingleton<ActionService>();
        services.TryAddSingleton<ControlPlaneCatalogService>();
        return services;
    }
}
