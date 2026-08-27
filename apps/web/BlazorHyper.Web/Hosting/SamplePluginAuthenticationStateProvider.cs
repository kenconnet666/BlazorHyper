using Microsoft.AspNetCore.Components.Authorization;
using System.Security.Claims;
using ZFramework.Plugins;
using ZFramework.Sample.Contracts;

namespace BlazorHyper.Web.Hosting;

internal sealed class SamplePluginAuthenticationStateProvider : AuthenticationStateProvider, IDisposable
{
    private static readonly AuthenticationState Anonymous =
        new(new ClaimsPrincipal(new ClaimsIdentity()));
    private readonly PluginGenerationManager _generations;
    private readonly IDisposable _subscription;

    public SamplePluginAuthenticationStateProvider(PluginGenerationManager generations)
    {
        _generations = generations;
        _subscription = generations.Subscribe(OnSnapshotChangedAsync);
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
        Task.FromResult(Resolve(_generations.Current));

    private ValueTask OnSnapshotChangedAsync(
        PluginRuntimeSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NotifyAuthenticationStateChanged(Task.FromResult(Resolve(snapshot)));
        return ValueTask.CompletedTask;
    }

    private static AuthenticationState Resolve(PluginRuntimeSnapshot snapshot)
    {
        using PluginCapabilityLease<IIdentityContext>? identity = snapshot.Acquire(
            SampleCapabilities.Identity,
            PluginLeaseKind.UiSession,
            "host-authentication-state");
        return identity is null
            ? Anonymous
            : new AuthenticationState(identity.Value.User);
    }

    public void Dispose() => _subscription.Dispose();
}
