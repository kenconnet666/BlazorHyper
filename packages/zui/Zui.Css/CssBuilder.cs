namespace Zui.Css;

public sealed partial class CssBuilder
{
    private readonly List<CssInstruction> _instructions = [];

    public CssPropertyBuilder Property(CssPropertyName property) => new(this, property);

    public void CustomProperty(CssCustomProperty property, CssValue value) =>
        AddDeclaration(CssPropertyName.Custom(property), CssValueSource.Static(value));

    public void CustomProperty(CssCustomProperty property, Func<CssValue> value) =>
        AddDeclaration(CssPropertyName.Custom(property), CssValueSource.Dynamic(value));

    public void Selector(CssSelector selector, Action<CssBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var nested = new CssBuilder();
        compose(nested);
        _instructions.Add(new CssNestedInstruction(CssNestingKind.Selector, selector.Value, selector.IsUnsafe, nested._instructions));
    }

    public void Hover(Action<CssBuilder> compose) => Selector(CssSelector.Hover, compose);
    public void Focus(Action<CssBuilder> compose) => Selector(CssSelector.Focus, compose);
    public void FocusVisible(Action<CssBuilder> compose) => Selector(CssSelector.FocusVisible, compose);

    public void Media(MediaQuery query, Action<CssBuilder> compose) =>
        AddNested(CssNestingKind.Media, query.Value, compose);

    public void Supports(SupportsQuery query, Action<CssBuilder> compose) =>
        AddNested(CssNestingKind.Supports, query.Value, compose);

    public void Container(ContainerQuery query, Action<CssBuilder> compose) =>
        AddNested(CssNestingKind.Container, query.Value, compose);

    public CssProgram Build(CssSourceOwner owner, CssBuildOptions? options = null) =>
        CssProgramCompiler.Compile(_instructions, owner, options ?? CssBuildOptions.Default);

    internal void AddDeclaration(CssPropertyName property, CssValueSource value) =>
        _instructions.Add(new CssDeclarationInstruction(property, value));

    private void AddNested(CssNestingKind kind, string query, Action<CssBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var nested = new CssBuilder();
        compose(nested);
        _instructions.Add(new CssNestedInstruction(kind, query, false, nested._instructions));
    }
}

public readonly struct CssPropertyBuilder(CssBuilder builder, CssPropertyName property)
{
    public void Set(CssValue value) =>
        builder.AddDeclaration(property, CssValueSource.Static(value));

    public void Set(Func<CssValue> value) =>
        builder.AddDeclaration(property, CssValueSource.Dynamic(value));

    public void Keyword(CssKeyword value) => Set(CssValue.Keyword(value));
    public void Number(double value) => Set(() => CssValue.Number(value));
    public void Number(Func<double> value) => Set(() => CssValue.Number(value()));
    public void Integer(int value) => Set(() => CssValue.Integer(value));
    public void Integer(Func<int> value) => Set(() => CssValue.Integer(value()));
    public void Px(double value) => Set(() => CssValue.Length(CssLength.Px(value)));
    public void Px(Func<double> value) => Set(() => CssValue.Length(CssLength.Px(value())));
    public void Rem(double value) => Set(() => CssValue.Length(CssLength.Rem(value)));
    public void Rem(Func<double> value) => Set(() => CssValue.Length(CssLength.Rem(value())));
    public void Em(double value) => Set(() => CssValue.Length(CssLength.Em(value)));
    public void Em(Func<double> value) => Set(() => CssValue.Length(CssLength.Em(value())));
    public void Vw(double value) => Set(() => CssValue.Length(CssLength.Vw(value)));
    public void Vh(double value) => Set(() => CssValue.Length(CssLength.Vh(value)));
    public void Dvh(double value) => Set(() => CssValue.Length(CssLength.Dvh(value)));
    public void Percentage(double value) => Set(() => CssValue.Percentage(value));
    public void Percentage(Func<double> value) => Set(() => CssValue.Percentage(value()));
    public void Color(CssColor value) => Set(CssValue.Color(value));
    public void Color(Func<CssColor> value) => Set(() => CssValue.Color(value()));
    public void Milliseconds(double value) => Set(() => CssValue.Time(CssTime.Milliseconds(value)));
    public void Degrees(double value) => Set(() => CssValue.Angle(CssAngle.Degrees(value)));
    public void Variable(CssCustomProperty variable, CssValue? fallback = null) =>
        Set(CssValue.Variable(variable, fallback));

    public void Auto() => Keyword(CssKeyword.Auto);
    public void None() => Keyword(CssKeyword.None);
    public void Grid() => Keyword(CssKeyword.Grid);
    public void Flex() => Keyword(CssKeyword.Flex);
    public void Block() => Keyword(CssKeyword.Block);
    public void Inline() => Keyword(CssKeyword.Inline);
    public void Relative() => Keyword(CssKeyword.Relative);
    public void Absolute() => Keyword(CssKeyword.Absolute);
    public void Fixed() => Keyword(CssKeyword.Fixed);
    public void Sticky() => Keyword(CssKeyword.Sticky);
    public void Hidden() => Keyword(CssKeyword.Hidden);
    public void Visible() => Keyword(CssKeyword.Visible);
    public void Pointer() => Keyword(CssKeyword.Pointer);
    public void BorderBox() => Keyword(CssKeyword.BorderBox);
    public void Center() => Keyword(CssKeyword.Center);
    public void SpaceBetween() => Keyword(CssKeyword.SpaceBetween);
    public void Row() => Keyword(CssKeyword.Row);
    public void Column() => Keyword(CssKeyword.Column);
    public void Wrap() => Keyword(CssKeyword.Wrap);
}

internal abstract record CssInstruction;

internal sealed record CssDeclarationInstruction(
    CssPropertyName Property,
    CssValueSource Value) : CssInstruction;

internal sealed record CssNestedInstruction(
    CssNestingKind Kind,
    string Prelude,
    bool IsUnsafe,
    IReadOnlyList<CssInstruction> Children) : CssInstruction;

internal enum CssNestingKind
{
    Selector,
    Media,
    Supports,
    Container
}

internal abstract class CssValueSource
{
    public abstract bool IsDynamic { get; }
    public abstract CssValue Evaluate();

    public static CssValueSource Static(CssValue value) => new StaticCssValueSource(value);

    public static CssValueSource Dynamic(Func<CssValue> value) =>
        new DynamicCssValueSource(value ?? throw new ArgumentNullException(nameof(value)));

    private sealed class StaticCssValueSource(CssValue value) : CssValueSource
    {
        public override bool IsDynamic => false;
        public override CssValue Evaluate() => value;
    }

    private sealed class DynamicCssValueSource(Func<CssValue> value) : CssValueSource
    {
        public override bool IsDynamic => true;
        public override CssValue Evaluate() => value();
    }
}
