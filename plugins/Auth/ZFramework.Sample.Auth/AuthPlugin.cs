using System.Security.Claims;
using ZFramework.Abstractions;
using ZFramework.Sample.Contracts;

[assembly: PluginDefinition(
    "z.sample.auth",
    "0.1.0",
    "[0.1.0,0.2.0)",
    typeof(ZFramework.Sample.Auth.AuthPlugin),
    PluginGrade.LivePlugin)]
[assembly: PluginProvidesCapability("sample.identity", typeof(IIdentityContext))]

namespace ZFramework.Sample.Auth;

public sealed class AuthPlugin : IPlugin
{
    public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        string name = context.Entry.Configuration["displayName"]?.GetValue<string>() ?? "Demo Administrator";
        string[] permissions = context.Entry.Configuration["permissions"] is { } node
            ? node.AsArray().Select(static value => value?.GetValue<string>() ?? string.Empty)
                .Where(static value => value.Length != 0).ToArray()
            : ["crm.read", "crm.write", "approval.read"];
        var claims = new List<Claim> { new(ClaimTypes.Name, name), new(ClaimTypes.Role, "admin") };
        claims.AddRange(permissions.Select(static permission => new Claim("permission", permission)));
        context.Provide(
            SampleCapabilities.Identity,
            new DemoIdentityContext(new ClaimsPrincipal(new ClaimsIdentity(claims, "sample-auth"))));
        return ValueTask.CompletedTask;
    }

    private sealed record DemoIdentityContext(ClaimsPrincipal User) : IIdentityContext;
}
