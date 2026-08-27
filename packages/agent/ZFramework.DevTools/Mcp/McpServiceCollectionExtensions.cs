using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using ZFramework.DevReflection;
using ZFramework.Observability;

namespace ZFramework.Mcp;

public static class McpServiceCollectionExtensions
{
    public static IServiceCollection AddBlazorHyperMcpStdio(
        this IServiceCollection services,
        McpControlPlaneOptions? options = null,
        DevReflectionOptions? reflection = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddZFrameworkObservability();
        services.AddHttpContextAccessor();
        services.AddSingleton(options ?? McpControlPlaneOptions.DevelopmentTrustedLocal);
        IMcpServerBuilder mcp = services.AddMcpServer()
            .WithStdioServerTransport()
            .WithTools<McpControlPlaneTools>()
            .WithResources<McpControlPlaneResources>()
            .WithPrompts<McpDiagnosticPrompts>();
        if (reflection is not null && reflection.Mode != DevReflectionMode.Off)
        {
            services.AddZFrameworkDevReflection(reflection);
            mcp.WithTools<McpDevReflectionTools>();
        }

        return services;
    }

    public static IServiceCollection AddBlazorHyperMcpHttp(
        this IServiceCollection services,
        IHostEnvironment environment,
        McpControlPlaneOptions? options = null,
        DevReflectionOptions? reflection = null,
        bool allowProduction = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(environment);
        if (!environment.IsDevelopment() && !allowProduction)
        {
            throw new InvalidOperationException(
                "HTTP MCP is disabled outside Development unless an explicit production policy is supplied.");
        }

        services.AddZFrameworkObservability();
        services.AddHttpContextAccessor();
        services.AddSingleton(options ?? McpControlPlaneOptions.DevelopmentTrustedLocal);
        IMcpServerBuilder mcp = services.AddMcpServer()
            .WithHttpTransport(http =>
            {
                http.SessionMode = HttpServerSessionMode.Stateless;
            })
            .WithTools<McpControlPlaneTools>()
            .WithResources<McpControlPlaneResources>()
            .WithPrompts<McpDiagnosticPrompts>();
        if (reflection is not null && reflection.Mode != DevReflectionMode.Off)
        {
            services.AddZFrameworkDevReflection(reflection);
            mcp.WithTools<McpDevReflectionTools>();
        }
        return services;
    }

    public static IEndpointConventionBuilder MapBlazorHyperMcp(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/mcp")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapMcp(pattern);
    }
}
