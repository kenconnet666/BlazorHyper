using System.Security;
using System.Text.RegularExpressions;

namespace ZFramework.Cli;

public static partial class ScaffoldGenerator
{
    public static string ValidateTypeName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!TypeNamePattern().IsMatch(value))
        {
            throw new ArgumentException("Name must be a valid PascalCase C# identifier.", nameof(value));
        }

        return value;
    }

    public static void CreateApp(string name, string destination, string? frameworkRoot)
    {
        name = ValidateTypeName(name);
        string root = PrepareEmptyDestination(destination);
        Write(Path.Combine(root, $"{name}.slnx"), $$"""
            <Solution>
              <Project Path="apps/web/{{name}}.Web.csproj" />
            </Solution>
            """);
        string web = Path.Combine(root, "apps", "web");
        Directory.CreateDirectory(Path.Combine(web, "Components", "Pages"));
        Write(Path.Combine(web, $"{name}.Web.csproj"), Project(
            "Microsoft.NET.Sdk.Web",
            frameworkRoot,
            [
                "packages/web/ZFramework.Web/ZFramework.Web.csproj",
                "packages/zui/Zui.Blazor/Zui.Blazor.csproj",
                "packages/zui/Zui.Components/Zui.Components.csproj"
            ],
            includeGenerator: true));
        Write(Path.Combine(web, "Program.cs"), $$"""
            using {{name}}.Web.Components;
            using ZFramework.Abstractions;
            using ZFramework.Web;
            using Zui.Blazor;

            var builder = WebApplication.CreateBuilder(args);
            builder.WebHost.UseStaticWebAssets();
            builder.Services.AddRazorComponents().AddInteractiveServerComponents();
            builder.Services.AddZuiRuntime();
            builder.Services.AddZFrameworkWeb(new SemanticVersion("0.1.0"));
            var app = builder.Build();
            app.MapStaticAssets();
            app.MapPluginApiGateway();
            app.MapPluginAssets();
            app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
            app.Run();
            """);
        Write(Path.Combine(web, "Components", "_Imports.razor"), $$"""
            @using Microsoft.AspNetCore.Components
            @using Microsoft.AspNetCore.Components.Routing
            @using Microsoft.AspNetCore.Components.Web
            @using static Microsoft.AspNetCore.Components.Web.RenderMode
            @using {{name}}.Web.Components
            """);
        Write(Path.Combine(web, "Components", "App.razor"), """
            <!DOCTYPE html>
            <html lang="zh-CN">
            <head>
                <meta charset="utf-8" />
                <meta name="viewport" content="width=device-width, initial-scale=1" />
                <HeadOutlet @rendermode="InteractiveServer" />
            </head>
            <body>
                <Routes @rendermode="InteractiveServer" />
                <script src="_framework/blazor.web.js"></script>
            </body>
            </html>
            """);
        Write(Path.Combine(web, "Components", "Routes.razor"), """
            <Router AppAssembly="typeof(Routes).Assembly">
                <Found Context="routeData"><RouteView RouteData="routeData" /></Found>
                <NotFound><p>Not found.</p></NotFound>
            </Router>
            """);
        Write(Path.Combine(web, "Components", "Pages", "Home.razor"), """
            @page "/"
            @using Zui.Blazor
            <PageTitle>Home</PageTitle>
            <ZuiView State="_state" Compose="Compose" />
            @code {
                private readonly HomeState _state = new();
                private void Compose(Ui ui) => HomeView.Compose(ui, _state);
            }
            """);
        Write(Path.Combine(web, "Components", "Pages", "HomeView.cs"), $$"""
            using Zui.Blazor;
            using Zui.Components;
            using Zui.Reactivity;

            namespace {{name}}.Web.Components.Pages;

            [ReactiveState]
            public sealed partial class HomeState : ReactiveObject
            {
                [ReactiveProperty] private int _count;
            }

            public static class HomeView
            {
                public static void Compose(Ui ui, HomeState state) =>
                    ui.ZThemeProvider(ZTheme.Dark, page => page.ZCard(card =>
                    {
                        card.Header(header => header.ZHeading("{{name}}", 1));
                        card.Body(body => body.REACTIVE("count", region => region.ZText($"Count: {state.Count}")));
                        card.Footer(footer => footer.ZButton("Increment", button =>
                            button.Click = () => { state.Count++; return ValueTask.CompletedTask; }));
                    }));
            }
            """);
    }

    public static void CreatePlugin(string name, string destination, string? frameworkRoot)
    {
        name = ValidateTypeName(name);
        string root = PrepareEmptyDestination(destination);
        Write(Path.Combine(root, $"{name}.csproj"), Project(
            "Microsoft.NET.Sdk",
            frameworkRoot,
            [
                "packages/kernel/ZFramework.Abstractions/ZFramework.Abstractions.csproj",
                "packages/web/ZFramework.Web/ZFramework.Web.csproj",
                "packages/zui/Zui.Components/Zui.Components.csproj"
            ],
            includeGenerator: false,
            pluginGrade: "LivePlugin",
            includePluginGenerator: true));
        string id = ToKebab(name);
        Write(Path.Combine(root, $"{name}Plugin.cs"), $$"""
            using ZFramework.Abstractions;
            using ZFramework.Web;

            [assembly: PluginDefinition(
                "z.plugin.{{id}}",
                "0.1.0",
                "[0.1.0,0.2.0)",
                typeof({{name}}.{{name}}Plugin),
                PluginGrade.LivePlugin)]

            namespace {{name}};

            public sealed class {{name}}Plugin : IPlugin
            {
                public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
                {
                    context.AddPage(
                        new PluginPageDescriptor(
                            new PluginRouteId("{{id}}.home"),
                            new PluginRoutePattern("/{{id}}"),
                            "{{name}}"),
                        static () => new {{name}}Page());
                    return ValueTask.CompletedTask;
                }
            }
            """);
        Write(Path.Combine(root, $"{name}Page.cs"), $$"""
            using ZFramework.Web;
            using Zui.Blazor;
            using Zui.Components;

            namespace {{name}};

            public sealed class {{name}}Page : PluginPage
            {
                public override void Compose(Ui ui) => ui.ZCard(card =>
                    card.Body(body => body.ZHeading("{{name}} plugin", 1)));
            }
            """);
    }

    public static void CreateView(string name, string path)
    {
        name = ValidateTypeName(name);
        EnsureNewFile(path);
        Write(path, $$"""
            using Zui.Blazor;

            public static class {{name}}
            {
                public static void Compose(Ui ui) => ui.DIV(root => root.TEXT("{{name}}"));
            }
            """);
    }

    public static void CreateComponent(string name, string path)
    {
        name = ValidateTypeName(name);
        if (!name.StartsWith('Z')) throw new ArgumentException("Shared component names must start with Z.", nameof(name));
        EnsureNewFile(path);
        Write(path, $$"""
            using Zui.Blazor;

            public static class {{name}}Component
            {
                public static void {{name}}(this Ui ui, Action<Ui> content) =>
                    ui.DIV(root => content(root));
            }
            """);
    }

    private static string Project(
        string sdk,
        string? frameworkRoot,
        IReadOnlyList<string> projectPaths,
        bool includeGenerator,
        string? pluginGrade = null,
        bool includePluginGenerator = false)
    {
        string references;
        if (frameworkRoot is null)
        {
            references = string.Join(Environment.NewLine, projectPaths.Select(path =>
            {
                string package = Path.GetFileNameWithoutExtension(path);
                return $"    <PackageReference Include=\"{package}\" Version=\"0.1.0\" />";
            }));
            references += Environment.NewLine +
                "    <PackageReference Include=\"ZFramework.Analyzers\" Version=\"0.1.0\" PrivateAssets=\"all\" />";
            if (includeGenerator)
            {
                references += Environment.NewLine +
                    "    <PackageReference Include=\"Zui.Generators\" Version=\"0.1.0\" PrivateAssets=\"all\" />";
            }
            if (includePluginGenerator)
            {
                references += Environment.NewLine +
                    "    <PackageReference Include=\"ZFramework.Generators\" Version=\"0.1.0\" PrivateAssets=\"all\" />";
            }
        }
        else
        {
            string root = Path.GetFullPath(frameworkRoot);
            references = string.Join(Environment.NewLine, projectPaths.Select(path =>
                $"    <ProjectReference Include=\"{SecurityElement.Escape(Path.Combine(root, path))}\" />"));
            if (includeGenerator)
            {
                references += Environment.NewLine +
                    $"    <ProjectReference Include=\"{SecurityElement.Escape(Path.Combine(root, "packages/tooling/Zui.Generators/Zui.Generators.csproj"))}\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />";
            }
            if (includePluginGenerator)
            {
                references += Environment.NewLine +
                    $"    <ProjectReference Include=\"{SecurityElement.Escape(Path.Combine(root, "packages/tooling/ZFramework.Generators/ZFramework.Generators.csproj"))}\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />";
            }
            references += Environment.NewLine +
                $"    <ProjectReference Include=\"{SecurityElement.Escape(Path.Combine(root, "packages/tooling/ZFramework.Analyzers/ZFramework.Analyzers.csproj"))}\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" PrivateAssets=\"all\" />";
        }

        string gradeProperty = pluginGrade is null
            ? string.Empty
            : $"    <BlazorHyperPluginGrade>{SecurityElement.Escape(pluginGrade)}</BlazorHyperPluginGrade>{Environment.NewLine}" +
              $"    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>{Environment.NewLine}";
        string visibleProperty = pluginGrade is null
            ? string.Empty
            : $$"""
              <ItemGroup>
                <CompilerVisibleProperty Include="BlazorHyperPluginGrade" />
              </ItemGroup>
            """;

        return $$"""
            <Project Sdk="{{sdk}}">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <LangVersion>preview</LangVersion>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
            {{gradeProperty}}  </PropertyGroup>
              <ItemGroup>
            {{references}}
              </ItemGroup>
            {{visibleProperty}}
            </Project>
            """;
    }

    private static string PrepareEmptyDestination(string destination)
    {
        string path = Path.GetFullPath(destination);
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
        {
            throw new IOException($"Destination is not empty: {path}");
        }

        Directory.CreateDirectory(path);
        return path;
    }

    private static void EnsureNewFile(string path)
    {
        string full = Path.GetFullPath(path);
        if (File.Exists(full)) throw new IOException($"File already exists: {full}");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, content.Replace("\r\n", "\n"), new System.Text.UTF8Encoding(false));
    }

    private static string ToKebab(string value) => Regex.Replace(value, "(?<!^)([A-Z])", "-$1").ToLowerInvariant();

    [GeneratedRegex("^[A-Z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex TypeNamePattern();
}
