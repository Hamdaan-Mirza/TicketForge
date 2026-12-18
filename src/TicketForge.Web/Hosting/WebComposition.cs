using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Scalar.AspNetCore;
using TicketForge.Application;
using TicketForge.Application.Abstractions;
using TicketForge.Infrastructure;
using TicketForge.Infrastructure.Identity;
using TicketForge.Infrastructure.Persistence;
using TicketForge.Web.Api;
using TicketForge.Web.Components;
using TicketForge.Web.Realtime;

namespace TicketForge.Web.Hosting;

internal static class WebComposition
{
    public static WebApplicationBuilder AddTicketForge(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;

        services.AddApplication(ReservationOptions.Load(configuration).ToPolicy());
        services.AddInfrastructure(configuration);

        // Real-time
        services.AddSingleton<SeatUpdateBroadcaster>();
        services.AddSingleton<ISeatUpdateNotifier>(sp => sp.GetRequiredService<SeatUpdateBroadcaster>());
        services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        // UI
        services.AddRazorComponents().AddInteractiveServerComponents();
        services.AddCascadingAuthenticationState();
        services.AddSingleton<ScopedServiceRunner>();
        var display = configuration.GetSection(DisplayOptions.SectionName).Get<DisplayOptions>() ?? new DisplayOptions();
        services.AddSingleton(new DisplayTime(display));

        AddSecurity(services, configuration);

        // API
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
            ctx.ProblemDetails.Extensions.TryAdd("traceId", ctx.HttpContext.TraceIdentifier));
        services.AddOpenApi(o => o.AddDocumentTransformer<OpenApiBearerTransformer>());
        services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");

        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.KnownIPNetworks.Clear(); // the container is expected to sit behind a trusted reverse proxy
            o.KnownProxies.Clear();
        });

        return builder;
    }

    private static void AddSecurity(IServiceCollection services, IConfiguration configuration)
    {
        // Browser UI: Identity cookie. API: JWT bearer only, so API calls are not exposed to CSRF.
        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddIdentityCookies();
        services.AddAuthentication().AddJwtBearer();

        services.ConfigureApplicationCookie(o =>
        {
            o.LoginPath = "/account/login";
            o.LogoutPath = "/account/logout";
            o.AccessDeniedPath = "/account/access-denied";
            o.Cookie.Name = "TicketForge.Auth";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = true;
        });

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((o, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = jwt.CreateSecurityKey(),
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateIssuerSigningKey = true,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = JwtTokenService.NameClaimType,
                    RoleClaimType = JwtTokenService.RoleClaimType,
                };
                o.Events = new JwtBearerEvents
                {
                    // Reject tokens of users that were deleted or locked out after the token was issued.
                    OnTokenValidated = async ctx =>
                    {
                        var userId = ctx.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                        var users = ctx.HttpContext.RequestServices.GetRequiredService<UserManager<AppUser>>();
                        var user = userId is null ? null : await users.FindByIdAsync(userId);
                        if (user is null || await users.IsLockedOutAsync(user))
                        {
                            ctx.Fail("The user no longer exists or is locked out.");
                        }
                    },
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(ApiPolicies.User, p => p
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser())
            .AddPolicy(ApiPolicies.Admin, p => p
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .RequireRole(Roles.Admin));

        var rateLimits = configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>()
            ?? new RateLimitingOptions();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AuthEndpoints.RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimits.AuthPermitLimit,
                    Window = TimeSpan.FromSeconds(rateLimits.AuthWindowSeconds),
                    QueueLimit = 0,
                }));
            o.OnRejected = async (ctx, ct) =>
            {
                if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    ctx.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                await ApiResults.Problem(
                        StatusCodes.Status429TooManyRequests,
                        "Too many requests",
                        "Too many attempts. Please wait a moment and try again.",
                        "rate_limited")
                    .ExecuteAsync(ctx.HttpContext);
            };
        });
    }

    public static WebApplication UseTicketForge(this WebApplication app)
    {
        static bool IsApi(HttpContext ctx) => ctx.Request.Path.StartsWithSegments("/api");

        app.UseForwardedHeaders();

        // One fixed culture keeps number/date parsing and formatting identical on every server, whatever its locale.
        app.UseRequestLocalization(o =>
        {
            o.SetDefaultCulture("en-US");
            o.AddSupportedCultures("en-US");
            o.AddSupportedUICultures("en-US");
            o.RequestCultureProviders.Clear();
        });

        // Browser requests get friendly HTML error pages. These must be registered on the main pipeline (not in a
        // branch) so that re-executing "/error" or "/not-found" re-runs routing.
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/error", createScopeForErrors: true);
        }

        app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

        // ...but never for API calls (they get ProblemDetails below) or for non-GET requests, whose real status
        // (e.g. 400 for a failed antiforgery check) must not be replaced by a "page not found" page.
        app.Use((ctx, next) =>
        {
            if (IsApi(ctx) || !(HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
            {
                ctx.Features.Get<IStatusCodePagesFeature>()?.Enabled = false;
            }

            return next(ctx);
        });

        // Empty API error responses (401, 404 for unknown routes, 405, ...) become RFC 9457 ProblemDetails.
        app.UseWhen(IsApi, api => api.UseStatusCodePages());

        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        if (app.Configuration.GetValue("Hosting:HttpsRedirection", defaultValue: false))
        {
            app.UseHttpsRedirection();
        }

        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();

        app.MapStaticAssets();

        if (app.Configuration.GetValue("Api:EnableReference", defaultValue: app.Environment.IsDevelopment()))
        {
            app.MapOpenApi();
            app.MapScalarApiReference(o => o.WithTitle("TicketForge API"));
        }

        app.MapHealthChecks("/health", new HealthCheckOptions { AllowCachingResponses = false });

        app.MapGroup("/api/v1")
            .AddEndpointFilter<ApiExceptionFilter>()
            .MapAuthEndpoints()
            .MapTicketingEndpoints();

        app.MapHub<SeatHub>(SeatHub.Path);
        app.MapAccountEndpoints();

        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        return app;
    }

    /// <summary>
    /// Sign-out is a POST with an antiforgery token, so a malicious page cannot log users out. Binding a form
    /// parameter makes the framework validate the token before the handler runs.
    /// </summary>
    private static void MapAccountEndpoints(this WebApplication app) =>
        app.MapPost("/account/logout", async (SignInManager<AppUser> signIn, [FromForm(Name = "returnUrl")] string? returnUrl) =>
        {
            await signIn.SignOutAsync();
            return Results.LocalRedirect(SafeReturnUrl.Normalise(returnUrl));
        }).ExcludeFromDescription();
}

/// <summary>Prevents open redirects: only app-relative paths are accepted.</summary>
public static class SafeReturnUrl
{
    public static string Normalise(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl)
        && returnUrl.StartsWith('/')
        && !returnUrl.StartsWith("//", StringComparison.Ordinal)
        && !returnUrl.StartsWith("/\\", StringComparison.Ordinal)
        && !returnUrl.Any(char.IsControl)
            ? returnUrl
            : "/";
}
