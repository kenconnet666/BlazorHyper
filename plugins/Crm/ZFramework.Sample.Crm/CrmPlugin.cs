using System.Text.Json.Serialization.Metadata;
using Npgsql;
using StackExchange.Redis;
using ZFramework.Abstractions;
using ZFramework.Cluster;
using ZFramework.Postgres;
using ZFramework.Redis;
using ZFramework.Sample.Contracts;
using ZFramework.Web;

[assembly: PluginDefinition(
    "z.sample.crm",
    "0.1.0",
    "[0.1.0,0.2.0)",
    typeof(ZFramework.Sample.Crm.CrmPlugin),
    PluginGrade.LivePlugin)]
[assembly: PluginDependency("z.sample.auth", "[0.1.0,0.2.0)")]
[assembly: PluginProvidesCapability("sample.customers", typeof(ICustomerApplication))]
[assembly: PluginRequiresCapability("sample.identity")]

namespace ZFramework.Sample.Crm;

public sealed class CrmPlugin : IPlugin
{
    public async ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        IIdentityContext identity = context.Require(SampleCapabilities.Identity);
        ICustomerStore store = CreateStore(context);
        IConnectionMultiplexer? redisConnection = null;
        IClusterMapBackend<Guid, CustomerDto> backend;
        string? redis = context.Entry.Configuration["redis"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(redis))
        {
            backend = new InMemoryClusterMapBackend<Guid, CustomerDto>();
        }
        else
        {
            redisConnection = await ConnectionMultiplexer.ConnectAsync(redis);
            backend = new RedisClusterMapBackend<Guid, CustomerDto>(
                redisConnection,
                "sample-crm-customers");
        }

        var application = new CustomerApplication(identity, store, backend, redisConnection);
        EffectRegistration lifetime;
        try
        {
            lifetime = context.Effects.Add("crm.application", _ => application.DisposeAsync());
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
        try
        {
            context.Provide(SampleCapabilities.Customers, application);
            RegisterShell(context);
            RegisterPageAndAction(context, application);
        }
        catch
        {
            await lifetime.DisposeAsync();
            throw;
        }
    }

    private static ICustomerStore CreateStore(IPluginContext context)
    {
        string provider = context.Entry.Configuration["provider"]?.GetValue<string>() ?? "memory";
        if (string.Equals(provider, "memory", StringComparison.OrdinalIgnoreCase))
        {
            return new InMemoryCustomerStore();
        }
        if (!string.Equals(provider, "postgres", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unsupported CRM provider '{provider}'.");
        }
        string connectionString = context.Entry.Configuration["connectionString"]?.GetValue<string>() ??
                                  throw new InvalidOperationException(
                                      "CRM PostgreSQL mode requires configuration.connectionString.");
        context.AddPostgresMigrationPlan(CrmMigrations.Plan);
        return new PostgresCustomerStore(NpgsqlDataSource.Create(connectionString));
    }

    private static void RegisterShell(IPluginContext context)
    {
        context.AddPermission(new PermissionDescriptor(CrmPermissions.Read, "Read customers"));
        context.AddPermission(new PermissionDescriptor(CrmPermissions.Write, "Create customers"));
        context.AddNavigation(new PluginNavigationItem(
            new ContributionId("crm.customers"),
            "Customers",
            "/crm/customers",
            100,
            new HashSet<PermissionId> { CrmPermissions.Read }));
    }

    private static void RegisterPageAndAction(IPluginContext context, ICustomerApplication application)
    {
        PageAction<CreateCustomerCommand, CustomerDto> create = CreateAction(application);
        context.AddPage(
            new PluginPageDescriptor(
                new PluginRouteId("crm.customers"),
                new PluginRoutePattern("/crm/customers"),
                "Customers")
            {
                RequiredPermissions = new HashSet<PermissionId> { CrmPermissions.Read }
            },
            () => new CustomerPage(application, create));
        JsonTypeInfo<PageActionResult<CustomerDto>> resultTypeInfo =
            CrmJsonContext.Default.GetTypeInfo(typeof(PageActionResult<CustomerDto>))
                as JsonTypeInfo<PageActionResult<CustomerDto>> ??
            throw new InvalidOperationException("CRM action JSON metadata was not generated.");
        context.AddJsonAction(
            new ContributionId("crm.customers.create"),
            new PluginRoutePattern("/customers"),
            create,
            CrmJsonContext.Default.CreateCustomerCommand,
            resultTypeInfo,
            new HashSet<PermissionId> { CrmPermissions.Write });
    }

    private static PageAction<CreateCustomerCommand, CustomerDto> CreateAction(
        ICustomerApplication application) => PageAction<CreateCustomerCommand, CustomerDto>.Create(
        async (command, actionContext) =>
        {
            var errors = new List<PageValidationError>();
            if (string.IsNullOrWhiteSpace(command.Name))
            {
                errors.Add(new PageValidationError("name", "required", "Name is required."));
            }
            if (string.IsNullOrWhiteSpace(command.Email) || !command.Email.Contains('@', StringComparison.Ordinal))
            {
                errors.Add(new PageValidationError("email", "invalid", "A valid email is required."));
            }
            if (errors.Count != 0) return PageActionResult<CustomerDto>.ValidationFailed(errors);
            try
            {
                CustomerDto created = await application.CreateAsync(
                    command,
                    actionContext.IdempotencyKey,
                    actionContext.CancellationToken);
                return PageActionResult<CustomerDto>.Succeeded(created);
            }
            catch (UnauthorizedAccessException)
            {
                return PageActionResult<CustomerDto>.Failed("forbidden", "CRM write permission is required.");
            }
        });
}

public static class CrmPermissions
{
    public static PermissionId Read { get; } = new("crm.read");
    public static PermissionId Write { get; } = new("crm.write");
}

public static class CrmMigrations
{
    public static PostgresMigrationPlan Plan { get; } = new(
        new PluginId("z.sample.crm"),
        [
            new PostgresMigration(
                new ContributionId("create.customers"),
                """
                CREATE TABLE IF NOT EXISTS sample_crm_customers (
                    id uuid PRIMARY KEY,
                    name text NOT NULL,
                    email text NOT NULL,
                    version bigint NOT NULL,
                    idempotency_key text UNIQUE,
                    created_at timestamptz NOT NULL DEFAULT now()
                );
                """)
        ]);
}
