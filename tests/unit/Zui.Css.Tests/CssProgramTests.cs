using Zui.Css.Metadata;
using Xunit;

namespace Zui.Css.Tests;

public sealed class CssProgramTests
{
    private static readonly CssSourceOwner Owner = new(
        Scope: "test",
        Callsite: "CssProgramTests:root");

    [Fact]
    public void Generated_catalog_matches_pinned_metadata_snapshot()
    {
        Assert.Equal(CssMetadataSnapshot.PropertyCount, CssProperties.Catalog.Count);
        Assert.Contains(CssProperties.Display, CssProperties.Catalog);
        Assert.Contains(CssProperties.ViewTransitionName, CssProperties.Catalog);
        Assert.Contains(CssProperties.WebkitLineClamp, CssProperties.Catalog);
        Assert.Equal(
            CssProperties.Catalog.Count,
            CssProperties.Catalog.Select(static property => property.Value).Distinct().Count());
    }

    [Fact]
    public void Dynamic_values_do_not_participate_in_the_structural_hash()
    {
        double firstWidth = 320;
        var first = new CssBuilder();
        first.Display.Grid();
        first.Width.Px(() => firstWidth);
        first.Opacity.Number(0.8);

        double secondWidth = 640;
        var second = new CssBuilder();
        second.Display.Grid();
        second.Width.Px(() => secondWidth);
        second.Opacity.Number(0.4);

        CssProgram firstProgram = first.Build(Owner);
        CssProgram secondProgram = second.Build(Owner);

        Assert.Equal(firstProgram.StructuralHash, secondProgram.StructuralHash);
        Assert.Equal(firstProgram.ClassName, secondProgram.ClassName);
        Assert.Equal(firstProgram.Stylesheet, secondProgram.Stylesheet);
        Assert.DoesNotContain("320", firstProgram.Stylesheet, StringComparison.Ordinal);
        Assert.DoesNotContain("640", secondProgram.Stylesheet, StringComparison.Ordinal);

        using var registry = new LeaseGroup(
            new CssRegistry().Acquire(firstProgram),
            new CssRegistry().Acquire(secondProgram));
        Assert.Contains("320px", registry.First.CreateFastStyleAttribute(), StringComparison.Ordinal);
        Assert.Contains("640px", registry.Second.CreateFastStyleAttribute(), StringComparison.Ordinal);
    }

    [Fact]
    public void Selectors_and_at_rules_are_serialized_inside_the_selected_layer()
    {
        var css = new CssBuilder();
        css.Color.Color(CssColor.Hex(0x112233));
        css.Hover(hover => hover.Transform.Set(CssValue.RawUnsafe("translateY(-2px)")));
        css.Media(
            MediaQuery.MaxWidth(CssLength.Rem(40)),
            mobile => mobile.Display.Block());
        css.Supports(
            SupportsQuery.Property(CssProperties.Display, CssValue.Keyword(CssKeyword.Grid)),
            supported => supported.Display.Grid());

        CssProgram program = css.Build(Owner);

        Assert.StartsWith("@layer zui.instance{", program.Stylesheet, StringComparison.Ordinal);
        Assert.Contains($".{program.ClassName}:hover", program.Stylesheet, StringComparison.Ordinal);
        Assert.Contains("@media (max-width:40rem)", program.Stylesheet, StringComparison.Ordinal);
        Assert.Contains("@supports (display:grid)", program.Stylesheet, StringComparison.Ordinal);
        Assert.True(program.ContainsUnsafe);
    }

    [Fact]
    public void Registry_keeps_rule_and_class_count_constant_across_many_value_updates()
    {
        double width = 0;
        var css = new CssBuilder();
        css.Width.Px(() => width);
        css.Opacity.Number(() => width / 100_000);

        var registry = new CssRegistry();
        using CssTemplateLease lease = registry.Acquire(css.Build(Owner));
        string hash = lease.Program.StructuralHash;

        for (int index = 1; index <= 100_000; index++)
        {
            width = index;
            IReadOnlyDictionary<string, string> variables = lease.EvaluateVariables();
            Assert.Equal(2, variables.Count);
        }

        CssRegistrySnapshot snapshot = registry.Snapshot();
        CssTemplateSnapshot template = Assert.Single(snapshot.Templates);
        Assert.Equal(hash, template.StructuralHash);
        Assert.Equal(2, template.DynamicSlotCount);
        Assert.Equal(1, snapshot.LeaseCount);
    }

    [Fact]
    public void Registry_rejects_unbounded_structural_variants_per_callsite()
    {
        var registry = new CssRegistry();
        var options = new CssBuildOptions(CssLayer.Instance, CssCspMode.Fast, 2);

        var first = new CssBuilder();
        first.Display.Grid();
        using CssTemplateLease firstLease = registry.Acquire(first.Build(Owner, options));

        var second = new CssBuilder();
        second.Display.Flex();
        using CssTemplateLease secondLease = registry.Acquire(second.Build(Owner, options));

        var third = new CssBuilder();
        third.Display.Block();
        Assert.Throws<CssStructuralVariantLimitException>(
            () => registry.Acquire(third.Build(Owner, options)));
    }

    [Theory]
    [InlineData("color:red;display:none")]
    [InlineData("red}</style><script>")]
    [InlineData("value\nother")]
    public void Raw_value_rejects_declaration_or_markup_injection(string value)
    {
        Assert.Throws<ArgumentException>(() => CssValue.RawUnsafe(value));
    }

    private sealed class LeaseGroup(CssTemplateLease first, CssTemplateLease second) : IDisposable
    {
        public CssTemplateLease First { get; } = first;
        public CssTemplateLease Second { get; } = second;

        public void Dispose()
        {
            First.Dispose();
            Second.Dispose();
        }
    }
}
