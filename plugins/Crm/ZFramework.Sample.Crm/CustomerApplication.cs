using System.Collections.Concurrent;
using System.Security.Claims;
using Npgsql;
using StackExchange.Redis;
using ZFramework.Cluster;
using ZFramework.Sample.Contracts;

namespace ZFramework.Sample.Crm;

internal interface ICustomerStore : IAsyncDisposable
{
    ValueTask<IReadOnlyList<CustomerDto>> ListAsync(CancellationToken cancellationToken);
    ValueTask<CustomerDto?> GetAsync(Guid id, CancellationToken cancellationToken);
    ValueTask<CustomerDto> CreateAsync(
        CreateCustomerCommand command,
        string? idempotencyKey,
        CancellationToken cancellationToken);
}

internal sealed class CustomerApplication(
    IIdentityContext identity,
    ICustomerStore store,
    IClusterMapBackend<Guid, CustomerDto> backend,
    IConnectionMultiplexer? redisConnection) : ICustomerApplication, IAsyncDisposable
{
    private readonly ClusterLocalMap<Guid, CustomerDto> _cache = new(backend);

    public ValueTask<IReadOnlyList<CustomerDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        Demand("crm.read");
        return store.ListAsync(cancellationToken);
    }

    public async ValueTask<CustomerDto?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Demand("crm.read");
        ClusterValue<CustomerDto> cached = await _cache.GetAsync(id, cancellationToken);
        if (cached.Found) return cached.Value;
        CustomerDto? customer = await store.GetAsync(id, cancellationToken);
        if (customer is not null) await _cache.SetAsync(id, customer, cancellationToken);
        return customer;
    }

    public async ValueTask<CustomerDto> CreateAsync(
        CreateCustomerCommand command,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        Demand("crm.write");
        CustomerDto customer = await store.CreateAsync(command, idempotencyKey, cancellationToken);
        await _cache.SetAsync(customer.Id, customer, cancellationToken);
        return customer;
    }

    private void Demand(string permission)
    {
        ClaimsPrincipal user = identity.User;
        if (user.IsInRole("admin") || user.Claims.Any(claim =>
                claim.Type == "permission" && string.Equals(claim.Value, permission, StringComparison.Ordinal)))
        {
            return;
        }
        throw new UnauthorizedAccessException($"Permission '{permission}' is required.");
    }

    public async ValueTask DisposeAsync()
    {
        await _cache.DisposeAsync();
        await backend.DisposeAsync();
        if (redisConnection is not null) await redisConnection.DisposeAsync();
        await store.DisposeAsync();
    }
}

internal sealed class InMemoryCustomerStore : ICustomerStore
{
    private readonly ConcurrentDictionary<Guid, CustomerDto> _customers = new();
    private readonly ConcurrentDictionary<string, Guid> _idempotency = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public ValueTask<IReadOnlyList<CustomerDto>> ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<CustomerDto>>(
            _customers.Values.OrderBy(static customer => customer.Name, StringComparer.Ordinal).ToArray());
    }

    public ValueTask<CustomerDto?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_customers.GetValueOrDefault(id));
    }

    public ValueTask<CustomerDto> CreateAsync(
        CreateCustomerCommand command,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(idempotencyKey) &&
                _idempotency.TryGetValue(idempotencyKey, out Guid existing))
            {
                return ValueTask.FromResult(_customers[existing]);
            }
            var customer = new CustomerDto(Guid.NewGuid(), command.Name.Trim(), command.Email.Trim(), 1);
            _customers[customer.Id] = customer;
            if (!string.IsNullOrWhiteSpace(idempotencyKey)) _idempotency[idempotencyKey] = customer.Id;
            return ValueTask.FromResult(customer);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class PostgresCustomerStore(NpgsqlDataSource dataSource) : ICustomerStore
{
    public async ValueTask<IReadOnlyList<CustomerDto>> ListAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = dataSource.CreateCommand(
            "SELECT id, name, email, version FROM sample_crm_customers ORDER BY name, id;");
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        var customers = new List<CustomerDto>();
        while (await reader.ReadAsync(cancellationToken)) customers.Add(Read(reader));
        return customers;
    }

    public async ValueTask<CustomerDto?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = dataSource.CreateCommand(
            "SELECT id, name, email, version FROM sample_crm_customers WHERE id = @id;");
        command.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<CustomerDto> CreateAsync(
        CreateCustomerCommand command,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand insert = dataSource.CreateCommand(
            """
            INSERT INTO sample_crm_customers (id, name, email, version, idempotency_key)
            VALUES (@id, @name, @email, 1, @idempotency)
            ON CONFLICT (idempotency_key) DO UPDATE
                SET idempotency_key = EXCLUDED.idempotency_key
            RETURNING id, name, email, version;
            """);
        insert.Parameters.AddWithValue("id", Guid.NewGuid());
        insert.Parameters.AddWithValue("name", command.Name.Trim());
        insert.Parameters.AddWithValue("email", command.Email.Trim());
        insert.Parameters.AddWithValue("idempotency", (object?)idempotencyKey ?? DBNull.Value);
        await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("Customer insert returned no row.");
        return Read(reader);
    }

    private static CustomerDto Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetInt64(3));

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
