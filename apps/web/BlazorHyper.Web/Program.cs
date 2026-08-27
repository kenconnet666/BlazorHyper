using Microsoft.AspNetCore.Components.Authorization;
using BlazorHyper.Web.Components;
using BlazorHyper.Web.Hosting;
using ZFramework.Abstractions;
using ZFramework.DevReflection;
using ZFramework.DevTools;
using ZFramework.Mcp;
using ZFramework.Observability;
using ZFramework.Plugins;
using ZFramework.Web;
using ZFramework.Web.DevServer;
using ZFramework.Sample.Approval;
using ZFramework.Sample.Auth;
using ZFramework.Sample.Crm;
using Zui.Blazor;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();

builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddZuiRuntime();
builder.Services.AddBlazorHyperWebSecurity();
builder.Services.AddZFrameworkWeb(
    new SemanticVersion("0.1.0"),
    plugins =>
    {
        if (builder.Environment.IsDevelopment())
        {
            plugins
                .AddInProcess<AuthPlugin>("auth")
                .AddInProcess<CrmPlugin>("crm")
                .AddInProcess<ApprovalPlugin>("approval");
            return;
        }

        string storeRoot = builder.Configuration["BlazorHyper:PluginStore"] ??
                           Path.Combine(builder.Environment.ContentRootPath, "plugin-store");
        plugins.ApplyOptions = PluginApplyOptions.ProductionDefault;
        plugins.UseStore(storeRoot, production: true, restoreLastKnownGood: true);
    });
builder.Services.AddZFrameworkObservability();
if (builder.Environment.IsDevelopment())
{
    string repositoryRoot = Path.GetFullPath(
        Path.Combine(builder.Environment.ContentRootPath, "..", "..", ".."));
    builder.Services.AddZFrameworkDevelopment(development =>
    {
        development.StagingRoot = Path.Combine(repositoryRoot, "artifacts", "dev-stages");
        development
            .AddProject<AuthPlugin>(
                "auth",
                Path.Combine(repositoryRoot, "plugins", "Auth", "ZFramework.Sample.Auth", "ZFramework.Sample.Auth.csproj"))
            .AddProject<CrmPlugin>(
                "crm",
                Path.Combine(repositoryRoot, "plugins", "Crm", "ZFramework.Sample.Crm", "ZFramework.Sample.Crm.csproj"))
            .AddProject<ApprovalPlugin>(
                "approval",
                Path.Combine(repositoryRoot, "plugins", "Approval", "ZFramework.Sample.Approval", "ZFramework.Sample.Approval.csproj"));
    });
}
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuthenticationStateProvider, SamplePluginAuthenticationStateProvider>();
builder.Services.AddBlazorHyperRuntimeDiagnostics();

DevReflectionMode reflectionMode = ReadReflectionMode(builder.Configuration);
if (!builder.Environment.IsDevelopment() && reflectionMode != DevReflectionMode.Off)
{
    new DevReflectionOptions(
        reflectionMode,
        DevReflectionApprovalPolicy.Deny,
        IsDevelopment: false,
        IsLoopbackOrStdio: true,
        TimeSpan.FromMinutes(10),
        TimeSpan.FromSeconds(30),
        1024 * 1024).Validate();
}

if (builder.Environment.IsDevelopment())
{
    var reflection = new DevReflectionOptions(
        reflectionMode,
        DevReflectionApprovalPolicy.TrustedLocal,
        IsDevelopment: true,
        IsLoopbackOrStdio: true,
        TimeSpan.FromMinutes(10),
        TimeSpan.FromSeconds(30),
        1024 * 1024);
    builder.Services.AddBlazorHyperMcpHttp(
        builder.Environment,
        McpControlPlaneOptions.DevelopmentTrustedLocal,
        reflection);
}

var app = builder.Build();
app.UseBlazorHyperSecurityHeaders(app.Environment);
if (app.Environment.IsDevelopment())
{
    app.UseBlazorHyperMcpLoopbackPolicy();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.MapStaticAssets();
app.MapPluginApiGateway();
app.MapPluginAssets();
app.MapPluginHostHealth().ExcludeFromDescription();

if (app.Environment.IsDevelopment())
{
    app.MapBlazorHyperMcp();
}

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode(options =>
        options.ContentSecurityFrameAncestorsPolicy = "'none'");

app.Run();

static DevReflectionMode ReadReflectionMode(IConfiguration configuration)
{
    string? value = configuration["BlazorHyper:DevReflection:Mode"];
    if (string.IsNullOrWhiteSpace(value)) return DevReflectionMode.Off;
    if (Enum.TryParse(value, ignoreCase: true, out DevReflectionMode mode) &&
        Enum.IsDefined(mode))
    {
        return mode;
    }

    throw new InvalidOperationException(
        $"Unknown BlazorHyper Dev Reflection mode '{value}'.");
}
