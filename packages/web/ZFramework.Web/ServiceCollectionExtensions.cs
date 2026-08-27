using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddZFrameworkWeb(
        this IServiceCollection services,
        SemanticVersion hostApi)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(_ => new PluginGenerationManager(hostApi));
        services.TryAddSingleton<IPluginAuthorizationService, ClaimsPluginAuthorizationService>();
        return services;
    }
}
