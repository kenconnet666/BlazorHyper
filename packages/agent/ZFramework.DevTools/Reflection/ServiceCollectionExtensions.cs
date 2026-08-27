using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ZFramework.Observability;

namespace ZFramework.DevReflection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddZFrameworkDevReflection(
        this IServiceCollection services,
        DevReflectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        options.Validate();
        services.AddZFrameworkObservability();
        services.TryAddSingleton(options);
        services.TryAddSingleton<DevObjectHandleRegistry>();
        services.TryAddSingleton<DevReflectionService>();
        return services;
    }
}
