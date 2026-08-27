using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Zui.Behaviors;
using Zui.Css;
using Zui.Dom;

namespace Zui.Blazor;

#pragma warning disable ASP0006 // Attributes use stable callsite data; no runtime sequence counter is used.

public sealed class ElementBuilder : Ui
{
    private readonly DomTag _tag;
    private readonly UiCallsite _elementCallsite;
    private readonly List<DomAttributeEntry> _attributes = [];
    private readonly Dictionary<string, int> _attributeIndexes = new(StringComparer.Ordinal);
    private readonly List<string> _classes = [];
    private readonly Dictionary<string, ZBehaviorAttachment> _behaviors = new(StringComparer.Ordinal);
    private CssBuilder? _css;
    private UiCallsite? _cssCallsite;
    private bool _preventSubmitDefault;
    private int _submitSequence;
    private bool _committed;

    internal ElementBuilder(
        RenderTreeBuilder builder,
        object eventReceiver,
        UiRenderSession session,
        string nodeId,
        DomTag tag,
        UiCallsite callsite,
        List<Action> children)
        : base(builder, eventReceiver, session, nodeId, children)
    {
        _tag = tag;
        _elementCallsite = callsite;
        Attributes = new AttributeBuilder(this);
    }

    public AttributeBuilder Attributes { get; }

    public void Css(
        Action<CssBuilder> compose,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = "")
    {
        ThrowIfCommitted();
        ArgumentNullException.ThrowIfNull(compose);
        _css ??= new CssBuilder();
        _cssCallsite ??= new UiCallsite(file, line, member);
        compose(_css);
    }

    public void Class(string className)
    {
        ThrowIfCommitted();
        if (string.IsNullOrWhiteSpace(className) || className.Length > 256 ||
            className.Any(static character =>
                !(char.IsLetterOrDigit(character) || character is '-' or '_')))
        {
            throw new ArgumentException("A safe CSS class token is required.", nameof(className));
        }

        if (!_classes.Contains(className, StringComparer.Ordinal))
        {
            _classes.Add(className);
        }
    }

    public void Behavior<TOptions>(ZBehavior<TOptions> behavior, TOptions options)
    {
        ThrowIfCommitted();
        _behaviors[behavior.Id] = behavior.Attach(options);
    }

    public void Behavior<TOptions>(
        ZBehavior<TOptions> behavior,
        TOptions options,
        JsonTypeInfo<TOptions> jsonTypeInfo)
    {
        ThrowIfCommitted();
        _behaviors[behavior.Id] = behavior.Attach(options, jsonTypeInfo);
    }

    public void OnClick(
        Func<MouseEventArgs, ValueTask> handler,
        [CallerLineNumber] int line = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        EventCallback<MouseEventArgs> callback = EventCallback.Factory.Create<MouseEventArgs>(
            EventReceiver,
            (MouseEventArgs args) => Session.InvokeEventAsync(() => handler(args)).AsTask());
        SetAttribute("onclick", callback, line, isUnsafe: false);
    }

    public void OnClick(Action handler, [CallerLineNumber] int line = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        OnClick(
            _ =>
            {
                handler();
                return ValueTask.CompletedTask;
            },
            line);
    }

    public void OnInput(
        Func<string?, ValueTask> handler,
        [CallerLineNumber] int line = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        EventCallback<ChangeEventArgs> callback = EventCallback.Factory.Create<ChangeEventArgs>(
            EventReceiver,
            (ChangeEventArgs args) =>
                Session.InvokeEventAsync(() => handler(args.Value?.ToString())).AsTask());
        SetAttribute("oninput", callback, line, isUnsafe: false);
    }

    public void OnKeyDown(
        Func<KeyboardEventArgs, ValueTask> handler,
        [CallerLineNumber] int line = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        EventCallback<KeyboardEventArgs> callback = EventCallback.Factory.Create<KeyboardEventArgs>(
            EventReceiver,
            (KeyboardEventArgs args) => Session.InvokeEventAsync(() => handler(args)).AsTask());
        SetAttribute("onkeydown", callback, line, isUnsafe: false);
    }

