using BlazorHyper.Client.Pages;
using BlazorHyper.Components;
using ZFramework.Abstractions;
using ZFramework.Web;
using Zui.Blazor;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddZuiRuntime();
builder.Services.AddZFrameworkWeb(new SemanticVersion("0.1.0"));

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.MapStaticAssets();
app.MapGet(
        "/favicon.ico",
        () => Results.File(
            Path.Combine(app.Environment.WebRootPath, "favicon.png"),
            "image/png"))
    .ExcludeFromDescription();
app.MapPluginApiGateway();
app.MapPluginAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(BlazorHyper.Client._Imports).Assembly);

app.Run();
