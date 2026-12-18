using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using TicketForge.Domain.Common;

namespace TicketForge.Web.Api;

internal static class ApiResults
{
    /// <summary>Maps a business error to an RFC 9457 problem response with a stable machine-readable code.</summary>
    public static IResult Problem(Error error)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = error.Code };

        if (error.Type == ErrorType.Validation && error.FieldErrors is { Count: > 0 } fieldErrors)
        {
            return TypedResults.ValidationProblem(
                fieldErrors,
                detail: error.Message,
                title: "One or more validation errors occurred.",
                extensions: extensions);
        }

        var (status, title) = error.Type switch
        {
            ErrorType.Validation => (StatusCodes.Status400BadRequest, "Invalid request"),
            ErrorType.NotFound => (StatusCodes.Status404NotFound, "Not found"),
            ErrorType.Conflict => (StatusCodes.Status409Conflict, "Conflict"),
            ErrorType.Gone => (StatusCodes.Status410Gone, "Gone"),
            ErrorType.Forbidden => (StatusCodes.Status403Forbidden, "Forbidden"),
            ErrorType.Unprocessable => (StatusCodes.Status422UnprocessableEntity, "Unprocessable request"),
            _ => (StatusCodes.Status500InternalServerError, "Error"),
        };

        return TypedResults.Problem(detail: error.Message, statusCode: status, title: title, extensions: extensions);
    }

    public static IResult Problem(int status, string title, string detail, string code) =>
        TypedResults.Problem(
            detail: detail,
            statusCode: status,
            title: title,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>The authenticated user's id from a JWT ("sub") or cookie (NameIdentifier) principal.</summary>
    public static string GetRequiredUserId(this ClaimsPrincipal user) =>
        user.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new InvalidOperationException("The current principal has no user id.");
}
