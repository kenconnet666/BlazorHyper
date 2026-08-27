using System.Text.Json.Serialization;
using ZFramework.Sample.Contracts;
using ZFramework.Web;
using Zui.Blazor;
using Zui.Components;
using Zui.Reactivity;

namespace ZFramework.Sample.Crm;

[ReactiveState]
public sealed partial class CustomerPageState : ReactiveObject
{
    [ReactiveProperty] private IReadOnlyList<CustomerDto> _customers = [];
    [ReactiveProperty] private string _name = string.Empty;
    [ReactiveProperty] private string _email = string.Empty;
    [ReactiveProperty] private string? _error;
    [ReactiveProperty] private bool _submitting;
}

public sealed class CustomerPage(
    ICustomerApplication application,
    PageAction<CreateCustomerCommand, CustomerDto> create) : PluginPage
{
    private readonly CustomerPageState _state = new();
    private PageContext? _context;
    public override ReactiveObject State => _state;

    public override async ValueTask SetupAsync(PageContext context)
    {
        _context = context;
        PageLoader<IReadOnlyList<CustomerDto>> loader = PageLoader<IReadOnlyList<CustomerDto>>.Create(
            async load => PageLoadResult<IReadOnlyList<CustomerDto>>.Loaded(
                await application.ListAsync(load.CancellationToken)));
        PageLoadResult<IReadOnlyList<CustomerDto>> result = await loader.LoadAsync(
            new PageLoadContext(
                context,
                new Dictionary<string, IReadOnlyList<string>>(),
                new Dictionary<string, string>(),
                context.CancellationToken));
        _state.Customers = result.Data ?? [];
    }

    public override void Compose(Ui ui) => ui.ZThemeProvider(ZTheme.Dark, themed =>
        themed.ZCard(card =>
        {
            card.Header(header => header.ZHeading("Customers", 1));
            card.Body(body =>
            {
                body.ZForm(
                    form =>
                    {
                        form.ZTextField("customer-name", field =>
                        {
                            field.Label = "Name";
                            field.Get = () => _state.Name;
                            field.Set = value => _state.Name = value ?? string.Empty;
                            field.Required = true;
                        });
                        form.ZTextField("customer-email", field =>
                        {
                            field.Label = "Email";
                            field.Get = () => _state.Email;
                            field.Set = value => _state.Email = value ?? string.Empty;
                            field.Required = true;
                        });
                        form.ZButton(_state.Submitting ? "Saving…" : "Create customer", button =>
                        {
                            button.Disabled = _state.Submitting;
                            button.Click = SubmitAsync;
                        });
                    },
                    form => form.Submit = SubmitAsync);
                if (_state.Error is not null) body.ZToast(_state.Error, ZTextTone.Danger);
                body.ZTable(
                    _state.Customers,
                    [
                        new ZTableColumn<CustomerDto>("name", "Name", static customer => customer.Name),
                        new ZTableColumn<CustomerDto>("email", "Email", static customer => customer.Email)
                    ],
                    static customer => customer.Id);
            });
        }));

    private async ValueTask SubmitAsync()
    {
        if (_context is null || _state.Submitting) return;
        _state.Submitting = true;
        _state.Error = null;
        try
        {
            PageActionResult<CustomerDto> result = await create.ExecuteAsync(
                new CreateCustomerCommand(_state.Name, _state.Email),
                new PageActionContext(
                    _context,
                    Guid.NewGuid().ToString("n"),
                    Guid.NewGuid().ToString("n"),
                    CancellationToken.None));
            if (result.Status == PageActionStatus.Succeeded && result.Value is not null)
            {
                _state.Customers = [.. _state.Customers, result.Value];
                _state.Name = string.Empty;
                _state.Email = string.Empty;
            }
            else
            {
                _state.Error = result.ValidationErrors.FirstOrDefault()?.Message ??
                               result.Message ?? "Customer could not be created.";
            }
        }
        finally
        {
            _state.Submitting = false;
        }
    }
}

[JsonSerializable(typeof(CreateCustomerCommand))]
[JsonSerializable(typeof(PageActionResult<CustomerDto>))]
internal sealed partial class CrmJsonContext : JsonSerializerContext;
