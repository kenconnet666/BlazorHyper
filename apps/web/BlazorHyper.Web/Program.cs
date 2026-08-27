using Microsoft.AspNetCore.Components.Authorization;
using BlazorHyper.Web.Components;
using BlazorHyper.Web.Hosting;
using ZFramework.Abstractions;
using ZFramework.DevReflection;
using ZFramework.Mcp;
using ZFramework.Observability;
using ZFramework.Web;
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
builder.Services.AddZFrameworkWeb(
    new SemanticVersion("0.1.0"),
    plugins => plugins
        .AddInProcess<AuthPlugin>("auth")
        .AddInProcess<CrmPlugin>("crm")
        .AddInProcess<ApprovalPlugin>("approval"));
builder.Services.AddZFrameworkObservability();
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuthenticationStateProvider, SamplePluginAuthenticationStateProvider>();

if (builder.Environment.IsDevelopment())
{
    DevReflectionMode reflectionMode = Enum.TryParse(
        builder.Configuration["BlazorHyper:DevReflection:Mode"],
        ignoreCase: true,
        out DevReflectionMode configuredMode)
        ? configuredMode
        : DevReflectionMode.Off;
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
    .AddInteractiveServerRenderMode();

app.Run();
