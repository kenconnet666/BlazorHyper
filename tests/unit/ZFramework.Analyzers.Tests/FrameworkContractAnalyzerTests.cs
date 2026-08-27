using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace ZFramework.Analyzers.Tests;

public sealed class FrameworkContractAnalyzerTests
{
    [Fact]
    public async Task Shared_and_business_component_prefixes_are_enforced()
    {
        const string source = """
            namespace Zui.Blazor { public class Ui { } }
            namespace Widgets
            {
                using Zui.Blazor;
                public class Card { }
                public static class Extensions
                {
                    public static void Button(this Ui ui) { }
                    public static void ZBusinessCard(this Ui ui) { }
                }
            }
            """;

        Diagnostic[] shared = await AnalyzeAsync(source, "Zui.Components");
        Assert.Contains(shared, diagnostic => diagnostic.Id == FrameworkContractAnalyzer.PublicZuiPrefixId);
        Diagnostic[] business = await AnalyzeAsync(source, "Business.Ui");
        Assert.Contains(business, diagnostic => diagnostic.Id == FrameworkContractAnalyzer.ReservedZuiPrefixId);
    }

    [Fact]
    public async Task Live_plugin_rejects_mutable_static_state_and_ComponentBase()
    {
        const string source = """
            namespace Microsoft.AspNetCore.Components { public abstract class ComponentBase { } }
            namespace Plugin
            {
                public sealed class State
                {
                    private static int _count;
                    public static string Name { get; set; } = "bad";
                }
                public sealed class BadComponent : Microsoft.AspNetCore.Components.ComponentBase { }
            }
            """;
        Diagnostic[] diagnostics = await AnalyzeAsync(
            source,
            "Orders.Plugin",
            new Dictionary<string, string>
            {
                ["build_property.BlazorHyperPluginGrade"] = "LivePlugin"
            });

        Assert.True(diagnostics.Count(item => item.Id == FrameworkContractAnalyzer.MutableStaticId) >= 2);
        Assert.Contains(diagnostics, item => item.Id == FrameworkContractAnalyzer.ComponentBaseId);
    }

    [Fact]
    public async Task Computed_method_cannot_write_ordinary_reactive_properties()
    {
        const string source = """
            using System;
            namespace Zui.Reactivity
            {
                public class ReactiveObject { }
                [AttributeUsage(AttributeTargets.Property)]
                public sealed class ReactiveComputedAttribute : Attribute
                {
                    public ReactiveComputedAttribute(string methodName) { }
                }
                [AttributeUsage(AttributeTargets.Field)]
                public sealed class ReactivePropertyAttribute : Attribute { }
            }
            namespace App
            {
                using Zui.Reactivity;
                public sealed class State : ReactiveObject
                {
                    public int Count { get; set; }
                    [ReactiveComputed("Calculate")]
                    public int Total => Calculate();
                    private int Calculate() { Count++; return Count; }
                }
            }
            """;
        Diagnostic[] diagnostics = await AnalyzeAsync(source, "App");
        Diagnostic diagnostic = Assert.Single(
            diagnostics,
            item => item.Id == FrameworkContractAnalyzer.ComputedWriteId);
        Assert.Contains("Count", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    private static async Task<Diagnostic[]> AnalyzeAsync(
        string source,
        string assemblyName,
        IReadOnlyDictionary<string, string>? properties = null)
    {
        MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var analyzerOptions = new AnalyzerOptions(
            ImmutableArray<AdditionalText>.Empty,
            new TestOptionsProvider(properties ?? new Dictionary<string, string>()));
        return (await compilation
                .WithAnalyzers(
                    [new FrameworkContractAnalyzer()],
                    new CompilationWithAnalyzersOptions(
                        analyzerOptions,
                        onAnalyzerException: null,
                        concurrentAnalysis: true,
                        logAnalyzerExecutionTime: false,
                        reportSuppressedDiagnostics: false))
                .GetAnalyzerDiagnosticsAsync())
            .OrderBy(static diagnostic => diagnostic.Id, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Location.SourceSpan.Start)
            .ToArray();
    }

    private sealed class TestOptionsProvider(IReadOnlyDictionary<string, string> values)
        : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _options = new TestOptions(values);
        public override AnalyzerConfigOptions GlobalOptions => _options;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;
    }

    private sealed class TestOptions(IReadOnlyDictionary<string, string> values)
        : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
