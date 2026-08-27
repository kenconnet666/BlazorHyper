using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace ZFramework.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class PluginManifestGenerator : IIncrementalGenerator
{
    public const string CatalogTypeName = "ZFramework.Generated.PluginManifestCatalog";
    private const string DefinitionAttribute = "ZFramework.Abstractions.PluginDefinitionAttribute";
    private const string DependencyAttribute = "ZFramework.Abstractions.PluginDependencyAttribute";
    private const string ProvidesAttribute = "ZFramework.Abstractions.PluginProvidesCapabilityAttribute";
    private const string RequiresAttribute = "ZFramework.Abstractions.PluginRequiresCapabilityAttribute";
    private const string PluginContract = "ZFramework.Abstractions.IPlugin";

    private static readonly Regex StableId = new Regex(
        "^[a-z][a-z0-9]*(?:[._-][a-z0-9]+)*$",
        RegexOptions.CultureInvariant);

    private static readonly DiagnosticDescriptor InvalidDefinition = new DiagnosticDescriptor(
        "ZPL0001",
        "Plugin definition metadata is invalid",
        "Plugin definition is invalid: {0}",
        "ZFramework.Plugins",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor InvalidEntry = new DiagnosticDescriptor(
        "ZPL0002",
        "Plugin entry type must implement IPlugin",
        "Plugin entry type '{0}' must be a concrete type implementing IPlugin",
        "ZFramework.Plugins",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor DuplicateMetadata = new DiagnosticDescriptor(
        "ZPL0003",
        "Plugin metadata IDs must be unique",
        "Plugin metadata contains duplicate ID '{0}'",
        "ZFramework.Plugins",
        DiagnosticSeverity.Error,
        true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(
            context.CompilationProvider,
            static (productionContext, compilation) => Generate(productionContext, compilation));
    }

    private static void Generate(SourceProductionContext context, Compilation compilation)
    {
        ImmutableArray<AttributeData> attributes = compilation.Assembly.GetAttributes();
        AttributeData[] definitions = attributes.Where(attribute => Is(attribute, DefinitionAttribute)).ToArray();
        if (definitions.Length == 0) return;
        Location location = definitions[0].ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                            ?? Location.None;
        if (definitions.Length != 1)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                InvalidDefinition,
                location,
                "exactly one PluginDefinitionAttribute is required"));
            return;
        }

        if (!TryDefinition(definitions[0], out Definition? definition, out string? error) || definition is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(InvalidDefinition, location, error));
            return;
        }

        INamedTypeSymbol? pluginContract = compilation.GetTypeByMetadataName(PluginContract);
        if (pluginContract is null || definition.EntryType.TypeKind != TypeKind.Class ||
            definition.EntryType.IsAbstract || !definition.EntryType.AllInterfaces.Contains(
                pluginContract,
                SymbolEqualityComparer.Default))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                InvalidEntry,
                location,
                definition.EntryType.ToDisplayString()));
            return;
        }

        MetadataModel model = ReadMetadata(attributes, definition, compilation, context, location);
        if (model.Invalid) return;
        string fingerprint = ComputeSourceFingerprint(compilation, context.CancellationToken);
        context.AddSource(
            "PluginManifestCatalog.g.cs",
            SourceText.From(Render(compilation.AssemblyName!, definition, model, fingerprint), Encoding.UTF8));
    }

    private static MetadataModel ReadMetadata(
        ImmutableArray<AttributeData> attributes,
        Definition definition,
        Compilation compilation,
        SourceProductionContext context,
        Location location)
    {
        var dependencies = new List<Dependency>();
        var provides = new List<Provides>();
        var requires = new List<Requires>();
        bool invalid = false;

        foreach (AttributeData attribute in attributes.Where(attribute => Is(attribute, DependencyAttribute)))
        {
            ImmutableArray<TypedConstant> values = attribute.ConstructorArguments;
            if (values.Length != 4 || values[0].Value is not string pluginId ||
                values[1].Value is not string version || values[2].Value is not int kind)
            {
                invalid |= ReportInvalid(context, attribute, location, "dependency arguments are malformed");
                continue;
            }
            string? entryId = values[3].Value as string;
            if (!IsStableId(pluginId) || (entryId is not null && !IsStableId(entryId)))
            {
                invalid |= ReportInvalid(context, attribute, location, $"dependency ID '{pluginId}/{entryId}' is invalid");
                continue;
            }
            dependencies.Add(new Dependency(pluginId, version, kind, entryId));
        }

        foreach (AttributeData attribute in attributes.Where(attribute => Is(attribute, ProvidesAttribute)))
        {
            ImmutableArray<TypedConstant> values = attribute.ConstructorArguments;
            if (values.Length != 3 || values[0].Value is not string contract ||
                values[1].Value is not INamedTypeSymbol contractType)
            {
                invalid |= ReportInvalid(context, attribute, location, "provided capability arguments are malformed");
                continue;
            }
            string? qualifier = values[2].Value as string;
            if (!IsStableId(contract) || (qualifier is not null && !IsStableId(qualifier)))
            {
                invalid |= ReportInvalid(context, attribute, location, $"provided capability '{contract}:{qualifier}' is invalid");
                continue;
            }
            if (SymbolEqualityComparer.Default.Equals(contractType.ContainingAssembly, compilation.Assembly))
            {
                invalid |= ReportInvalid(
                    context,
                    attribute,
                    location,
                    $"capability contract '{contractType}' is declared inside the collectible plugin assembly");
                continue;
            }
            provides.Add(new Provides(contract, qualifier, contractType));
        }

        foreach (AttributeData attribute in attributes.Where(attribute => Is(attribute, RequiresAttribute)))
        {
            ImmutableArray<TypedConstant> values = attribute.ConstructorArguments;
            if (values.Length != 4 || values[0].Value is not string contract ||
                values[1].Value is not int kind || values[2].Value is not int changePolicy)
            {
                invalid |= ReportInvalid(context, attribute, location, "required capability arguments are malformed");
                continue;
            }
            string? qualifier = values[3].Value as string;
            if (!IsStableId(contract) || (qualifier is not null && !IsStableId(qualifier)))
            {
                invalid |= ReportInvalid(context, attribute, location, $"required capability '{contract}:{qualifier}' is invalid");
                continue;
            }
            requires.Add(new Requires(contract, qualifier, kind, changePolicy));
        }

        invalid |= ReportDuplicates(
            context,
            dependencies.Select(value => $"dependency:{value.PluginId}:{value.EntryId}"),
            location);
        invalid |= ReportDuplicates(
            context,
            provides.Select(value => $"provides:{value.Contract}:{value.Qualifier}"),
            location);
        invalid |= ReportDuplicates(
            context,
            requires.Select(value => $"requires:{value.Contract}:{value.Qualifier}"),
            location);
        return new MetadataModel(dependencies, provides, requires, invalid);
    }

    private static bool TryDefinition(
        AttributeData attribute,
        out Definition? definition,
        out string? error)
    {
        ImmutableArray<TypedConstant> values = attribute.ConstructorArguments;
        if (values.Length != 5 || values[0].Value is not string id ||
            values[1].Value is not string version || values[2].Value is not string hostApi ||
            values[3].Value is not INamedTypeSymbol entryType || values[4].Value is not int grade)
        {
            definition = null;
            error = "attribute arguments are malformed";
            return false;
        }
        if (!IsStableId(id))
        {
            definition = null;
            error = $"plugin ID '{id}' is invalid";
            return false;
        }
        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(hostApi))
        {
            definition = null;
            error = "version and Host API range are required";
            return false;
        }
        definition = new Definition(id, version, hostApi, entryType, grade);
        error = null;
        return true;
    }

    private static string Render(
        string assemblyName,
        Definition definition,
        MetadataModel model,
        string fingerprint)
    {
        string entryType = definition.EntryType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated />")
            .AppendLine("#nullable enable")
            .AppendLine("namespace ZFramework.Generated;")
            .AppendLine()
            .AppendLine("public static class PluginManifestCatalog")
            .AppendLine("{")
            .Append("    public const string SourceFingerprint = ").Append(Literal(fingerprint)).AppendLine(";")
            .AppendLine("    public static global::ZFramework.Abstractions.ContentHash SourceContentHash => new(SourceFingerprint);")
            .AppendLine()
            .AppendLine("    public static global::ZFramework.Abstractions.PluginManifest Create(")
            .AppendLine("        global::ZFramework.Abstractions.ContentHash contentHash,")
            .AppendLine("        global::ZFramework.Abstractions.PluginPackageSignature? signature = null)")
            .AppendLine("    {")
            .AppendLine("        return new global::ZFramework.Abstractions.PluginManifest(")
            .Append("            new global::ZFramework.Abstractions.PluginId(").Append(Literal(definition.Id)).AppendLine("),")
            .Append("            new global::ZFramework.Abstractions.SemanticVersion(").Append(Literal(definition.Version)).AppendLine("),")
            .Append("            new global::ZFramework.Abstractions.SemanticVersionRange(").Append(Literal(definition.HostApi)).AppendLine("),")
            .Append("            ").Append(Literal(assemblyName + ".dll")).AppendLine(",")
            .Append("            typeof(").Append(entryType).AppendLine(").FullName!,")
            .Append("            (global::ZFramework.Abstractions.PluginGrade)").Append(definition.Grade).AppendLine(",")
            .AppendLine("            new global::ZFramework.Abstractions.PluginDependency[]")
            .AppendLine("            {");
        foreach (Dependency dependency in model.Dependencies.OrderBy(value => value.PluginId, StringComparer.Ordinal))
        {
            source.Append("                new(new global::ZFramework.Abstractions.PluginId(")
                .Append(Literal(dependency.PluginId)).Append("), new global::ZFramework.Abstractions.SemanticVersionRange(")
                .Append(Literal(dependency.Version)).Append("), (global::ZFramework.Abstractions.PluginDependencyKind)")
                .Append(dependency.Kind).Append(", ")
                .Append(dependency.EntryId is null
                    ? "null"
                    : "new global::ZFramework.Abstractions.PluginEntryId(" + Literal(dependency.EntryId) + ")")
                .AppendLine("),");
        }
        source.AppendLine("            },")
            .AppendLine("            new global::ZFramework.Abstractions.CapabilityDeclaration[]")
            .AppendLine("            {");
        foreach (Provides provided in model.Provides.OrderBy(value => value.Contract, StringComparer.Ordinal))
        {
            string type = provided.ContractType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            source.Append("                new(new global::ZFramework.Abstractions.CapabilityId(")
                .Append(Literal(provided.Contract)).Append(", ").Append(NullableLiteral(provided.Qualifier)).Append("), ")
                .Append("typeof(").Append(type).Append(").Assembly.GetName().Name!, typeof(")
                .Append(type).AppendLine(").FullName!),");
        }
        source.AppendLine("            },")
            .AppendLine("            new global::ZFramework.Abstractions.CapabilityRequirement[]")
            .AppendLine("            {");
        foreach (Requires required in model.Requires.OrderBy(value => value.Contract, StringComparer.Ordinal))
        {
            source.Append("                new(new global::ZFramework.Abstractions.CapabilityId(")
                .Append(Literal(required.Contract)).Append(", ").Append(NullableLiteral(required.Qualifier)).Append("), ")
                .Append("(global::ZFramework.Abstractions.CapabilityRequirementKind)").Append(required.Kind).Append(", ")
                .Append("(global::ZFramework.Abstractions.OptionalCapabilityChangePolicy)").Append(required.ChangePolicy)
                .AppendLine("),");
        }
        source.AppendLine("            },")
            .AppendLine("            contentHash,")
            .AppendLine("            signature)")
            .AppendLine("        {")
            .AppendLine("            GeneratedSourceHash = SourceContentHash")
            .AppendLine("        };")
            .AppendLine("    }")
            .AppendLine()
            .AppendLine("    public static global::ZFramework.Abstractions.PluginProfileEntry CreateProfile(")
            .AppendLine("        global::ZFramework.Abstractions.PluginEntryId entryId,")
            .AppendLine("        global::ZFramework.Abstractions.ContentHash contentHash,")
            .AppendLine("        bool enabled = true,")
            .AppendLine("        global::System.Text.Json.Nodes.JsonObject? configuration = null) =>")
            .AppendLine("        new(entryId, Create(contentHash), enabled, configuration ?? new());")
            .AppendLine("}");
        return source.ToString();
    }

    private static string ComputeSourceFingerprint(Compilation compilation, System.Threading.CancellationToken cancellationToken)
    {
        var hashes = new List<string>();
        using SHA256 sha = SHA256.Create();
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalized = tree.GetText(cancellationToken).ToString().Replace("\r\n", "\n");
            hashes.Add(ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(normalized))));
        }
        hashes.Sort(StringComparer.Ordinal);
        string aggregate = (compilation.AssemblyName ?? string.Empty) + "\n" + string.Join("\n", hashes);
        return ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(aggregate)));
    }

    private static bool ReportInvalid(
        SourceProductionContext context,
        AttributeData attribute,
        Location fallback,
        string message)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            InvalidDefinition,
            attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? fallback,
            message));
        return true;
    }

    private static bool ReportDuplicates(
        SourceProductionContext context,
        IEnumerable<string> ids,
        Location location)
    {
        bool invalid = false;
        foreach (IGrouping<string, string> duplicate in ids.GroupBy(value => value, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            context.ReportDiagnostic(Diagnostic.Create(DuplicateMetadata, location, duplicate.Key));
            invalid = true;
        }
        return invalid;
    }

    private static bool Is(AttributeData attribute, string name) =>
        string.Equals(attribute.AttributeClass?.ToDisplayString(), name, StringComparison.Ordinal);

    private static bool IsStableId(string value) => value.Length <= 160 && StableId.IsMatch(value);
    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);
    private static string NullableLiteral(string? value) => value is null ? "null" : Literal(value);
    private static string ToHex(byte[] value) => string.Concat(value.Select(item => item.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));

    private sealed class Definition(string id, string version, string hostApi, INamedTypeSymbol entryType, int grade)
    {
        public string Id { get; } = id;
        public string Version { get; } = version;
        public string HostApi { get; } = hostApi;
        public INamedTypeSymbol EntryType { get; } = entryType;
        public int Grade { get; } = grade;
    }

    private sealed class Dependency(string pluginId, string version, int kind, string? entryId)
    {
        public string PluginId { get; } = pluginId;
        public string Version { get; } = version;
        public int Kind { get; } = kind;
        public string? EntryId { get; } = entryId;
    }

    private sealed class Provides(string contract, string? qualifier, INamedTypeSymbol contractType)
    {
        public string Contract { get; } = contract;
        public string? Qualifier { get; } = qualifier;
        public INamedTypeSymbol ContractType { get; } = contractType;
    }

    private sealed class Requires(string contract, string? qualifier, int kind, int changePolicy)
    {
        public string Contract { get; } = contract;
        public string? Qualifier { get; } = qualifier;
        public int Kind { get; } = kind;
        public int ChangePolicy { get; } = changePolicy;
    }

    private sealed class MetadataModel(
        IReadOnlyList<Dependency> dependencies,
        IReadOnlyList<Provides> provides,
        IReadOnlyList<Requires> requires,
        bool invalid)
    {
        public IReadOnlyList<Dependency> Dependencies { get; } = dependencies;
        public IReadOnlyList<Provides> Provides { get; } = provides;
        public IReadOnlyList<Requires> Requires { get; } = requires;
        public bool Invalid { get; } = invalid;
    }
}
