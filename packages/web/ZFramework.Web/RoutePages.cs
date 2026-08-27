using Zui.Blazor;
using Zui.Reactivity;

namespace ZFramework.Web;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ZRouteAttribute : Attribute
{
    public ZRouteAttribute(string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        if (!pattern.StartsWith('/', StringComparison.Ordinal))
        {
            throw new ArgumentException("Route patterns must start with '/'.", nameof(pattern));
        }

        Pattern = pattern;
    }

    public string Pattern { get; }
    public string? Title { get; init; }
}

public interface IZRoutePage<TState>
    where TState : ReactiveObject
{
    TState CreateState(ZRoutePageContext context);
    void Compose(Ui ui, TState state);
}

public sealed record ZRoutePageContext(
    Uri Location,
    Uri BaseUri,
    CancellationToken CancellationToken);
