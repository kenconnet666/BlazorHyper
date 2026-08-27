using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using ZFramework.Abstractions;

namespace ZFramework.Generators.Tests;

public sealed class PluginManifestGeneratorTests
{
    private const string ValidSource = """
        using ZFramework.Abstractions;
        [assembly: PluginDefinition("z.test.orders", "1.2.3", "[0.1.0,0.2.0)", typeof(Orders.Plugin), PluginGrade.LivePlugin)]
        [assembly: PluginDependency("z.test.auth", "[1.0.0,2.0.0)")]
        [assembly: PluginProvidesCapability("test.disposable", typeof(System.IDisposable))]
        [assembly: PluginRequiresCapability("test.clock", CapabilityRequirementKind.Optional)]
        namespace Orders
        {
            public sealed class Plugin : IPlugin
            {
                public System.Threading.Tasks.ValueTask ConfigureAsync(
                    IPluginContext context,
                    System.Threading.CancellationToken cancellationToken) =>
                    System.Threading.Tasks.ValueTask.CompletedTask;
            }
        }
        """;

    [Fact]
    public void Strongly_typed_attributes_generate_a_buildable_manifest_catalog()
    {
        Generation generation = Generate(ValidSource);
        Assert.DoesNotContain(generation.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("class PluginManifestCatalog", generation.Source, StringComparison.Ordinal);
        Assert.Contains("z.test.orders", generation.Source, StringComparison.Ordinal);
        Assert.Contains("GeneratedSourceHash", generation.Source, StringComparison.Ordinal);
        Assert.DoesNotContain(
            generation.Compilation.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Source_fingerprint_changes_when_plugin_source_changes()
    {
        Generation first = Generate(ValidSource);
        Generation second = Generate(ValidSource + Environment.NewLine + "// changed behavior");
        Assert.NotEqual(ExtractFingerprint(first.Source), ExtractFingerprint(second.Source));
    }

    [Fact]
    public void Entry_type_must_implement_IPlugin()
    {
        const string source = """
            using ZFramework.Abstractions;
            [assembly: PluginDefinition("z.test.bad", "1.0.0", "[0.1.0,0.2.0)", typeof(Bad.Entry))]
            namespace Bad { public sealed class Entry { } }
            """;
        Generation generation = Generate(source);
        Assert.Contains(generation.Diagnostics, static diagnostic => diagnostic.Id == "ZPL0002");
        Assert.Equal(string.Empty, generation.Source);
    }

    private static Generation Generate(string source)
    {
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(IPlugin).Assembly.Location)
            .Append(typeof(NuGet.Versioning.NuGetVersion).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        MetadataReference[] references = paths
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
        CSharpParseOptions parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Orders.Plugin",
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new PluginManifestGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out Compilation updated,
            out ImmutableArray<Diagnostic> diagnostics);
        GeneratorDriverRunResult result = driver.GetRunResult();
        string generated = result.Results
            .SelectMany(static item => item.GeneratedSources)
            .Select(static item => item.SourceText.ToString())
            .SingleOrDefault() ?? string.Empty;
        return new Generation(updated, diagnostics.AddRange(result.Diagnostics), generated);
    }

    private static string ExtractFingerprint(string source)
    {
        const string marker = "SourceFingerprint = \"";
        int start = source.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        return source.Substring(start, 64);
    }

    private sealed record Generation(
        Compilation Compilation,
        ImmutableArray<Diagnostic> Diagnostics,
        string Source);
}
