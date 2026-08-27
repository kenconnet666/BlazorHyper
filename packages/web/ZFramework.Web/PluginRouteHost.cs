using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace ZFramework.Web;

[Route("/{*Path}")]
public sealed class PluginRouteHost : ComponentBase
{
    [Parameter]
    public string? Path { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        string path = string.IsNullOrWhiteSpace(Path)
            ? "/"
            : "/" + Path.TrimStart('/');
        builder.OpenComponent<PluginOutlet>(0);
        builder.AddAttribute(1, nameof(PluginOutlet.Path), path);
        builder.CloseComponent();
    }
}
