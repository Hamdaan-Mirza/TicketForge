using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using TicketForge.Infrastructure.Identity;

namespace TicketForge.Web.Tests.Infrastructure;

public static partial class TestHelpers
{
    public const string Password = "Passw0rd!";

    public static string UniqueEmail(string prefix = "user") => $"{prefix}-{Guid.NewGuid():N}@example.com";

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response)
    {
        var value = await response.Content.ReadFromJsonAsync<T>(Json.Options);
        Assert.NotNull(value);
        return value;
    }

    public static Task<ProblemResponse> ReadProblemAsync(this HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return response.ReadAsync<ProblemResponse>();
    }

    public static async Task AssertStatusAsync(this HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode != expected)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.Fail($"Expected {(int)expected} {expected} but got {(int)response.StatusCode} {response.StatusCode}: {body}");
        }
    }

    /// <summary>Registers a customer through the API and returns a client authenticated with their JWT.</summary>
    public static async Task<(HttpClient Client, string UserId, string Email)> CreateApiUserAsync(this TicketForgeFactory factory, string? email = null)
    {
        email ??= UniqueEmail();
        var anonymous = factory.CreateClient();
        var register = await anonymous.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password, displayName = "Test User" });
        await register.AssertStatusAsync(HttpStatusCode.Created);

        var client = await factory.CreateTokenClientAsync(email, Password);
        var me = await (await client.GetAsync("/api/v1/auth/me")).ReadAsync<MeResponseModel>();
        return (client, me.Id, email);
    }

    public static async Task<HttpClient> CreateTokenClientAsync(this TicketForgeFactory factory, string email, string password)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/token", new { email, password });
        await response.AssertStatusAsync(HttpStatusCode.OK);
        var token = await response.ReadAsync<TokenResponseModel>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return client;
    }

    /// <summary>Creates a user directly (optionally an admin) without going through the API.</summary>
    public static async Task<string> CreateUserAsync(this TicketForgeFactory factory, string email, bool admin = false)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = email, Email = email, DisplayName = admin ? "Admin" : "Customer" };
        var created = await users.CreateAsync(user, Password);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(e => e.Description)));
        if (admin)
        {
            Assert.True((await users.AddToRoleAsync(user, Roles.Admin)).Succeeded);
        }

        return user.Id;
    }

    public static async Task<HttpClient> CreateAdminApiClientAsync(this TicketForgeFactory factory)
    {
        var email = UniqueEmail("admin");
        await factory.CreateUserAsync(email, admin: true);
        return await factory.CreateTokenClientAsync(email, Password);
    }

    public static object EventRequest(TicketForgeFactory factory, string? name = null, int seatsPerRow = 6, int rows = 2, TimeSpan? startsIn = null) => new
    {
        name = name ?? $"Test Event {Guid.NewGuid():N}"[..30],
        description = "Integration test event",
        venue = "Test Hall",
        startsAt = factory.Time.GetUtcNow() + (startsIn ?? TimeSpan.FromDays(7)),
        currency = "ZAR",
        seatsPerRow,
        tiers = new[] { new { name = "Standard", rowCount = rows, price = 100.00m } },
    };

    public static async Task<EventDetailResponse> CreateEventAsync(this TicketForgeFactory factory, HttpClient? admin = null, int seatsPerRow = 6, int rows = 2, TimeSpan? startsIn = null, string? name = null)
    {
        admin ??= await factory.CreateAdminApiClientAsync();
        var response = await admin.PostAsJsonAsync("/api/v1/events", EventRequest(factory, name, seatsPerRow, rows, startsIn));
        await response.AssertStatusAsync(HttpStatusCode.Created);
        return await response.ReadAsync<EventDetailResponse>();
    }

    public static Guid SeatId(this EventDetailResponse evt, string label) => evt.Seats.Single(s => s.Label == label).Id;

    public static async Task<HttpResponseMessage> HoldAsync(this HttpClient client, EventDetailResponse evt, params string[] labels) =>
        await client.PostAsJsonAsync($"/api/v1/events/{evt.Id}/holds", new { seatIds = labels.Select(evt.SeatId).ToArray() });

    public static async Task<HttpResponseMessage> CheckoutAsync(this HttpClient client, Guid holdId, string? idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/holds/{holdId}/checkout");
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    // ---------- Browser (cookie) helpers for server-rendered pages ----------

    public static string AntiforgeryToken(string html)
    {
        var match = AntiforgeryPattern().Match(html);
        Assert.True(match.Success, "No antiforgery token found in the page.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    /// <summary>GETs a form page and POSTs the given fields back with its antiforgery token and handler name.</summary>
    public static async Task<HttpResponseMessage> SubmitFormAsync(
        this HttpClient client,
        string url,
        string formName,
        IEnumerable<KeyValuePair<string, string>> fields)
    {
        var page = await client.GetAsync(url);
        await page.AssertStatusAsync(HttpStatusCode.OK);
        var html = await page.Content.ReadAsStringAsync();

        var form = new List<KeyValuePair<string, string>>(fields)
        {
            new("_handler", formName),
            new("__RequestVerificationToken", AntiforgeryToken(html)),
        };
        return await client.PostAsync(url, new FormUrlEncodedContent(form));
    }

    public static async Task<HttpResponseMessage> SignInAsync(this HttpClient client, string email, string password = Password, string url = "/account/login") =>
        await client.SubmitFormAsync(url, "login", [new("Input.Email", email), new("Input.Password", password)]);

    public static async Task<HttpClient> CreateSignedInBrowserAsync(this TicketForgeFactory factory, string email)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.SignInAsync(email);
        await response.AssertStatusAsync(HttpStatusCode.Redirect);
        return client;
    }

    public static string RelativeLocation(this HttpResponseMessage response)
    {
        var location = response.Headers.Location;
        Assert.NotNull(location);
        return location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
    }

    [GeneratedRegex("<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AntiforgeryPattern();
}
