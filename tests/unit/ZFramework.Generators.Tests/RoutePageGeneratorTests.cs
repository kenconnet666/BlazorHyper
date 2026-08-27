using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using ZFramework.Web;
using Zui.Blazor;
using Zui.Generators;
using Zui.Reactivity;

namespace ZFramework.Generators.Tests;

public sealed class RoutePageGeneratorTests
{
    [Fact]
    public void Ordinary_csharp_page_generates_a_buildable_routable_adapter()
    {
        const string source = """
            using ZFramework.Web;
            using Zui.Blazor;
            using Zui.Reactivity;

            [ZRoute("/", Title = "Home")]
            public sealed class HomePage : IZRoutePage<HomeState>
            {
                public HomeState CreateState(ZRoutePageContext context) => new();
                public void Compose(Ui ui, HomeState state) => ui.H1("Home");
            }

            public sealed class HomeState : ReactiveObject;
            """;

        Generation generation = Generate(source);

        Assert.DoesNotContain(
            generation.Diagnostics,
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("RouteAttribute(\"/\")", generation.Source, StringComparison.Ordinal);
        Assert.Contains("public sealed class __ZRoute_", generation.Source, StringComparison.Ordinal);
        Assert.Contains("OpenComponent<global::Zui.Blazor.ZuiView>", generation.Source, StringComparison.Ordinal);
        Assert.DoesNotContain(
            generation.Compilation.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Route_page_requires_the_strongly_typed_page_contract()
    {
        const string source = """
            using ZFramework.Web;
            [ZRoute("/broken")]
            public sealed class BrokenPage;
            """;

        Generation generation = Generate(source);

        Assert.Contains(generation.Diagnostics, static diagnostic => diagnostic.Id == "ZRT0002");
        Assert.Equal(string.Empty, generation.Source);
    }

    private static Generation Generate(string source)
    {
        string[] paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(ZRouteAttribute).Assembly.Location)
            .Append(typeof(Ui).Assembly.Location)
            .Append(typeof(ReactiveObject).Assembly.Location)
            .Append(typeof(Microsoft.Extensions.DependencyInjection.ActivatorUtilities).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        MetadataReference[] references = paths
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
        CSharpParseOptions parseOptions =
            CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        CSharpCompilation compilation = CSharpCompilation.Create(
            "RoutePages",
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new RoutePageGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out Compilation updated,
            out ImmutableArray<Diagnostic> diagnostics);
        GeneratorDriverRunResult result = driver.GetRunResult();
        string generated = string.Join(
            Environment.NewLine,
            result.Results.SelectMany(static item => item.GeneratedSources)
                .Select(static item => item.SourceText.ToString()));
        return new Generation(updated, diagnostics.AddRange(result.Diagnostics), generated);
    }

    private sealed record Generation(
        Compilation Compilation,
        ImmutableArray<Diagnostic> Diagnostics,
        string Source);
}
