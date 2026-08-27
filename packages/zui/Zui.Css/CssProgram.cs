using System.Security.Cryptography;
using System.Text;
using Zui.Css.Metadata;
using Zui.Reactivity;

namespace Zui.Css;

public enum CssCspMode
{
    Fast,
    Strict
}

public enum CssLayer
{
    Reset,
    Tokens,
    Base,
    Components,
    Utilities,
    Instance,
    User
}

public sealed record CssBuildOptions(
    CssLayer Layer,
    CssCspMode CspMode,
    int StructuralVariantLimit)
{
    public static CssBuildOptions Default { get; } =
        new(CssLayer.Instance, CssCspMode.Fast, 32);
}

public sealed record CssSourceOwner(
    string Scope,
    string Callsite,
    string? PluginEntry = null,
    long? PluginGeneration = null,
    string? Page = null,
    string? Variant = null)
{
    public string OwnerKey => $"{Scope}|{PluginEntry}|{PluginGeneration}|{Page}";
    public string CallsiteKey => $"{OwnerKey}|{Callsite}";
}

public sealed class CssProgram
{
    internal CssProgram(
        string canonicalStructure,
        string structuralHash,
        string className,
        string stylesheet,
        CssSourceOwner owner,
        CssBuildOptions options,
        IReadOnlyList<CssDynamicSlot> slots,
        bool containsUnsafe)
    {
        CanonicalStructure = canonicalStructure;
        StructuralHash = structuralHash;
        ClassName = className;
        Stylesheet = stylesheet;
        Owner = owner;
        Options = options;
        Slots = slots;
        ContainsUnsafe = containsUnsafe;
    }

    public string CanonicalStructure { get; }
    public string StructuralHash { get; }
    public string ClassName { get; }
    public string Stylesheet { get; }
    public CssSourceOwner Owner { get; }
    public CssBuildOptions Options { get; }
    public IReadOnlyList<CssDynamicSlot> Slots { get; }
    public bool ContainsUnsafe { get; }
}

public sealed class CssDynamicSlot
{
    private readonly Func<CssValue> _read;

    internal CssDynamicSlot(int index, CssValueShape shape, Func<CssValue> read)
    {
        Index = index;
        Shape = shape;
        _read = read;
    }

    public int Index { get; }
    public string CustomProperty { get; internal set; } = string.Empty;
    public CssValueShape Shape { get; }

    public CssValue Evaluate()
    {
        CssValue value = _read();
        if (value.Shape != Shape)
        {
            throw new InvalidOperationException(
                $"Runtime CSS slot {Index} changed structure from {Shape} to {value.Shape}.");
        }

        return value;
    }
}

internal static class CssProgramCompiler
{
    public static CssProgram Compile(
        IReadOnlyList<CssInstruction> instructions,
        CssSourceOwner owner,
        CssBuildOptions options)
    {
        ValidateOwner(owner);
        if (options.StructuralVariantLimit is < 1 or > 4_096)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Structural variant limit must be between 1 and 4096.");
        }

        var slots = new List<CssDynamicSlot>();
        var canonical = new StringBuilder();
        bool containsUnsafe = false;
        CompiledInstruction[] compiled = CompileInstructions(
            instructions,
            slots,
            canonical,
            ref containsUnsafe);

        canonical.Insert(0, $"css-v1|mdn:{CssMetadataSnapshot.Version}|{GetLayer(options.Layer)}|{options.CspMode}|");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        string structuralHash = Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
        string className = $"z-{structuralHash[..12]}";

        foreach (CssDynamicSlot slot in slots)
        {
            slot.CustomProperty = $"--{className}-{slot.Index}";
        }

