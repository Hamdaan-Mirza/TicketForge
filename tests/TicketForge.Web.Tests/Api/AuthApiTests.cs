using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TicketForge.Infrastructure.Identity;
using TicketForge.Web.Tests.Infrastructure;
using static TicketForge.Web.Tests.Infrastructure.TestHelpers;

namespace TicketForge.Web.Tests.Api;

public sealed class AuthApiTests(TicketForgeFactory factory) : IClassFixture<TicketForgeFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Register_creates_an_account()
    {
        var email = UniqueEmail();

        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password, displayName = "  Thandi  " });

        await response.AssertStatusAsync(HttpStatusCode.Created);
        var body = await response.ReadAsync<Dictionary<string, string>>();
        Assert.Equal(email, body["email"]);
        Assert.Equal("Thandi", body["displayName"]);
    }

    [Fact]
    public async Task Register_rejects_a_duplicate_email_case_insensitively()
    {
        var email = UniqueEmail();
        await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password, displayName = "A" });

        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email = email.ToUpperInvariant(), password = Password, displayName = "B" });

        await response.AssertStatusAsync(HttpStatusCode.Conflict);
        Assert.Equal("auth.duplicate_email", (await response.ReadProblemAsync()).Code);
    }

    [Fact]
    public async Task Register_validates_every_field()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email = "not-an-email", password = "", displayName = "" });

        await response.AssertStatusAsync(HttpStatusCode.BadRequest);
        var problem = await response.ReadProblemAsync();
        Assert.Equal(["DisplayName", "Email", "Password"], problem.Errors!.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Register_enforces_the_password_policy()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email = UniqueEmail(), password = "short", displayName = "A" });

        await response.AssertStatusAsync(HttpStatusCode.BadRequest);
        Assert.True((await response.ReadProblemAsync()).Errors!.ContainsKey("Password"));
    }

    [Fact]
    public async Task Register_rejects_a_missing_body()
    {
        var response = await _client.PostAsync("/api/v1/auth/register", new StringContent("", null, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_token_authenticates_api_calls()
    {
        var (client, userId, email) = await factory.CreateApiUserAsync();

        var me = await (await client.GetAsync("/api/v1/auth/me")).ReadAsync<MeResponseModel>();

        Assert.Equal((userId, email, "Test User"), (me.Id, me.Email, me.DisplayName));
        Assert.Empty(me.Roles);
    }

    [Fact]
    public async Task Admin_tokens_carry_the_admin_role()
    {
        var admin = await factory.CreateAdminApiClientAsync();

        var me = await (await admin.GetAsync("/api/v1/auth/me")).ReadAsync<MeResponseModel>();

        Assert.Equal(["Admin"], me.Roles);
    }

    [Theory]
    [InlineData("wrong-password")]
    [InlineData("")]
    public async Task Bad_credentials_get_the_same_401(string password)
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);

        var wrongPassword = await _client.PostAsJsonAsync("/api/v1/auth/token", new { email, password });
        var unknownUser = await _client.PostAsJsonAsync("/api/v1/auth/token", new { email = UniqueEmail(), password = Password });

        foreach (var response in new[] { wrongPassword, unknownUser })
        {
            await response.AssertStatusAsync(HttpStatusCode.Unauthorized);
            var problem = await response.ReadProblemAsync();
            Assert.Equal("auth.invalid_credentials", problem.Code);
            Assert.Equal("Invalid email or password.", problem.Detail);
        }
    }

    [Fact]
    public async Task Repeated_failures_lock_the_account()
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/v1/auth/token", new { email, password = "nope" })).StatusCode);
        }

        var fifth = await _client.PostAsJsonAsync("/api/v1/auth/token", new { email, password = "nope" });
        var evenWithTheRightPassword = await _client.PostAsJsonAsync("/api/v1/auth/token", new { email, password = Password });

        Assert.Equal("auth.locked_out", (await fifth.ReadProblemAsync()).Code);
        await evenWithTheRightPassword.AssertStatusAsync(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Protected_endpoints_require_a_token()
    {
        var response = await _client.GetAsync("/api/v1/orders");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
    }

    [Fact]
    public async Task Tampered_tokens_are_rejected()
    {
        var (client, _, _) = await factory.CreateApiUserAsync();
        var token = client.DefaultRequestHeaders.Authorization!.Parameter!;
        var tampered = new HttpClient(factory.Server.CreateHandler()) { BaseAddress = factory.Server.BaseAddress };
        tampered.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token[..^4] + "AAAA");

        Assert.Equal(HttpStatusCode.Unauthorized, (await tampered.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Tokens_stop_working_when_the_user_is_deleted()
    {
        var (client, userId, _) = await factory.CreateApiUserAsync();

        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            await users.DeleteAsync((await users.FindByIdAsync(userId))!);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_browser_cookie_does_not_authenticate_the_api()
    {
        // The API only accepts bearer tokens, which makes it immune to cross-site request forgery.
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);
        var browser = await factory.CreateSignedInBrowserAsync(email);

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/auth/me")).StatusCode);
    }
}

public sealed class RateLimitTests(RateLimitedFactory factory) : IClassFixture<RateLimitedFactory>
{
    [Fact]
    public async Task Auth_endpoints_are_throttled()
    {
        var client = factory.CreateClient();
        var body = new { email = UniqueEmail(), password = "x" };

        await client.PostAsJsonAsync("/api/v1/auth/token", body);
        await client.PostAsJsonAsync("/api/v1/auth/token", body);
        var third = await client.PostAsJsonAsync("/api/v1/auth/token", body);

        await third.AssertStatusAsync(HttpStatusCode.TooManyRequests);
        Assert.Equal("rate_limited", (await third.ReadProblemAsync()).Code);
        Assert.True(third.Headers.RetryAfter is not null);

        // Other endpoints are not affected.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/events")).StatusCode);
    }
}