    public void OnSubmit(
        Func<ValueTask> handler,
        bool preventDefault = true,
        [CallerLineNumber] int line = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        EventCallback callback = EventCallback.Factory.Create(
            EventReceiver,
            () => Session.InvokeEventAsync(handler).AsTask());
        SetAttribute("onsubmit", callback, line, isUnsafe: false);
        _preventSubmitDefault = preventDefault;
        _submitSequence = line;
    }

    internal void SetAttribute(
        DomAttributeName name,
        object? value,
        int sequence) => SetAttribute(name.Value, value, sequence, name.IsUnsafe);

    internal void Commit()
    {
        ThrowIfCommitted();
        _committed = true;

        CssNodeBinding? cssBinding = null;
        if (_css is not null)
        {
            UiCallsite cssCallsite = _cssCallsite ?? _elementCallsite;
            var owner = new CssSourceOwner(
                Scope: Session.Id,
                Callsite: cssCallsite.StableId,
                PluginEntry: Session.Options.PluginEntry,
                PluginGeneration: Session.Options.PluginGeneration,
                Page: Session.Options.Page ?? _elementCallsite.Member);
            cssBinding = Session.SetCss(
                ParentNode,
                _css.Build(owner, Session.Options.Css));
            _classes.Add(cssBinding.Template.ClassName);
        }
        else
        {
            Session.ClearCss(ParentNode);
        }

        foreach (DomAttributeEntry attribute in _attributes)
        {
            if (attribute.Value is not null && attribute.Value is not false)
            {
                Builder.AddAttribute(attribute.Sequence, attribute.Name, attribute.Value);
            }
        }

        if (_preventSubmitDefault)
        {
            Builder.AddEventPreventDefaultAttribute(_submitSequence + 1, "onsubmit", true);
        }

        if (_classes.Count != 0)
        {
            Builder.AddAttribute(_elementCallsite.Sequence + 1, "class", string.Join(' ', _classes));
        }

        if (cssBinding is not null && cssBinding.Variables.Count != 0)
        {
            Builder.AddAttribute(_elementCallsite.Sequence + 2, "data-zui-style", ParentNode);
            Builder.AddAttribute(_elementCallsite.Sequence + 3, "data-zui-session", Session.Id);
        }

        if (cssBinding is not null && Session.Options.Css.CspMode == CssCspMode.Fast)
        {
            string style = cssBinding.CreateFastStyleAttribute();
            if (style.Length != 0)
            {
                Builder.AddAttribute(_elementCallsite.Sequence + 4, "style", style);
            }
        }

        if (_behaviors.Count == 0)
        {
            Session.ClearBehaviors(ParentNode);
        }
        else
        {
            Session.SetBehaviors(ParentNode, _behaviors.Values.ToArray());
            Builder.AddAttribute(_elementCallsite.Sequence + 5, "data-zui-behavior-node", ParentNode);
            Builder.AddAttribute(_elementCallsite.Sequence + 6, "data-zui-session", Session.Id);
        }

        if (Session.Options.IncludeDiagnosticMarkers)
        {
            Builder.AddAttribute(_elementCallsite.Sequence + 7, "data-zui-node", ParentNode);
            Builder.AddAttribute(_elementCallsite.Sequence + 8, "data-zui-source", _elementCallsite.StableId);
            Builder.AddAttribute(
                _elementCallsite.Sequence + 9,
                "data-zui-namespace",
                _tag.Namespace == DomNamespace.Svg ? "svg" : "html");
        }
    }

    private void SetAttribute(
        string name,
        object? value,
        int sequence,
        bool isUnsafe)
    {
        ThrowIfCommitted();
        if (_attributeIndexes.TryGetValue(name, out int index))
        {
            _attributes[index] = new DomAttributeEntry(name, value, sequence, isUnsafe);
        }
        else
        {
            _attributeIndexes.Add(name, _attributes.Count);
            _attributes.Add(new DomAttributeEntry(name, value, sequence, isUnsafe));
        }
    }

    private void ThrowIfCommitted()
    {
        if (_committed)
        {
            throw new InvalidOperationException("The element has already been committed to the render tree.");
        }
    }

    private sealed record DomAttributeEntry(
        string Name,
        object? Value,
        int Sequence,
        bool IsUnsafe);
}

#pragma warning restore ASP0006
