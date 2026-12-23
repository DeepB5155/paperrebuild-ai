using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Common;
using PaperRebuild.Domain.Exceptions;

namespace PaperRebuild.Api.Middleware;

public sealed record ApiErrorEnvelope(
    string ErrorCode,
    string Message,
    int StatusCode,
    string CorrelationId,
    DateTimeOffset TimestampUtc,
    IReadOnlyDictionary<string, string[]>? Errors = null);

public sealed class GlobalExceptionMiddleware(
    RequestDelegate next,
    ILogger<GlobalExceptionMiddleware> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task InvokeAsync(HttpContext context, ICorrelationIdAccessor correlationIdAccessor)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation("Request aborted by client. CorrelationId={CorrelationId}",
                correlationIdAccessor.CorrelationId);
            context.Response.StatusCode = 499;
        }
        catch (DomainValidationException ex)
        {
            logger.LogWarning("Validation failed on {Method} {Path}. CorrelationId={CorrelationId}",
                context.Request.Method, context.Request.Path, correlationIdAccessor.CorrelationId);
            await WriteErrorAsync(context, ex.StatusCode, ex.ErrorCode, ex.Message, correlationIdAccessor.CorrelationId, ex.Errors);
        }
        catch (DomainException ex)
        {
            logger.LogWarning("Domain exception {ErrorCode} on {Method} {Path}. CorrelationId={CorrelationId}",
                ex.ErrorCode, context.Request.Method, context.Request.Path, correlationIdAccessor.CorrelationId);
            await WriteErrorAsync(context, ex.StatusCode, ex.ErrorCode, ex.Message, correlationIdAccessor.CorrelationId);
        }
        catch (BadHttpRequestException ex)
        {
            logger.LogWarning("Bad HTTP request on {Method} {Path}: {Message}. CorrelationId={CorrelationId}",
                context.Request.Method, context.Request.Path, ex.Message, correlationIdAccessor.CorrelationId);
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, ErrorCodes.BadRequest, "Malformed request payload.", correlationIdAccessor.CorrelationId);
        }
        catch (JsonException)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, ErrorCodes.BadRequest, "Invalid JSON request body.", correlationIdAccessor.CorrelationId);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pgEx)
        {
            var (statusCode, errorCode, message) = pgEx.SqlState switch
            {
                PostgresErrorCodes.UniqueViolation => (StatusCodes.Status409Conflict, ErrorCodes.Conflict, "A record with the same unique key already exists."),
                PostgresErrorCodes.ForeignKeyViolation => (StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, "Referenced resource does not exist or cannot be removed while referenced."),
                PostgresErrorCodes.CheckViolation => (StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, "Request violates a database integrity constraint."),
                _ => (StatusCodes.Status500InternalServerError, ErrorCodes.InternalError, "A database error occurred.")
            };

            logger.LogWarning("PostgreSQL error {SqlState} on {Method} {Path}. CorrelationId={CorrelationId}",
                pgEx.SqlState, context.Request.Method, context.Request.Path, correlationIdAccessor.CorrelationId);

            await WriteErrorAsync(context, statusCode, errorCode, message, correlationIdAccessor.CorrelationId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception while processing {Method} {Path}. CorrelationId={CorrelationId}",
                context.Request.Method,
                context.Request.Path,
                correlationIdAccessor.CorrelationId);

            await WriteErrorAsync(
                context,
                (int)HttpStatusCode.InternalServerError,
                ErrorCodes.InternalError,
                "An unexpected server error occurred.",
                correlationIdAccessor.CorrelationId);
        }
    }

    private static async Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string errorCode,
        string message,
        string correlationId,
        IReadOnlyDictionary<string, string[]>? errors = null)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var envelope = new ApiErrorEnvelope(
            ErrorCode: errorCode,
            Message: message,
            StatusCode: statusCode,
            CorrelationId: correlationId,
            TimestampUtc: DateTimeOffset.UtcNow,
            Errors: errors);

        await context.Response.WriteAsync(JsonSerializer.Serialize(envelope, JsonOptions));
    }
}
