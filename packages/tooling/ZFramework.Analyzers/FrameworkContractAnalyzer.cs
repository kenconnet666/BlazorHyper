using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ZFramework.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FrameworkContractAnalyzer : DiagnosticAnalyzer
{
    public const string PublicZuiPrefixId = "ZUI1001";
    public const string ReservedZuiPrefixId = "ZUI1002";
    public const string ComputedWriteId = "ZRX1001";
    public const string MutableStaticId = "ZPL2001";
    public const string ComponentBaseId = "ZPL2003";

    private static readonly DiagnosticDescriptor PublicZuiPrefix = new DiagnosticDescriptor(
        PublicZuiPrefixId,
        "Public ZUI component name must start with Z",
        "Public shared ZUI API '{0}' must start with the reserved 'Z' prefix",
        "Zui.Naming",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor ReservedZuiPrefix = new DiagnosticDescriptor(
        ReservedZuiPrefixId,
        "Z prefix is reserved for shared ZUI components",
        "Business UI extension '{0}' cannot use the reserved 'Z' prefix",
        "Zui.Naming",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor ComputedWrite = new DiagnosticDescriptor(
        ComputedWriteId,
        "Computed calculation writes reactive state",
        "Computed method '{0}' cannot write reactive state member '{1}'",
        "Zui.Reactivity",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor MutableStatic = new DiagnosticDescriptor(
        MutableStaticId,
        "LivePlugin declares mutable static state",
        "LivePlugin member '{0}' is mutable static state and would escape its generation",
        "ZFramework.Plugins",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor PluginComponentBase = new DiagnosticDescriptor(
        ComponentBaseId,
        "LivePlugin declares ComponentBase",
        "LivePlugin type '{0}' cannot derive from ComponentBase; compose PluginPage with Ui instead",
        "ZFramework.Plugins",
        DiagnosticSeverity.Error,
        true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            PublicZuiPrefix,
            ReservedZuiPrefix,
            ComputedWrite,
            MutableStatic,
            PluginComponentBase);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(StartAnalysis);
    }

    private static void StartAnalysis(CompilationStartAnalysisContext context)
    {
        bool sharedZui = IsSharedZuiLibrary(
            context.Compilation.AssemblyName,
            context.Options.AnalyzerConfigOptionsProvider.GlobalOptions);
        bool livePlugin = IsLivePlugin(context.Options.AnalyzerConfigOptionsProvider.GlobalOptions);
        INamedTypeSymbol? reactiveObject = context.Compilation.GetTypeByMetadataName("Zui.Reactivity.ReactiveObject");
        INamedTypeSymbol? reactiveComputed = context.Compilation.GetTypeByMetadataName("Zui.Reactivity.ReactiveComputedAttribute");
        INamedTypeSymbol? reactiveProperty = context.Compilation.GetTypeByMetadataName("Zui.Reactivity.ReactivePropertyAttribute");
        INamedTypeSymbol? componentBase = context.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Components.ComponentBase");
        INamedTypeSymbol? uiType = context.Compilation.GetTypeByMetadataName("Zui.Blazor.Ui");

        context.RegisterSymbolAction(
            symbolContext => AnalyzeNamedType(symbolContext, sharedZui, livePlugin, componentBase),
            SymbolKind.NamedType);
        context.RegisterSymbolAction(
            symbolContext => AnalyzeMethod(symbolContext, sharedZui, uiType),
            SymbolKind.Method);

        if (livePlugin)
        {
            context.RegisterSymbolAction(AnalyzeLivePluginField, SymbolKind.Field);
            context.RegisterSymbolAction(AnalyzeLivePluginProperty, SymbolKind.Property);
            context.RegisterSymbolAction(AnalyzeLivePluginEvent, SymbolKind.Event);
        }

        if (reactiveObject != null && reactiveComputed != null && reactiveProperty != null)
        {
            context.RegisterOperationAction(
                operationContext => AnalyzeReactiveWrite(
                    operationContext,
                    reactiveObject,
                    reactiveComputed,
                    reactiveProperty),
                OperationKind.SimpleAssignment,
                OperationKind.CompoundAssignment,
                OperationKind.Increment,
                OperationKind.Decrement);
        }
    }

    private static void AnalyzeNamedType(
        SymbolAnalysisContext context,
        bool sharedZui,
        bool livePlugin,
        INamedTypeSymbol? componentBase)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.Locations.All(location => !location.IsInSource)) return;
        if (sharedZui && type.DeclaredAccessibility == Accessibility.Public &&
            !type.Name.StartsWith("Z", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                PublicZuiPrefix,
                type.Locations.First(location => location.IsInSource),
                type.Name));
        }

        if (livePlugin && componentBase != null && DerivesFrom(type, componentBase))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                PluginComponentBase,
                type.Locations.First(location => location.IsInSource),
                type.ToDisplayString()));
        }
    }

    private static void AnalyzeMethod(
        SymbolAnalysisContext context,
        bool sharedZui,
        INamedTypeSymbol? uiType)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.MethodKind != MethodKind.Ordinary || method.DeclaredAccessibility != Accessibility.Public ||
            !method.IsStatic || !method.IsExtensionMethod || method.Parameters.Length == 0 ||
            uiType == null || !SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, uiType) ||
            method.Locations.All(location => !location.IsInSource))
        {
            return;
        }

        Location location = method.Locations.First(candidate => candidate.IsInSource);
        if (sharedZui && !method.Name.StartsWith("Z", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(PublicZuiPrefix, location, method.Name));
        }
        else if (!sharedZui && method.Name.StartsWith("Z", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(ReservedZuiPrefix, location, method.Name));
        }
    }

    private static void AnalyzeLivePluginField(SymbolAnalysisContext context)
    {
        var field = (IFieldSymbol)context.Symbol;
        if (field.IsStatic && !field.IsConst && !field.IsReadOnly &&
            field.Locations.Any(location => location.IsInSource))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                MutableStatic,
                field.Locations.First(location => location.IsInSource),
                field.ToDisplayString()));
        }
    }

    private static void AnalyzeLivePluginProperty(SymbolAnalysisContext context)
    {
        var property = (IPropertySymbol)context.Symbol;
        if (property.IsStatic && property.SetMethod != null &&
            property.Locations.Any(location => location.IsInSource))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                MutableStatic,
                property.Locations.First(location => location.IsInSource),
                property.ToDisplayString()));
        }
    }

    private static void AnalyzeLivePluginEvent(SymbolAnalysisContext context)
    {
        var eventSymbol = (IEventSymbol)context.Symbol;
        if (eventSymbol.IsStatic && eventSymbol.Locations.Any(location => location.IsInSource))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                MutableStatic,
                eventSymbol.Locations.First(location => location.IsInSource),
                eventSymbol.ToDisplayString()));
        }
    }

    private static void AnalyzeReactiveWrite(
        OperationAnalysisContext context,
        INamedTypeSymbol reactiveObject,
        INamedTypeSymbol reactiveComputed,
        INamedTypeSymbol reactiveProperty)
    {
        IMethodSymbol? containingMethod = context.ContainingSymbol as IMethodSymbol;
        if (containingMethod == null || !DerivesFrom(containingMethod.ContainingType, reactiveObject) ||
            !IsComputedMethod(containingMethod, reactiveComputed))
        {
            return;
        }

        IOperation target;
        switch (context.Operation)
        {
            case IAssignmentOperation assignment:
                target = assignment.Target;
                break;
            case IIncrementOrDecrementOperation increment:
                target = increment.Target;
                break;
            default:
                return;
        }

        ISymbol? written = null;
        if (target is IPropertyReferenceOperation property &&
            property.Property.SetMethod != null &&
            DerivesFrom(property.Property.ContainingType, reactiveObject))
        {
            written = property.Property;
        }
        else if (target is IFieldReferenceOperation field &&
                 HasAttribute(field.Field, reactiveProperty))
        {
            written = field.Field;
        }

        if (written != null)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                ComputedWrite,
                target.Syntax.GetLocation(),
                containingMethod.Name,
                written.Name));
        }
    }

    private static bool IsComputedMethod(IMethodSymbol method, INamedTypeSymbol computedAttribute)
    {
        foreach (IPropertySymbol property in method.ContainingType.GetMembers().OfType<IPropertySymbol>())
        {
            AttributeData? attribute = property.GetAttributes()
                .FirstOrDefault(candidate => SymbolEqualityComparer.Default.Equals(candidate.AttributeClass, computedAttribute));
            if (attribute != null && attribute.ConstructorArguments.Length == 1 &&
                string.Equals(attribute.ConstructorArguments[0].Value as string, method.Name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attribute) =>
        symbol.GetAttributes().Any(candidate =>
            SymbolEqualityComparer.Default.Equals(candidate.AttributeClass, attribute));

    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType)) return true;
        }

        return false;
    }

    private static bool IsSharedZuiLibrary(
        string? assemblyName,
        AnalyzerConfigOptions options)
    {
        if (TryGetBuildProperty(options, "BlazorHyperSharedZuiLibrary", out string? value) &&
            !string.IsNullOrWhiteSpace(value))
        {
            return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        string name = assemblyName ?? string.Empty;
        return string.Equals(name, "Zui.Components", StringComparison.Ordinal) ||
               name.StartsWith("Zui.Components.", StringComparison.Ordinal);
    }

    private static bool IsLivePlugin(AnalyzerConfigOptions options) =>
        TryGetBuildProperty(options, "BlazorHyperPluginGrade", out string? value) &&
        string.Equals(value, "LivePlugin", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetBuildProperty(
        AnalyzerConfigOptions options,
        string name,
        out string? value) =>
        options.TryGetValue(
            "build_property." + name,
            out value);
}
