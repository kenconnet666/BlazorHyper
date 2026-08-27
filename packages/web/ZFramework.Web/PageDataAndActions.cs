using System.Collections.ObjectModel;

namespace ZFramework.Web;

public enum PageLoadMode
{
    Blocking,
    Background
}

public sealed record PageLoadContext(
    PageContext Page,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Search,
    IReadOnlyDictionary<string, string> Headers,
    CancellationToken CancellationToken);

public enum PageLoadStatus
{
    Loaded,
    Redirect,
    Error
}

public sealed record PageLoadResult<TData>
{
    private PageLoadResult(
        PageLoadStatus status,
        TData? data,
        string? redirectLocation,
        int? errorStatus,
        string? errorCode,
        string? errorMessage,
        string? etag)
    {
        Status = status;
        Data = data;
        RedirectLocation = redirectLocation;
        ErrorStatus = errorStatus;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        ETag = etag;
    }

    public PageLoadStatus Status { get; }
    public TData? Data { get; }
    public string? RedirectLocation { get; }
    public int? ErrorStatus { get; }
    public string? ErrorCode { get; }
    public string? ErrorMessage { get; }
    public string? ETag { get; }

    public static PageLoadResult<TData> Loaded(TData data, string? etag = null) =>
        new(PageLoadStatus.Loaded, data, null, null, null, null, etag);

    public static PageLoadResult<TData> Redirect(string location)
    {
        ValidateLocalRedirect(location);
        return new(PageLoadStatus.Redirect, default, location, null, null, null, null);
    }

    public static PageLoadResult<TData> Error(int status, string code, string message)
    {
        if (status is < 400 or > 599) throw new ArgumentOutOfRangeException(nameof(status));
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(PageLoadStatus.Error, default, null, status, code, message, null);
    }

    private static void ValidateLocalRedirect(string location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(location);
        if (!location.StartsWith('/', StringComparison.Ordinal) ||
            location.StartsWith("//", StringComparison.Ordinal) ||
            location.Any(char.IsControl))
        {
            throw new ArgumentException("Page redirects must be local absolute paths.", nameof(location));
        }
    }
}

public sealed class PageLoader<TData>
{
    private readonly Func<PageLoadContext, ValueTask<PageLoadResult<TData>>> _load;

    private PageLoader(
        Func<PageLoadContext, ValueTask<PageLoadResult<TData>>> load,
        PageLoadMode mode,
        TimeSpan timeout)
    {
        _load = load;
        Mode = mode;
        Timeout = timeout > TimeSpan.Zero
            ? timeout
            : throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    public PageLoadMode Mode { get; }
    public TimeSpan Timeout { get; }

    public static PageLoader<TData> Create(
        Func<PageLoadContext, ValueTask<PageLoadResult<TData>>> load,
        PageLoadMode mode = PageLoadMode.Blocking,
        TimeSpan? timeout = null) =>
        new(load ?? throw new ArgumentNullException(nameof(load)), mode, timeout ?? TimeSpan.FromSeconds(30));

    public async ValueTask<PageLoadResult<TData>> LoadAsync(PageLoadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(Timeout);
        return await _load(context with { CancellationToken = timeout.Token }).ConfigureAwait(false);
    }
}

public sealed record PageActionContext(
    PageContext Page,
    string CorrelationId,
    string? IdempotencyKey,
    CancellationToken CancellationToken);

public sealed record PageValidationError(string Field, string Code, string Message);

public enum PageActionStatus
{
    Succeeded,
    ValidationFailed,
    Conflict,
    Redirect,
    Failed
}

public sealed record PageActionResult<TResult>
{
    private PageActionResult(
        PageActionStatus status,
        TResult? value,
        IReadOnlyList<PageValidationError> validationErrors,
        string? code,
        string? message,
        string? redirectLocation)
    {
        Status = status;
        Value = value;
        ValidationErrors = validationErrors;
        Code = code;
        Message = message;
        RedirectLocation = redirectLocation;
    }

    public PageActionStatus Status { get; }
    public TResult? Value { get; }
    public IReadOnlyList<PageValidationError> ValidationErrors { get; }
    public string? Code { get; }
    public string? Message { get; }
    public string? RedirectLocation { get; }

    public static PageActionResult<TResult> Succeeded(TResult value) =>
        new(PageActionStatus.Succeeded, value, [], null, null, null);

    public static PageActionResult<TResult> ValidationFailed(
        IEnumerable<PageValidationError> errors)
    {
        PageValidationError[] materialized = errors?.ToArray() ??
                                                   throw new ArgumentNullException(nameof(errors));
        if (materialized.Length == 0) throw new ArgumentException("At least one validation error is required.", nameof(errors));
        return new(PageActionStatus.ValidationFailed, default, Array.AsReadOnly(materialized), null, null, null);
    }

    public static PageActionResult<TResult> Conflict(string code, string message) =>
        Failure(PageActionStatus.Conflict, code, message);

    public static PageActionResult<TResult> Failed(string code, string message) =>
        Failure(PageActionStatus.Failed, code, message);

    public static PageActionResult<TResult> Redirect(string location)
    {
        if (string.IsNullOrWhiteSpace(location) || !location.StartsWith('/', StringComparison.Ordinal) ||
            location.StartsWith("//", StringComparison.Ordinal) || location.Any(char.IsControl))
        {
            throw new ArgumentException("Action redirects must be local absolute paths.", nameof(location));
        }
        return new(PageActionStatus.Redirect, default, [], null, null, location);
    }

    private static PageActionResult<TResult> Failure(PageActionStatus status, string code, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(status, default, [], code, message, null);
    }
}

public sealed class PageAction<TCommand, TResult>
{
    private readonly Func<TCommand, PageActionContext, ValueTask<PageActionResult<TResult>>> _execute;

    private PageAction(
        Func<TCommand, PageActionContext, ValueTask<PageActionResult<TResult>>> execute,
        TimeSpan timeout)
    {
        _execute = execute;
        Timeout = timeout > TimeSpan.Zero
            ? timeout
            : throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    public TimeSpan Timeout { get; }

    public static PageAction<TCommand, TResult> Create(
        Func<TCommand, PageActionContext, ValueTask<PageActionResult<TResult>>> execute,
        TimeSpan? timeout = null) =>
        new(execute ?? throw new ArgumentNullException(nameof(execute)), timeout ?? TimeSpan.FromSeconds(30));

    public async ValueTask<PageActionResult<TResult>> ExecuteAsync(
        TCommand command,
        PageActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(Timeout);
        return await _execute(command, context with { CancellationToken = timeout.Token }).ConfigureAwait(false);
    }
}
