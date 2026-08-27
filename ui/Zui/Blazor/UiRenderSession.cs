using Zui.Css;
using Zui.Behaviors;
using Zui.Reactivity;

namespace Zui.Blazor;

public sealed record ZuiRenderOptions(
    bool IncludeDiagnosticMarkers,
    CssBuildOptions Css,
    string? StyleNonce = null,
    string? PluginEntry = null,
    long? PluginGeneration = null,
    string? Page = null)
{
    public static ZuiRenderOptions Development { get; } =
        new(true, CssBuildOptions.Default);

    public static ZuiRenderOptions Production { get; } =
        new(false, CssBuildOptions.Default);
}

public interface IZuiRenderOptionsProvider
{
    ZuiRenderOptions GetOptions(
        string? pluginEntry = null,
        long? pluginGeneration = null,
        string? page = null);
}

public sealed class DefaultZuiRenderOptionsProvider : IZuiRenderOptionsProvider
{
    public ZuiRenderOptions GetOptions(
        string? pluginEntry = null,
        long? pluginGeneration = null,
        string? page = null) => ZuiRenderOptions.Development with
    {
        PluginEntry = pluginEntry,
        PluginGeneration = pluginGeneration,
        Page = page
    };
}

public sealed class UiRenderSession : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CssNodeBinding> _cssBindings =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<ZBehaviorAttachment>> _behaviorBindings =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenBehaviorNodes = new(StringComparer.Ordinal);
    private bool _rendering;
    private int _disposed;

    public UiRenderSession(
        CssRegistry cssRegistry,
        ReactiveRuntime reactiveRuntime,
        ICssBrowserBridge cssBrowserBridge,
        IBehaviorBrowserBridge behaviorBrowserBridge,
        ZBehaviorRegistry behaviorRegistry,
        Func<Func<ValueTask>, ValueTask> dispatch,
        ZuiRenderOptions? options = null,
        string? id = null)
    {
        CssRegistry = cssRegistry ?? throw new ArgumentNullException(nameof(cssRegistry));
        ReactiveRuntime = reactiveRuntime ?? throw new ArgumentNullException(nameof(reactiveRuntime));
        CssBrowserBridge = cssBrowserBridge ?? throw new ArgumentNullException(nameof(cssBrowserBridge));
        BehaviorBrowserBridge = behaviorBrowserBridge ?? throw new ArgumentNullException(nameof(behaviorBrowserBridge));
        BehaviorRegistry = behaviorRegistry ?? throw new ArgumentNullException(nameof(behaviorRegistry));
        Dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        Options = options ?? ZuiRenderOptions.Development;
        Id = id ?? Guid.NewGuid().ToString("n");
    }

    public string Id { get; }
    public CssRegistry CssRegistry { get; }
    public ReactiveRuntime ReactiveRuntime { get; }
    public ICssBrowserBridge CssBrowserBridge { get; }
    public IBehaviorBrowserBridge BehaviorBrowserBridge { get; }
    public ZBehaviorRegistry BehaviorRegistry { get; }
    public Func<Func<ValueTask>, ValueTask> Dispatch { get; }
    public ZuiRenderOptions Options { get; }

    public void BeginRender()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        lock (_gate)
        {
            if (_rendering)
            {
                throw new InvalidOperationException("A UI render session cannot render concurrently.");
            }

            _rendering = true;
            _seenNodes.Clear();
            _seenBehaviorNodes.Clear();
        }
    }

    public void EndRender()
    {
        List<CssNodeBinding> retired = [];
        lock (_gate)
        {
            if (!_rendering)
            {
                throw new InvalidOperationException("No UI render is active.");
            }

            foreach ((string node, CssNodeBinding binding) in _cssBindings.ToArray())
            {
                if (_seenNodes.Contains(node))
                {
                    continue;
                }

                _cssBindings.Remove(node);
                retired.Add(binding);
            }

            foreach (string node in _behaviorBindings.Keys.ToArray())
            {
                if (!_seenBehaviorNodes.Contains(node)) _behaviorBindings.Remove(node);
            }

            _rendering = false;
        }

        foreach (CssNodeBinding binding in retired)
        {
            binding.Retire(removeBrowserState: true);
        }
    }

    internal CssNodeBinding SetCss(string nodeId, CssProgram program)
    {
        CssNodeBinding? previous;
        CssTemplateLease template = CssRegistry.Acquire(program);
        CssNodeBinding current = CssNodeBinding.Create(
            template,
            ReactiveRuntime,
            CssBrowserBridge,
            Dispatch,
            Id,
            nodeId);
        lock (_gate)
        {
            EnsureRendering();
            _seenNodes.Add(nodeId);
            _cssBindings.TryGetValue(nodeId, out previous);
            _cssBindings[nodeId] = current;
        }

        previous?.Retire(removeBrowserState: false);
        return current;
    }

    public void ClearCss(string nodeId)
    {
        CssNodeBinding? previous;
        lock (_gate)
        {
            EnsureRendering();
            _seenNodes.Add(nodeId);
            _cssBindings.Remove(nodeId, out previous);
        }

        previous?.Retire(removeBrowserState: true);
    }

    internal void SetBehaviors(string nodeId, IReadOnlyList<ZBehaviorAttachment> behaviors)
    {
        lock (_gate)
        {
            EnsureRendering();
            _seenBehaviorNodes.Add(nodeId);
            _behaviorBindings[nodeId] = behaviors;
        }
    }

    internal void ClearBehaviors(string nodeId)
    {
        lock (_gate)
        {
            EnsureRendering();
            _seenBehaviorNodes.Add(nodeId);
            _behaviorBindings.Remove(nodeId);
        }
    }

    public async ValueTask InvokeEventAsync(Func<ValueTask> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        using ReactiveTransaction transaction = ReactiveRuntime.BeginTransaction("dom-event");
        try
        {
            await handler().ConfigureAwait(false);
        }
        finally
        {
            transaction.Dispose();
            await ReactiveRuntime.FlushAsync().ConfigureAwait(false);
        }
    }

    public string GetStylesheet()
    {
        CssNodeBinding[] bindings;
        lock (_gate)
        {
            bindings = [.. _cssBindings.Values];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var css = new System.Text.StringBuilder();
        foreach (CssNodeBinding binding in bindings)
        {
            if (seen.Add(binding.Template.Program.StructuralHash))
            {
                css.Append(binding.Template.Stylesheet);
            }
        }

        if (Options.Css.CspMode == CssCspMode.Strict)
        {
            css.Append("@layer zui.instance{");
            foreach (CssNodeBinding binding in bindings)
            {
                IReadOnlyDictionary<string, string> variables = binding.Variables;
                if (variables.Count == 0)
                {
                    continue;
                }

                css.Append("[data-zui-session=\"")
                    .Append(Id)
                    .Append("\"][data-zui-style=\"")
                    .Append(binding.NodeId)
                    .Append("\"]{");
                foreach ((string name, string value) in variables)
                {
                    css.Append(name).Append(':').Append(value).Append(';');
                }

                css.Append('}');
            }

            css.Append('}');
        }

        return css.ToString();
    }

    public async ValueTask SyncBrowserAsync(CancellationToken cancellationToken = default)
    {
        CssNodeBinding[] bindings;
        KeyValuePair<string, IReadOnlyList<ZBehaviorAttachment>>[] behaviorBindings;
        lock (_gate)
        {
            bindings = [.. _cssBindings.Values];
            behaviorBindings = [.. _behaviorBindings];
        }

        foreach (CssNodeBinding binding in bindings)
        {
            IReadOnlyDictionary<string, string> variables = binding.Variables;
            if (variables.Count == 0)
            {
                continue;
            }

            await CssBrowserBridge.QueueVariablesAsync(
                    Id,
                    binding.NodeId,
                    binding.Mode,
                    variables,
                    cancellationToken)
                .ConfigureAwait(false);
        }


        ZBehaviorNodeSnapshot[] nodes = behaviorBindings.Select(pair =>
            new ZBehaviorNodeSnapshot(
                pair.Key,
                pair.Value.Select(attachment =>
                {
                    ZBehaviorDescriptor descriptor = BehaviorRegistry.Resolve(attachment.Id);
                    return new ZBehaviorBrowserAttachment(
                        descriptor.Id,
                        descriptor.ModulePath,
                        descriptor.ExportName,
                        descriptor.Revision,
                        attachment.Options);
                }).ToArray())).ToArray();
        await BehaviorBrowserBridge.SynchronizeAsync(Id, nodes, cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CssNodeBinding[] bindings;
        lock (_gate)
        {
            bindings = [.. _cssBindings.Values];
            _cssBindings.Clear();
            _seenNodes.Clear();
            _behaviorBindings.Clear();
            _seenBehaviorNodes.Clear();
            _rendering = false;
        }

        foreach (CssNodeBinding binding in bindings)
        {
            binding.Retire(removeBrowserState: true);
        }

        CssRegistry.ForgetOwner(Id);
        await BehaviorBrowserBridge.DisposeSessionAsync(Id).ConfigureAwait(false);
    }

    private void EnsureRendering()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_rendering)
        {
            throw new InvalidOperationException("CSS can only be changed during a UI render.");
        }
    }

}