        string stylesheet = SerializeStylesheet(compiled, className, options.Layer, slots);
        return new CssProgram(
            canonical.ToString(),
            structuralHash,
            className,
            stylesheet,
            owner,
            options,
            slots,
            containsUnsafe);
    }

    private static CompiledInstruction[] CompileInstructions(
        IReadOnlyList<CssInstruction> instructions,
        List<CssDynamicSlot> slots,
        StringBuilder canonical,
        ref bool containsUnsafe)
    {
        var compiled = new List<CompiledInstruction>(instructions.Count);
        foreach (CssInstruction instruction in instructions)
        {
            switch (instruction)
            {
                case CssDeclarationInstruction declaration:
                {
                    containsUnsafe |= declaration.Property.IsUnsafe;
                    canonical.Append("d|").Append(declaration.Property.Value).Append('|');
                    if (declaration.Value.IsDynamic)
                    {
                        CssValue initial = Reactive.Untracked(declaration.Value.Evaluate);
                        int slotIndex = slots.Count;
                        var slot = new CssDynamicSlot(
                            slotIndex,
                            initial.Shape,
                            declaration.Value.Evaluate);
                        slots.Add(slot);
                        containsUnsafe |= initial.IsUnsafe;
                        canonical.Append("v|")
                            .Append(initial.Kind)
                            .Append('|')
                            .Append(initial.Unit)
                            .Append('|')
                            .Append(initial.IsUnsafe ? 'u' : 's')
                            .Append(';');
                        compiled.Add(new CompiledDeclaration(declaration.Property, null, slotIndex));
                    }
                    else
                    {
                        CssValue value = declaration.Value.Evaluate();
                        containsUnsafe |= value.IsUnsafe;
                        canonical.Append("s|")
                            .Append(value.Kind)
                            .Append('|')
                            .Append(EscapeCanonical(value.Text))
                            .Append(';');
                        compiled.Add(new CompiledDeclaration(declaration.Property, value, null));
                    }

                    break;
                }
                case CssNestedInstruction nested:
                {
                    containsUnsafe |= nested.IsUnsafe;
                    canonical.Append("n|")
                        .Append(nested.Kind)
                        .Append('|')
                        .Append(EscapeCanonical(nested.Prelude))
                        .Append('{');
                    CompiledInstruction[] children = CompileInstructions(
                        nested.Children,
                        slots,
                        canonical,
                        ref containsUnsafe);
                    canonical.Append("};");
                    compiled.Add(new CompiledNested(nested.Kind, nested.Prelude, children));
                    break;
                }
            }
        }

        return [.. compiled];
    }

    private static string SerializeStylesheet(
        IReadOnlyList<CompiledInstruction> instructions,
        string className,
        CssLayer layer,
        IReadOnlyList<CssDynamicSlot> slots)
    {
        var css = new StringBuilder();
        css.Append("@layer ").Append(GetLayer(layer)).Append('{');
        SerializeBlock(css, instructions, $".{className}", slots);
        css.Append('}');
        return css.ToString();
    }

    private static void SerializeBlock(
        StringBuilder css,
        IReadOnlyList<CompiledInstruction> instructions,
        string selector,
        IReadOnlyList<CssDynamicSlot> slots)
    {
        CompiledDeclaration[] declarations = instructions.OfType<CompiledDeclaration>().ToArray();
        if (declarations.Length != 0)
        {
            css.Append(selector).Append('{');
            foreach (CompiledDeclaration declaration in declarations)
            {
                css.Append(declaration.Property.Value).Append(':');
                if (declaration.SlotIndex is int index)
                {
                    css.Append("var(").Append(slots[index].CustomProperty).Append(')');
                }
                else
                {
                    css.Append(declaration.Value!.Value.Text);
                }

                css.Append(';');
            }

            css.Append('}');
        }

        foreach (CompiledNested nested in instructions.OfType<CompiledNested>())
        {
            switch (nested.Kind)
            {
                case CssNestingKind.Selector:
                    string nestedSelector = nested.Prelude.Contains('&', StringComparison.Ordinal)
                        ? nested.Prelude.Replace("&", selector, StringComparison.Ordinal)
                        : $"{selector} {nested.Prelude}";
                    SerializeBlock(css, nested.Children, nestedSelector, slots);
                    break;
                case CssNestingKind.Media:
                    css.Append("@media ").Append(nested.Prelude).Append('{');
                    SerializeBlock(css, nested.Children, selector, slots);
                    css.Append('}');
                    break;
                case CssNestingKind.Supports:
                    css.Append("@supports ").Append(nested.Prelude).Append('{');
                    SerializeBlock(css, nested.Children, selector, slots);
                    css.Append('}');
                    break;
                case CssNestingKind.Container:
                    css.Append("@container ").Append(nested.Prelude).Append('{');
                    SerializeBlock(css, nested.Children, selector, slots);
                    css.Append('}');
                    break;
            }
        }
    }

    private static string GetLayer(CssLayer layer) => layer switch
    {
        CssLayer.Reset => "zui.reset",
        CssLayer.Tokens => "zui.tokens",
        CssLayer.Base => "zui.base",
        CssLayer.Components => "zui.components",
        CssLayer.Utilities => "zui.utilities",
        CssLayer.Instance => "zui.instance",
        CssLayer.User => "zui.user",
        _ => throw new ArgumentOutOfRangeException(nameof(layer))
    };

    private static string EscapeCanonical(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace("{", "\\{", StringComparison.Ordinal)
            .Replace("}", "\\}", StringComparison.Ordinal);

    private static void ValidateOwner(CssSourceOwner owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Callsite);
        if (owner.Scope.Length > 256 || owner.Callsite.Length > 512)
        {
            throw new ArgumentException("CSS owner identifiers exceed their size budget.", nameof(owner));
        }
    }

    private abstract record CompiledInstruction;
    private sealed record CompiledDeclaration(
        CssPropertyName Property,
        CssValue? Value,
        int? SlotIndex) : CompiledInstruction;
    private sealed record CompiledNested(
        CssNestingKind Kind,
        string Prelude,
        IReadOnlyList<CompiledInstruction> Children) : CompiledInstruction;
}
