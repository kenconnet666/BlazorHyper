using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using ZFramework.Web;
using Zui.Blazor;
using Zui.Reactivity;

namespace BlazorHyper.Web.Components.Pages;

public sealed class StatusPageState : ReactiveObject
{
    public string? RequestId { get; init; }
}

[ZRoute("/not-found", Title = "页面不存在")]
public sealed class NotFoundPage : IZRoutePage<StatusPageState>
{
    public StatusPageState CreateState(ZRoutePageContext context) => new();

    public void Compose(Ui ui, StatusPageState state) =>
        StatusView.Compose(ui, "页面不存在", "没有找到请求的页面。");
}

[ZRoute("/error", Title = "服务异常")]
public sealed class ErrorPage(IHttpContextAccessor httpContextAccessor)
    : IZRoutePage<StatusPageState>
{
    public StatusPageState CreateState(ZRoutePageContext context) => new()
    {
        RequestId = Activity.Current?.Id ?? httpContextAccessor.HttpContext?.TraceIdentifier
    };

    public void Compose(Ui ui, StatusPageState state) => StatusView.Compose(
        ui,
        "服务异常",
        "处理请求时发生错误。详细信息已记录，可通过开发控制面继续诊断。",
        state.RequestId);
}
