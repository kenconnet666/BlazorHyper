namespace Zui.Behaviors;

public sealed record ZAutoFocusOptions(bool SelectAll = false, bool PreventScroll = false);

public sealed record ZFocusTrapOptions(
    bool RestoreFocus = true,
    string? InitialFocusSelector = null);

public sealed record ZEscapeKeyOptions(
    string EventName = "zui:dismiss",
    bool PreventDefault = true,
    bool StopPropagation = true);

public sealed record ZPortalOptions(bool Modal = true);

public static class ZBuiltInBehaviors
{
    public static ZBehavior<ZAutoFocusOptions> AutoFocus { get; } = new("zui.auto-focus");
    public static ZBehavior<ZFocusTrapOptions> FocusTrap { get; } = new("zui.focus-trap");
    public static ZBehavior<ZEscapeKeyOptions> EscapeKey { get; } = new("zui.escape-key");
    public static ZBehavior<ZPortalOptions> Portal { get; } = new("zui.portal");

    internal static IReadOnlyList<ZBehaviorDescriptor> Descriptors { get; } =
    [
        Descriptor(AutoFocus.Id, "autoFocus"),
        Descriptor(FocusTrap.Id, "focusTrap"),
        Descriptor(EscapeKey.Id, "escapeKey"),
        Descriptor(Portal.Id, "portal")
    ];

    private static ZBehaviorDescriptor Descriptor(string id, string exportName) => new(
        id,
        "./zui-behaviors.js",
        exportName,
        "1",
        "zui.kernel");
}
