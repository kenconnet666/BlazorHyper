using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Zui.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class RoutePageGenerator : IIncrementalGenerator
{
    private const string RouteAttribute = "ZFramework.Web.ZRouteAttribute";
    private const string RoutePageMetadataName = "IZRoutePage`1";
    private const string ReactiveObjectType = "Zui.Reactivity.ReactiveObject";

    private static readonly SymbolDisplayFormat TypeDisplayFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly DiagnosticDescriptor InvalidPageType = new(
        "ZRT0001",
        "Route page type is not supported",
        "Route page '{0}' must be a non-abstract, non-generic top-level class",
        "Zui.Routing",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MissingPageContract = new(
        "ZRT0002",
        "Route page contract is missing",
        "Route page '{0}' must implement exactly one ZFramework.Web.IZRoutePage<TState>",
        "Zui.Routing",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidRoutePattern = new(
        "ZRT0003",
        "Route pattern is invalid",
        "Route pattern '{0}' on '{1}' must be non-empty and start with '/'",
        "Zui.Routing",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor DuplicateRoutePattern = new(
        "ZRT0004",
        "Route pattern is duplicated",
        "Route pattern '{0}' is declared by more than one route page",
        "Zui.Routing",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<PageCandidate> pages = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                RouteAttribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (syntaxContext, _) => CreateCandidate(syntaxContext));

        context.RegisterSourceOutput(
            pages.Collect(),
            static (productionContext, candidates) => Emit(productionContext, candidates));
    }

    private static PageCandidate CreateCandidate(GeneratorAttributeSyntaxContext context)
    {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        RouteModel[] routes = context.Attributes
            .Select(static attribute =>
            {
                string pattern = attribute.ConstructorArguments.Length == 1
                    ? attribute.ConstructorArguments[0].Value as string ?? string.Empty
                    : string.Empty;
                string? title = attribute.NamedArguments
                    .FirstOrDefault(static pair => pair.Key == "Title")
                    .Value.Value as string;
                return new RouteModel(pattern, title);
            })
            .ToArray();
        return new PageCandidate(type, routes);
    }

    private static void Emit(
        SourceProductionContext context,
        ImmutableArray<PageCandidate> candidates)
    {
        var validPages = new List<PageModel>();
        foreach (PageCandidate candidate in candidates
                     .Distinct(PageCandidateComparer.Instance)
                     .OrderBy(static candidate => candidate.Type.ToDisplayString(), StringComparer.Ordinal))
        {
            INamedTypeSymbol type = candidate.Type;
            Location location = type.Locations.FirstOrDefault() ?? Location.None;
            if (type.ContainingType is not null ||
                type.TypeParameters.Length != 0 ||
                type.TypeKind != TypeKind.Class ||
                type.IsAbstract ||
                type.IsStatic)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(InvalidPageType, location, type.ToDisplayString()));
                continue;
            }

            INamedTypeSymbol[] contracts = type.AllInterfaces
                .Where(static contract =>
                    contract.OriginalDefinition.MetadataName == RoutePageMetadataName &&
                    contract.OriginalDefinition.ContainingNamespace.ToDisplayString() == "ZFramework.Web")
                .ToArray();
            if (contracts.Length != 1 ||
                contracts[0].TypeArguments[0] is not INamedTypeSymbol stateType ||
                !DerivesFromOrEquals(stateType, ReactiveObjectType))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(MissingPageContract, location, type.ToDisplayString()));
                continue;
            }

            bool invalidRoute = false;
            foreach (RouteModel route in candidate.Routes)
            {
                if (string.IsNullOrWhiteSpace(route.Pattern) ||
                    !route.Pattern.StartsWith("/", StringComparison.Ordinal))
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            InvalidRoutePattern,
                            location,
                            route.Pattern,
                            type.ToDisplayString()));
                    invalidRoute = true;
                }
            }

            if (!invalidRoute)
            {
                validPages.Add(new PageModel(type, stateType, candidate.Routes, location));
            }
        }

        var duplicatePatterns = new HashSet<string>(validPages
            .SelectMany(static page => page.Routes.Select(route => route.Pattern))
            .GroupBy(static pattern => pattern, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key), StringComparer.OrdinalIgnoreCase);

        foreach (PageModel page in validPages)
        {
            string[] duplicates = page.Routes
                .Select(static route => route.Pattern)
                .Where(duplicatePatterns.Contains)
                .ToArray();
            if (duplicates.Length != 0)
            {
                foreach (string duplicate in duplicates)
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(DuplicateRoutePattern, page.Location, duplicate));
                }
                continue;
            }

            string source = Render(page);
            string hint = Sanitize(page.Type.ToDisplayString()) + ".ZRoute.g.cs";
            context.AddSource(hint, SourceText.From(source, Encoding.UTF8));
        }
    }

    private static string Render(PageModel page)
    {
        string pageType = page.Type.ToDisplayString(TypeDisplayFormat);
        string stateType = page.StateType.ToDisplayString(TypeDisplayFormat);
        string adapterName = "__ZRoute_" + Sanitize(page.Type.ToDisplayString());
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated />");
        source.AppendLine("#nullable enable");
        source.AppendLine();
        source.AppendLine("namespace Zui.GeneratedRoutes;");
        source.AppendLine();
        source.AppendLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        foreach (RouteModel route in page.Routes)
        {
            source.Append("[global::Microsoft.AspNetCore.Components.RouteAttribute(")
                .Append(SymbolDisplay.FormatLiteral(route.Pattern, quote: true))
                .AppendLine(")]");
        }
        // Blazor discovers routable components through exported assembly types, so the
        // generated adapter must be public even though it is hidden from IntelliSense.
        source.Append("public sealed class ")
            .Append(adapterName)
            .AppendLine(" : global::Microsoft.AspNetCore.Components.ComponentBase, global::System.IAsyncDisposable")
            .AppendLine("{")
            .AppendLine("    private readonly global::System.Threading.CancellationTokenSource _lifetime = new();")
            .Append("    private ").Append(pageType).AppendLine(" _page = null!;")
            .Append("    private ").Append(stateType).AppendLine(" _state = null!;")
            .AppendLine("    private global::System.Action<global::Zui.Blazor.Ui> _compose = null!;")
            .AppendLine()
            .AppendLine("    [global::Microsoft.AspNetCore.Components.Inject]")
            .AppendLine("    public global::System.IServiceProvider Services { get; set; } = null!;")
            .AppendLine()
            .AppendLine("    [global::Microsoft.AspNetCore.Components.Inject]")
            .AppendLine("    public global::Microsoft.AspNetCore.Components.NavigationManager Navigation { get; set; } = null!;")
            .AppendLine()
            .AppendLine("    protected override void OnInitialized()")
            .AppendLine("    {")
            .Append("        _page = global::Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<")
            .Append(pageType).AppendLine(">(Services);")
            .AppendLine("        var context = new global::ZFramework.Web.ZRoutePageContext(")
            .AppendLine("            new global::System.Uri(Navigation.Uri, global::System.UriKind.Absolute),")
            .AppendLine("            new global::System.Uri(Navigation.BaseUri, global::System.UriKind.Absolute),")
            .AppendLine("            _lifetime.Token);")
            .AppendLine("        _state = _page.CreateState(context) ??")
            .AppendLine("            throw new global::System.InvalidOperationException(\"Route page state factory returned null.\");")
            .AppendLine("        _compose = ui => _page.Compose(ui, _state);")
            .AppendLine("    }")
            .AppendLine()
            .AppendLine("    protected override void BuildRenderTree(global::Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)")
            .AppendLine("    {");

        string? title = page.Routes.Select(static route => route.Title)
            .FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
        int sequence = 0;
        if (title is not null)
        {
            source.Append("        builder.OpenComponent<global::Microsoft.AspNetCore.Components.Web.PageTitle>(")
                .Append(sequence++).AppendLine(");")
                .Append("        builder.AddAttribute(").Append(sequence++)
                .Append(", \"ChildContent\", (global::Microsoft.AspNetCore.Components.RenderFragment)(content => content.AddContent(0, ")
                .Append(SymbolDisplay.FormatLiteral(title, quote: true)).AppendLine(")));")
                .AppendLine("        builder.CloseComponent();");
        }

        source.Append("        builder.OpenComponent<global::Zui.Blazor.ZuiView>(")
            .Append(sequence++).AppendLine(");")
            .Append("        builder.AddAttribute(").Append(sequence++)
            .AppendLine(", \"State\", _state);")
            .Append("        builder.AddAttribute(").Append(sequence++)
            .AppendLine(", \"Compose\", _compose);")
            .AppendLine("        builder.CloseComponent();")
            .AppendLine("    }")
            .AppendLine()
            .AppendLine("    public async global::System.Threading.Tasks.ValueTask DisposeAsync()")
            .AppendLine("    {")
            .AppendLine("        _lifetime.Cancel();")
            .AppendLine("        global::System.Object pageObject = _page;")
            .AppendLine("        global::System.Object stateObject = _state;")
            .AppendLine("        if (pageObject is global::System.IAsyncDisposable asyncPage)")
            .AppendLine("        {")
            .AppendLine("            await asyncPage.DisposeAsync().ConfigureAwait(false);")
            .AppendLine("        }")
            .AppendLine("        else if (pageObject is global::System.IDisposable page)")
            .AppendLine("        {")
            .AppendLine("            page.Dispose();")
            .AppendLine("        }")
            .AppendLine("        if (!global::System.Object.ReferenceEquals(pageObject, stateObject))")
            .AppendLine("        {")
            .AppendLine("            if (stateObject is global::System.IAsyncDisposable asyncState)")
            .AppendLine("            {")
            .AppendLine("                await asyncState.DisposeAsync().ConfigureAwait(false);")
            .AppendLine("            }")
            .AppendLine("            else if (stateObject is global::System.IDisposable state)")
            .AppendLine("            {")
            .AppendLine("                state.Dispose();")
            .AppendLine("            }")
            .AppendLine("        }")
            .AppendLine("        _lifetime.Dispose();")
            .AppendLine("    }")
            .AppendLine("}");
        return source.ToString();
    }

    private static bool DerivesFromOrEquals(INamedTypeSymbol type, string metadataName)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == metadataName)
            {
                return true;
            }
        }
        return false;
    }

    private static string Sanitize(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (char character in value)
        {
            result.Append(char.IsLetterOrDigit(character) ? character : '_');
        }
        return result.ToString();
    }

    private sealed class PageCandidate
    {
        public PageCandidate(INamedTypeSymbol type, IReadOnlyList<RouteModel> routes)
        {
            Type = type;
            Routes = routes;
        }

        public INamedTypeSymbol Type { get; }
        public IReadOnlyList<RouteModel> Routes { get; }
    }

    private sealed class PageModel
    {
        public PageModel(
            INamedTypeSymbol type,
            INamedTypeSymbol stateType,
            IReadOnlyList<RouteModel> routes,
            Location location)
        {
            Type = type;
            StateType = stateType;
            Routes = routes;
            Location = location;
        }

        public INamedTypeSymbol Type { get; }
        public INamedTypeSymbol StateType { get; }
        public IReadOnlyList<RouteModel> Routes { get; }
        public Location Location { get; }
    }

    private sealed class RouteModel
    {
        public RouteModel(string pattern, string? title)
        {
            Pattern = pattern;
            Title = title;
        }

        public string Pattern { get; }
        public string? Title { get; }
    }

    private sealed class PageCandidateComparer : IEqualityComparer<PageCandidate>
    {
        public static PageCandidateComparer Instance { get; } = new();

        public bool Equals(PageCandidate? x, PageCandidate? y) =>
            SymbolEqualityComparer.Default.Equals(x?.Type, y?.Type);

        public int GetHashCode(PageCandidate obj) =>
            SymbolEqualityComparer.Default.GetHashCode(obj.Type);
    }
}
