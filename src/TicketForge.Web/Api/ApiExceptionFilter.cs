namespace TicketForge.Web.Api;

/// <summary>
/// Turns unhandled exceptions in API endpoints into a generic RFC 9457 500 response (logged with the trace id),
/// so API clients always receive JSON and internal details never leak.
/// </summary>
internal sealed partial class ApiExceptionFilter(ILogger<ApiExceptionFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        try
        {
            return await next(context);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            if (ex is BadHttpRequestException badRequest)
            {
                return ApiResults.Problem(badRequest.StatusCode, "Invalid request", "The request could not be processed.", "request.invalid");
            }

            LogUnhandled(logger, ex, context.HttpContext.TraceIdentifier);
            return ApiResults.Problem(
                StatusCodes.Status500InternalServerError,
                "Server error",
                "An unexpected error occurred. Please try again.",
                "server_error");
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception in API request {TraceId}")]
    private static partial void LogUnhandled(ILogger logger, Exception exception, string traceId);
}
