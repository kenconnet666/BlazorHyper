using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Zui.Blazor;
using Zui.Css;

namespace ZFramework.Web;

public sealed class CspNonceState
{
    internal static object HttpContextItemKey { get; } = new();

    public string? Nonce { get; internal set; }
}

internal sealed class WebZuiRenderOptionsProvider(
    IHostEnvironment environment,
    CspNonceState nonceState,
    IHttpContextAccessor httpContextAccessor) : IZuiRenderOptionsProvider
{
    public ZuiRenderOptions GetOptions(
        string? pluginEntry = null,
        long? pluginGeneration = null,
        string? page = null)
    {
        if (environment.IsDevelopment())
        {
            return ZuiRenderOptions.Development with
            {
                PluginEntry = pluginEntry,
                PluginGeneration = pluginGeneration,
                Page = page
            };
        }

        string nonce = nonceState.Nonce ??
            httpContextAccessor.HttpContext?.Items[CspNonceState.HttpContextItemKey] as string ??
            throw new InvalidOperationException(
                "Production runtime CSS requires the security middleware CSP nonce.");
        return new ZuiRenderOptions(
            IncludeDiagnosticMarkers: false,
            Css: new CssBuildOptions(CssLayer.Instance, CssCspMode.Strict, 32),
            StyleNonce: nonce,
            PluginEntry: pluginEntry,
            PluginGeneration: pluginGeneration,
            Page: page);
    }
}

public static class WebSecurityExtensions
{
    public static IServiceCollection AddBlazorHyperWebSecurity(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpContextAccessor();
        services.TryAddScoped<CspNonceState>();
        services.Replace(
            ServiceDescriptor.Scoped<IZuiRenderOptionsProvider, WebZuiRenderOptionsProvider>());
        return services;
    }

    public static IApplicationBuilder UseBlazorHyperSecurityHeaders(
        this IApplicationBuilder app,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsDevelopment())
        {
            return app;
        }

        return app.Use(async (context, next) =>
        {
            string nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            context.RequestServices.GetRequiredService<CspNonceState>().Nonce = nonce;
            context.Items[CspNonceState.HttpContextItemKey] = nonce;
            ApplyHeaders(context.Response.Headers, nonce);
            context.Response.OnStarting(() =>
            {
                ApplyHeaders(context.Response.Headers, nonce);
                return Task.CompletedTask;
            });
            await next(context).ConfigureAwait(false);
        });
    }

    private static void ApplyHeaders(IHeaderDictionary headers, string nonce)
    {
        headers.ContentSecurityPolicy =
            "default-src 'self'; " +
            "base-uri 'self'; object-src 'none'; frame-ancestors 'none'; form-action 'self'; " +
            "img-src 'self' data:; font-src 'self'; " +
            $"style-src 'self' 'nonce-{nonce}'; script-src 'self' 'nonce-{nonce}'; " +
            "connect-src 'self'";
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    }
}
