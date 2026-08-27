using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Zui.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class ReactiveStateGenerator : IIncrementalGenerator
{
    private static readonly SymbolDisplayFormat TypeDisplayFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
    private const string ReactivePropertyAttribute =
        "Zui.Reactivity.ReactivePropertyAttribute";
    private const string ReactiveComputedAttribute =
        "Zui.Reactivity.ReactiveComputedAttribute";
    private const string ReactiveObjectType =
        "Zui.Reactivity.ReactiveObject";

    private static readonly DiagnosticDescriptor TypeMustBePartial = new(
        "ZRX0001",
        "Reactive state type must be partial",
        "Type '{0}' contains reactive fields and must be declared partial",
        "Zui.Reactivity",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor TypeMustDeriveReactiveObject = new(
        "ZRX0002",
        "Reactive state type must derive ReactiveObject",
        "Type '{0}' contains reactive fields and must derive from Zui.Reactivity.ReactiveObject",
        "Zui.Reactivity",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedType = new(
        "ZRX0003",
        "Reactive state type shape is not supported",
        "Type '{0}' must be a non-generic top-level class",
        "Zui.Reactivity",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidField = new(
        "ZRX0004",
        "Reactive field is invalid",
        "Field '{0}' must be an instance, non-readonly field whose generated property name is unique",
        "Zui.Reactivity",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidComputed = new(
        "ZRX0005",
        "Reactive computed property is invalid",
        "Computed property '{0}' must be a get-only partial property and name one unique parameterless instance method with the same return type",
        "Zui.Reactivity",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<IFieldSymbol> fields = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ReactivePropertyAttribute,
                static (node, _) => node is VariableDeclaratorSyntax,
                static (syntaxContext, _) => (IFieldSymbol)syntaxContext.TargetSymbol);

        IncrementalValuesProvider<IPropertySymbol> computed = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                ReactiveComputedAttribute,
                static (node, _) => node is PropertyDeclarationSyntax,
                static (syntaxContext, _) => (IPropertySymbol)syntaxContext.TargetSymbol);

        context.RegisterSourceOutput(
            fields.Collect().Combine(computed.Collect()),
            static (productionContext, symbols) =>
                Emit(productionContext, symbols.Left, symbols.Right));
    }

    private static void Emit(
        SourceProductionContext context,
        ImmutableArray<IFieldSymbol> fields,
        ImmutableArray<IPropertySymbol> computed)
    {
        IEnumerable<INamedTypeSymbol> types = fields
            .Where(static field => field is not null)
            .Select(static field => field!.ContainingType!)
            .Concat(
                computed
                    .Where(static property => property is not null)
                    .Select(static property => property!.ContainingType!))
            .Distinct(NamedTypeSymbolComparer.Instance);

        foreach (INamedTypeSymbol type in types)
        {
            Location location = type.Locations.FirstOrDefault() ?? Location.None;

            if (type.ContainingType is not null || type.TypeParameters.Length != 0 || type.TypeKind != TypeKind.Class)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(UnsupportedType, location, type.ToDisplayString()));
                continue;
            }

            if (!IsPartial(type))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(TypeMustBePartial, location, type.ToDisplayString()));
                continue;
            }

            if (!DerivesFrom(type, ReactiveObjectType))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(TypeMustDeriveReactiveObject, location, type.ToDisplayString()));
                continue;
            }

            var properties = new List<ReactivePropertyModel>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            bool invalid = false;

            foreach (IFieldSymbol field in fields
                         .Where(field => SymbolEqualityComparer.Default.Equals(field.ContainingType, type))
                         .OrderBy(static field => field.Locations[0].SourceSpan.Start))
            {
                string propertyName = GetPropertyName(field);
                bool collides = type.GetMembers(propertyName).Length != 0 || !names.Add(propertyName);
                if (field.IsStatic || field.IsReadOnly || collides || string.IsNullOrWhiteSpace(propertyName))
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            InvalidField,
                            field.Locations.FirstOrDefault() ?? location,
                            field.ToDisplayString()));
                    invalid = true;
                    continue;
                }

                properties.Add(
                    new ReactivePropertyModel(
                        field.Name,
                        propertyName,
                        field.Type.ToDisplayString(TypeDisplayFormat)));
            }

            var computedProperties = new List<ReactiveComputedModel>();
            foreach (IPropertySymbol property in computed
                         .Where(property => SymbolEqualityComparer.Default.Equals(property.ContainingType, type))
                         .OrderBy(static property => property.Locations[0].SourceSpan.Start))
            {
                string? methodName = GetComputedMethodName(property);
                IMethodSymbol[] methods = methodName is null
                    ? []
                    : type.GetMembers(methodName)
                        .OfType<IMethodSymbol>()
                        .Where(method =>
                            !method.IsStatic &&
                            method.Parameters.Length == 0 &&
                            SymbolEqualityComparer.Default.Equals(method.ReturnType, property.Type))
                        .ToArray();

                bool valid = property.GetMethod is not null &&
                             property.SetMethod is null &&
                             IsPartialDefinition(property) &&
                             methods.Length == 1;
                if (!valid)
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            InvalidComputed,
                            property.Locations.FirstOrDefault() ?? location,
                            property.ToDisplayString()));
                    invalid = true;
                    continue;
                }

                computedProperties.Add(
                    new ReactiveComputedModel(
                        property.Name,
                        property.Type.ToDisplayString(TypeDisplayFormat),
                        methods[0].Name,
                        GetAccessibility(property.DeclaredAccessibility)));
            }

            if (invalid || (properties.Count == 0 && computedProperties.Count == 0))
            {
                continue;
            }

            string source = Render(type, properties, computedProperties);
            string hintName = Sanitize(type.ToDisplayString()) + ".ReactiveState.g.cs";
            context.AddSource(hintName, SourceText.From(source, Encoding.UTF8));
        }
    }

    private static string Render(
        INamedTypeSymbol type,
        IReadOnlyList<ReactivePropertyModel> properties,
        IReadOnlyList<ReactiveComputedModel> computedProperties)
    {
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated />");
        source.AppendLine("#nullable enable");

        if (!type.ContainingNamespace.IsGlobalNamespace)
        {
            source.Append("namespace ")
                .Append(type.ContainingNamespace.ToDisplayString())
                .AppendLine(";")
                .AppendLine();
        }

        source.Append(GetAccessibility(type.DeclaredAccessibility))
            .Append(' ');

        if (type.IsSealed)
        {
            source.Append("sealed ");
        }
        else if (type.IsAbstract)
        {
            source.Append("abstract ");
        }

        source.Append("partial class ")
            .Append(type.Name)
            .AppendLine()
            .AppendLine("{");

        foreach (ReactivePropertyModel property in properties)
        {
            source.Append("    private readonly global::Zui.Reactivity.ReactiveCell __zrx_")
                .Append(property.FieldName.TrimStart('_'))
                .Append(" = new(\"")
                .Append(property.PropertyName)
                .AppendLine("\");");
            source.AppendLine();
            source.Append("    public ")
                .Append(property.TypeName)
                .Append(' ')
                .Append(property.PropertyName)
                .AppendLine()
                .AppendLine("    {")
                .Append("        get => Read(")
                .Append(property.FieldName)
                .Append(", __zrx_")
                .Append(property.FieldName.TrimStart('_'))
                .AppendLine(");")
                .Append("        set => Write(ref ")
                .Append(property.FieldName)
                .Append(", value, __zrx_")
                .Append(property.FieldName.TrimStart('_'))
                .AppendLine(");")
                .AppendLine("    }")
                .AppendLine();
        }

        foreach (ReactiveComputedModel property in computedProperties)
        {
            source.Append("    private readonly global::Zui.Reactivity.ReactiveComputedCell<")
                .Append(property.TypeName)
                .Append("> __zrx_computed_")
                .Append(property.PropertyName)
                .Append(" = new(\"")
                .Append(property.PropertyName)
                .AppendLine("\");");
            source.AppendLine();
            source.Append("    ")
                .Append(property.Accessibility)
                .Append(" partial ")
                .Append(property.TypeName)
                .Append(' ')
                .Append(property.PropertyName)
                .AppendLine()
                .AppendLine("    {")
                .Append("        get => ReadComputed(__zrx_computed_")
                .Append(property.PropertyName)
                .Append(", ")
                .Append(property.MethodName)
                .AppendLine(");")
                .AppendLine("    }")
                .AppendLine();
        }

        source.AppendLine("}");
        return source.ToString();
    }

    private static string GetPropertyName(IFieldSymbol field)
    {
        AttributeData? attribute = field.GetAttributes()
            .FirstOrDefault(static attribute =>
                attribute.AttributeClass?.ToDisplayString() == ReactivePropertyAttribute);

        KeyValuePair<string, TypedConstant> configured = attribute?.NamedArguments
            .FirstOrDefault(static argument => argument.Key == "Name") ?? default;
        if (configured.Value.Value is string explicitName && !string.IsNullOrWhiteSpace(explicitName))
        {
            return explicitName;
        }

        string name = field.Name.TrimStart('_');
        return name.Length switch
        {
            0 => string.Empty,
            1 => name.ToUpperInvariant(),
            _ => char.ToUpperInvariant(name[0]) + name.Substring(1)
        };
    }

    private static string? GetComputedMethodName(IPropertySymbol property)
    {
        AttributeData? attribute = property.GetAttributes()
            .FirstOrDefault(static attribute =>
                attribute.AttributeClass?.ToDisplayString() == ReactiveComputedAttribute);

        return attribute?.ConstructorArguments.Length == 1
            ? attribute.ConstructorArguments[0].Value as string
            : null;
    }

    private static bool IsPartialDefinition(IPropertySymbol property) => property
        .DeclaringSyntaxReferences
        .Select(static reference => reference.GetSyntax())
        .OfType<PropertyDeclarationSyntax>()
        .Any(static declaration =>
            declaration.Modifiers.Any(static modifier =>
                modifier.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword)) &&
            declaration.AccessorList is not null &&
            declaration.AccessorList.Accessors.All(static accessor => accessor.SemicolonToken.IsKind(
                Microsoft.CodeAnalysis.CSharp.SyntaxKind.SemicolonToken)));

    private static bool IsPartial(INamedTypeSymbol type) => type.DeclaringSyntaxReferences
        .Select(static reference => reference.GetSyntax())
        .OfType<TypeDeclarationSyntax>()
        .Any(static declaration => declaration.Modifiers.Any(static modifier =>
            modifier.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword)));

    private static bool DerivesFrom(INamedTypeSymbol type, string metadataName)
    {
        for (INamedTypeSymbol? current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == metadataName)
            {
                return true;
            }
        }

        return false;
    }

    private static string GetAccessibility(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Public => "public",
        Accessibility.Internal => "internal",
        _ => "internal"
    };

    private static string Sanitize(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (char character in value)
        {
            result.Append(char.IsLetterOrDigit(character) ? character : '_');
        }

        return result.ToString();
    }

    private sealed class ReactivePropertyModel
    {
        public ReactivePropertyModel(string fieldName, string propertyName, string typeName)
        {
            FieldName = fieldName;
            PropertyName = propertyName;
            TypeName = typeName;
        }

        public string FieldName { get; }
        public string PropertyName { get; }
        public string TypeName { get; }
    }

    private sealed class ReactiveComputedModel
    {
        public ReactiveComputedModel(
            string propertyName,
            string typeName,
            string methodName,
            string accessibility)
        {
            PropertyName = propertyName;
            TypeName = typeName;
            MethodName = methodName;
            Accessibility = accessibility;
        }

        public string PropertyName { get; }
        public string TypeName { get; }
        public string MethodName { get; }
        public string Accessibility { get; }
    }

    private sealed class NamedTypeSymbolComparer : IEqualityComparer<INamedTypeSymbol>
    {
        public static NamedTypeSymbolComparer Instance { get; } = new NamedTypeSymbolComparer();

        public bool Equals(INamedTypeSymbol? x, INamedTypeSymbol? y) =>
            SymbolEqualityComparer.Default.Equals(x, y);

        public int GetHashCode(INamedTypeSymbol obj) =>
            SymbolEqualityComparer.Default.GetHashCode(obj);
    }
}
