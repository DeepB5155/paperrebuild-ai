using PaperRebuild.Domain.Common;

namespace PaperRebuild.Domain.Exceptions;

public abstract class DomainException(string errorCode, string message, int statusCode)
    : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
    public int StatusCode { get; } = statusCode;
}

public sealed class UnauthorizedException(string message = "Authentication is required or credentials are invalid.")
    : DomainException(ErrorCodes.Unauthorized, message, 401);

public sealed class ForbiddenException(string message = "You do not have permission to access this resource.")
    : DomainException(ErrorCodes.Forbidden, message, 403);

public sealed class NotFoundException(string entityName, object key)
    : DomainException(ErrorCodes.NotFound, $"{entityName} '{key}' was not found.", 404);

public sealed class ConflictException(string message)
    : DomainException(ErrorCodes.Conflict, message, 409);

public sealed class DomainValidationException : DomainException
{
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    public DomainValidationException(string message, IReadOnlyDictionary<string, string[]>? errors = null)
        : base(ErrorCodes.ValidationError, message, 400)
    {
        Errors = errors ?? new Dictionary<string, string[]>();
    }
}

public sealed class DependencyUnavailableException(string message)
    : DomainException(ErrorCodes.DependencyUnavailable, message, 503);
