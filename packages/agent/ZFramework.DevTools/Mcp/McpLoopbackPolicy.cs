using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace ZFramework.Mcp;

public static class McpLoopbackPolicyExtensions
{
    public static IApplicationBuilder UseBlazorHyperMcpLoopbackPolicy(
        this IApplicationBuilder app,
        string path = "/mcp")
    {
        ArgumentNullException.ThrowIfNull(app);
        var prefix = new PathString(path);
        return app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments(prefix))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            if (!IsLoopback(context.Connection.RemoteIpAddress) ||
                !HasAllowedOrigin(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context).ConfigureAwait(false);
        });
    }

    private static bool IsLoopback(IPAddress? address) =>
        address is not null &&
        (IPAddress.IsLoopback(address) ||
         address.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(address.MapToIPv4()));

    private static bool HasAllowedOrigin(HttpRequest request)
    {
        StringValues values = request.Headers.Origin;
        if (values.Count == 0) return true;
        if (values.Count != 1 ||
            !Uri.TryCreate(values[0], UriKind.Absolute, out Uri? origin) ||
            origin.UserInfo.Length != 0 ||
            origin.AbsolutePath != "/" ||
            origin.Query.Length != 0 ||
            origin.Fragment.Length != 0)
        {
            return false;
        }

        int requestPort = request.Host.Port ?? DefaultPort(request.Scheme);
        int originPort = origin.IsDefaultPort ? DefaultPort(origin.Scheme) : origin.Port;
        return string.Equals(origin.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(origin.IdnHost, request.Host.Host, StringComparison.OrdinalIgnoreCase) &&
               originPort == requestPort;
    }

    private static int DefaultPort(string scheme) => scheme.ToLowerInvariant() switch
    {
        "http" => 80,
        "https" => 443,
        _ => -1
    };
}
