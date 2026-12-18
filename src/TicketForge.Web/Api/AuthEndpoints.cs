using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using TicketForge.Infrastructure.Identity;

namespace TicketForge.Web.Api;

internal static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    private static readonly EmailAddressAttribute EmailValidator = new();

    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth");

        auth.MapPost("/register", RegisterAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy)
            .WithSummary("Create a customer account")
            .Produces<RegisterResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        auth.MapPost("/token", CreateTokenAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy)
            .WithSummary("Exchange email and password for a JWT access token")
            .Produces<TokenResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapGet("/me", GetMeAsync)
            .RequireAuthorization(ApiPolicies.User)
            .WithSummary("The authenticated user")
            .Produces<MeResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return api;
    }

    private static async Task<IResult> RegisterAsync(RegisterRequest request, UserManager<AppUser> users)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var email = request.Email?.Trim() ?? string.Empty;
        var displayName = request.DisplayName?.Trim() ?? string.Empty;

        if (email.Length == 0 || email.Length > 256 || !EmailValidator.IsValid(email))
        {
            errors["Email"] = ["A valid email address is required."];
        }

        if (displayName.Length is 0 or > AppUser.DisplayNameMaxLength)
        {
            errors["DisplayName"] = [$"Display name is required and must be at most {AppUser.DisplayNameMaxLength} characters."];
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            errors["Password"] = ["Password is required."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var user = new AppUser { UserName = email, Email = email, DisplayName = displayName };
        var result = await users.CreateAsync(user, request.Password!);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
            {
                return ApiResults.Problem(
                    StatusCodes.Status409Conflict,
                    "Conflict",
                    "An account with this email already exists.",
                    "auth.duplicate_email");
            }

            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["Password"] = result.Errors.Select(e => e.Description).ToArray(),
            });
        }

        return TypedResults.Created($"/api/v1/auth/me", new RegisterResponse(user.Id, email, displayName));
    }

    private static async Task<IResult> CreateTokenAsync(
        TokenRequest request,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        JwtTokenService tokens)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return InvalidCredentials();
        }

        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            return InvalidCredentials();
        }

        // Counts failures towards lockout, exactly like the browser sign-in form.
        var check = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (check.IsLockedOut)
        {
            return ApiResults.Problem(
                StatusCodes.Status429TooManyRequests,
                "Too many attempts",
                "This account is temporarily locked after repeated failed sign-ins. Try again later.",
                "auth.locked_out");
        }

        if (!check.Succeeded)
        {
            return InvalidCredentials();
        }

        var token = tokens.CreateToken(user, await users.GetRolesAsync(user));
        return TypedResults.Ok(new TokenResponse(token.Token, "Bearer", token.ExpiresAtUtc));
    }

    private static async Task<IResult> GetMeAsync(System.Security.Claims.ClaimsPrincipal principal, UserManager<AppUser> users)
    {
        var user = await users.FindByIdAsync(principal.GetRequiredUserId());
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var roles = await users.GetRolesAsync(user);
        return TypedResults.Ok(new MeResponse(user.Id, user.Email ?? string.Empty, user.DisplayName, roles.ToList()));
    }

    // Same response whether the email or the password was wrong, so accounts cannot be enumerated.
    private static IResult InvalidCredentials() => ApiResults.Problem(
        StatusCodes.Status401Unauthorized,
        "Unauthorized",
        "Invalid email or password.",
        "auth.invalid_credentials");
}

internal static class ApiPolicies
{
    public const string User = "api-user";
    public const string Admin = "api-admin";
}
