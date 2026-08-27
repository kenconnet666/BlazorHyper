using Zui.Css;
using Zui.Reactivity;

namespace Zui.Blazor;

internal sealed class CssNodeBinding : IDisposable
{
    private readonly List<CssSlotBinding> _slots;
    private int _disposed;

    private CssNodeBinding(
        CssTemplateLease template,
        List<CssSlotBinding> slots,
        string sessionId,
        string nodeId)
    {
        Template = template;
        _slots = slots;
        SessionId = sessionId;
        NodeId = nodeId;
    }

    public CssTemplateLease Template { get; }
    public CssCspMode Mode => Template.Program.Options.CspMode;
    public string SessionId { get; }
    public string NodeId { get; }

    public IReadOnlyDictionary<string, string> Variables => _slots.ToDictionary(
        static slot => slot.CustomProperty,
        static slot => slot.CurrentValue,
        StringComparer.Ordinal);

    public string CreateFastStyleAttribute()
    {
        if (Template.Program.Options.CspMode != CssCspMode.Fast)
        {
            throw new InvalidOperationException("Inline style variables are disabled in strict CSP mode.");
        }

        return string.Concat(_slots.Select(static slot =>
            $"{slot.CustomProperty}:{slot.CurrentValue};"));
    }

    public static CssNodeBinding Create(
        CssTemplateLease template,
        ReactiveRuntime runtime,
        ICssBrowserBridge bridge,
        Func<Func<ValueTask>, ValueTask> dispatch,
        string sessionId,
        string nodeId)
    {
        var slots = new List<CssSlotBinding>(template.Program.Slots.Count);
        try
        {
            foreach (CssDynamicSlot slot in template.Program.Slots)
            {
                slots.Add(
                    new CssSlotBinding(
                        runtime,
                        bridge,
                        dispatch,
                        sessionId,
                        nodeId,
                        template.Program.Options.CspMode,
                        slot));
            }

            return new CssNodeBinding(template, slots, sessionId, nodeId);
        }
        catch
        {
            foreach (CssSlotBinding slot in slots)
            {
                slot.Dispose();
            }

            template.Dispose();
            throw;
        }
    }

    public void Dispose() => Retire(removeBrowserState: true);

    public void Retire(bool removeBrowserState)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (CssSlotBinding slot in _slots)
        {
            slot.Dispose();
        }

        if (removeBrowserState)
        {
            CssSlotBinding? first = _slots.FirstOrDefault();
            first?.RemoveNode();
        }

        Template.Dispose();
    }

    private sealed class CssSlotBinding : IDisposable
    {
        private readonly ICssBrowserBridge _bridge;
        private readonly Func<Func<ValueTask>, ValueTask> _dispatch;
        private readonly string _sessionId;
        private readonly string _nodeId;
        private readonly CssCspMode _mode;
        private readonly CssDynamicSlot _slot;
        private readonly ReactiveReaction _reaction;
        private int _disposed;

        public CssSlotBinding(
            ReactiveRuntime runtime,
            ICssBrowserBridge bridge,
            Func<Func<ValueTask>, ValueTask> dispatch,
            string sessionId,
            string nodeId,
            CssCspMode mode,
            CssDynamicSlot slot)
        {
            _bridge = bridge;
            _dispatch = dispatch;
            _sessionId = sessionId;
            _nodeId = nodeId;
            _mode = mode;
            _slot = slot;
            _reaction = runtime.CreateReaction(
                $"css:{sessionId}:{nodeId}:{slot.Index}",
                RefreshAsync,
                sessionId);
            CurrentValue = _reaction.Track(slot.Evaluate).Text;
        }

        public string CustomProperty => _slot.CustomProperty;
        public string CurrentValue { get; private set; }

        private ValueTask RefreshAsync()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return ValueTask.CompletedTask;
            }

            CurrentValue = _reaction.Track(_slot.Evaluate).Text;
            var update = new Dictionary<string, string>(1, StringComparer.Ordinal)
            {
                [CustomProperty] = CurrentValue
            };
            return _dispatch(
                () => _bridge.QueueVariablesAsync(
                    _sessionId,
                    _nodeId,
                    _mode,
                    update));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _reaction.Dispose();
            }
        }

        public void RemoveNode()
        {
            _ = _dispatch(
                () => _bridge.QueueVariablesAsync(
                    _sessionId,
                    _nodeId,
                    _mode,
                    new Dictionary<string, string>(0, StringComparer.Ordinal)));
        }
    }
}
