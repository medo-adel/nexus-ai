namespace Nexus.Application.Common.Models;

/// <summary>
/// Handler result (folder-structure §3 change 3: Result&lt;T&gt; / PagedResult&lt;T&gt;
/// live in Application/Common/Models). Failures carry the stable error code
/// from docs/api/01-rest-api-contracts.md §3.6; controllers map the code to
/// the HTTP status. No exception is thrown for an expected failure.
/// </summary>
public sealed class Result<T>
{
    public bool IsSuccess { get; }
    public T? Value { get; }
    public string? ErrorCode { get; }
    public string? ErrorMessage { get; }

    private Result(bool isSuccess, T? value, string? errorCode, string? errorMessage)
    {
        IsSuccess = isSuccess;
        Value = value;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    public static Result<T> Success(T value) => new(true, value, null, null);

    public static Result<T> Failure(string errorCode, string errorMessage) =>
        new(false, default, errorCode, errorMessage);

    public static Result<T> NotFound(string message = "The requested resource was not found.") =>
        Failure("not_found", message);

    public static Result<T> Forbidden(string message = "You do not have permission to perform this action.") =>
        Failure("forbidden", message);

    public static Result<T> Conflict(string message) => Failure("conflict", message);

    public static Result<T> Unauthorized(string message = "Authentication failed.") =>
        Failure("unauthorized", message);

    public static Result<T> ValidationFailed(string message) =>
        Failure("validation_failed", message);
}

/// <summary>Non-generic result (commands that return no value).</summary>
public sealed class Result
{
    public bool IsSuccess { get; }
    public string? ErrorCode { get; }
    public string? ErrorMessage { get; }

    private Result(bool isSuccess, string? errorCode, string? errorMessage)
    {
        IsSuccess = isSuccess;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    public static Result Success() => new(true, null, null);

    public static Result Failure(string errorCode, string errorMessage) =>
        new(false, errorCode, errorMessage);

    public static Result NotFound(string message = "The requested resource was not found.") =>
        Failure("not_found", message);

    public static Result Forbidden(string message = "You do not have permission to perform this action.") =>
        Failure("forbidden", message);

    public static Result Conflict(string message) => Failure("conflict", message);

    public static Result Unauthorized(string message = "Authentication failed.") =>
        Failure("unauthorized", message);
}
