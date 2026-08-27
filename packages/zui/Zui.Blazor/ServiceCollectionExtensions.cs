using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Zui.Css;
using Zui.Reactivity;

namespace Zui.Blazor;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddZuiRuntime(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<CssRegistry>();
        services.TryAddScoped<ReactiveRuntime>();
        services.TryAddScoped<ICssBrowserBridge, CssBrowserBridge>();
        return services;
    }
}
