using ZFramework.Abstractions;
using ZFramework.Sample.Contracts;
using ZFramework.Web;
using Zui.Blazor;
using Zui.Components;

[assembly: PluginDefinition(
    "z.sample.approval",
    "0.1.0",
    "[0.1.0,0.2.0)",
    typeof(ZFramework.Sample.Approval.ApprovalPlugin),
    PluginGrade.LivePlugin)]
[assembly: PluginDependency(
    "z.sample.crm",
    "[0.1.0,0.2.0)",
    PluginDependencyKind.Optional)]
[assembly: PluginRequiresCapability(
    "sample.customers",
    CapabilityRequirementKind.Optional,
    OptionalCapabilityChangePolicy.ReloadConsumer)]

namespace ZFramework.Sample.Approval;

public sealed class ApprovalPlugin : IPlugin
{
    public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ICustomerApplication? customers = context.Get(SampleCapabilities.Customers);
        var permission = new PermissionId("approval.read");
        context.AddPermission(new PermissionDescriptor(permission, "Read approval queue"));
        context.AddNavigation(new PluginNavigationItem(
            new ContributionId("approval.queue"),
            "Approvals",
            "/approval",
            200,
            new HashSet<PermissionId> { permission }));
        context.AddPage(
            new PluginPageDescriptor(
                new PluginRouteId("approval.queue"),
                new PluginRoutePattern("/approval"),
                "Approvals")
            {
                RequiredPermissions = new HashSet<PermissionId> { permission }
            },
            () => new ApprovalPage(customers));
        return ValueTask.CompletedTask;
    }
}

internal sealed class ApprovalPage(ICustomerApplication? customers) : PluginPage
{
    private IReadOnlyList<CustomerDto> _items = [];

    public override async ValueTask SetupAsync(PageContext context)
    {
        if (customers is not null) _items = await customers.ListAsync(context.CancellationToken);
    }

    public override void Compose(Ui ui) => ui.ZCard(card =>
    {
        card.Header(header => header.ZHeading("Approval queue", 1));
        card.Body(body =>
        {
            if (customers is null)
            {
                body.ZToast("CRM capability is unavailable; the optional dependency remains unloaded.", ZTextTone.Muted);
                return;
            }
            body.ZText($"{_items.Count} customer records are available for approval workflows.");
        });
    });
}
