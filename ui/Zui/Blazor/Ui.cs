using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Zui.Dom;

namespace Zui.Blazor;

#pragma warning disable ASP0006 // Sequence values are stable caller-source line numbers supplied by the generated DSL.

public partial class Ui
{
    private readonly List<Action>? _buffer;

    internal Ui(
        RenderTreeBuilder builder,
        object eventReceiver,
        UiRenderSession session,
        string parentNode = "root",
        List<Action>? buffer = null)
    {
        Builder = builder;
        EventReceiver = eventReceiver;
        Session = session;
        ParentNode = parentNode;
        _buffer = buffer;
    }

    protected RenderTreeBuilder Builder { get; }
    protected object EventReceiver { get; }
    protected UiRenderSession Session { get; }
    protected string ParentNode { get; }

    public void Element(
        DomTag tag,
        Action<ElementBuilder>? compose = null,
        UiKey? key = null,
        UiCallsite callsite = default)
    {
        Emit(() => RenderElement(tag, compose, key, callsite));
    }

    public void TEXT(
        string? text,
        [CallerLineNumber] int line = 0)
    {
        Emit(() => Builder.AddContent(line, text));
    }

    public void FRAGMENT(RenderFragment content)
    {
        ArgumentNullException.ThrowIfNull(content);
        Emit(() => content(Builder));
    }

    public void REACTIVE(
        string id,
        Action<Ui> compose,
        [CallerLineNumber] int line = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(compose);
        Emit(() =>
        {
            Builder.OpenComponent<ReactiveRegion>(line);
            Builder.SetKey(id);
            Builder.AddAttribute(line + 1, nameof(ReactiveRegion.RegionId), id);
            Builder.AddAttribute(line + 2, nameof(ReactiveRegion.Compose), compose);
            Builder.AddAttribute(line + 3, nameof(ReactiveRegion.ParentSession), Session);
            Builder.AddAttribute(line + 4, nameof(ReactiveRegion.ParentNode), ParentNode);
            Builder.CloseComponent();
        });
    }

    internal void Emit(Action render)
    {
        if (_buffer is null)
        {
            render();
        }
        else
        {
            _buffer.Add(render);
        }
    }

    private void RenderElement(
        DomTag tag,
        Action<ElementBuilder>? compose,
        UiKey? key,
        UiCallsite callsite)
    {
        string nodeId = UiIdentity.Node(ParentNode, callsite, tag.Name, key);
        Builder.OpenElement(callsite.Sequence, tag.Name);
        if (key is not null)
        {
            Builder.SetKey(key.Value.Value);
        }

        var children = new List<Action>();
        var element = new ElementBuilder(
            Builder,
            EventReceiver,
            Session,
            nodeId,
            tag,
            callsite,
            children);

        try
        {
            compose?.Invoke(element);
            element.Commit();
            foreach (Action child in children)
            {
                child();
            }
        }
        finally
        {
            Builder.CloseElement();
        }
    }
}

#pragma warning restore ASP0006
