using System.Security.Claims;
using ZFramework.Abstractions;

namespace ZFramework.Sample.Contracts;

public sealed record CustomerDto(Guid Id, string Name, string Email, long Version);
public sealed record CreateCustomerCommand(string Name, string Email);

public interface IIdentityContext
{
    ClaimsPrincipal User { get; }
}

public interface ICustomerApplication
{
    ValueTask<IReadOnlyList<CustomerDto>> ListAsync(CancellationToken cancellationToken = default);
    ValueTask<CustomerDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    ValueTask<CustomerDto> CreateAsync(
        CreateCustomerCommand command,
        string? idempotencyKey,
        CancellationToken cancellationToken = default);
}

public static class SampleCapabilities
{
    public static Capability<IIdentityContext> Identity { get; } =
        new(new CapabilityId("sample.identity"));

    public static Capability<ICustomerApplication> Customers { get; } =
        new(new CapabilityId("sample.customers"));
}
