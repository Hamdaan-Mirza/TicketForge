using System.Net;
using System.Text.RegularExpressions;
using TicketForge.Web.Tests.Infrastructure;
using static TicketForge.Web.Tests.Infrastructure.TestHelpers;

namespace TicketForge.Web.Tests.Ui;

/// <summary>Server-rendered pages: routing, auth redirects, forms, and the accessibility basics of the markup.</summary>
public sealed partial class PageTests(TicketForgeFactory factory) : IClassFixture<TicketForgeFactory>
{
    private async Task<(HttpResponseMessage Response, string Html)> GetPageAsync(string url, HttpClient? client = null)
    {
        var response = await (client ?? factory.CreateBrowserClient()).GetAsync(url);
        return (response, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Every_page_has_the_accessible_shell()
    {
        var (response, html) = await GetPageAsync("/");

        await response.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Contains("<html lang=\"en\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Upcoming events · TicketForge</title>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"skip-link\" href=\"/#main-content\"", html, StringComparison.Ordinal);
        Assert.Contains("<main id=\"main-content\"", html, StringComparison.Ordinal);
        Assert.Contains("<nav aria-label=\"Main\">", html, StringComparison.Ordinal);
        Assert.Contains("<header", html, StringComparison.Ordinal);
        Assert.Contains("<footer", html, StringComparison.Ordinal);
        Assert.Single(H1Pattern().Matches(html));
        Assert.Contains("aria-current=\"page\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Skip_link_points_at_the_current_page()
    {
        var evt = await factory.CreateEventAsync();

        var (_, html) = await GetPageAsync($"/events/{evt.Id}");

        Assert.Contains($"href=\"/events/{evt.Id}#main-content\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_lists_and_searches_events()
    {
        var name = $"Listed {Guid.NewGuid():N}"[..20];
        var evt = await factory.CreateEventAsync(name: name);

        var (_, found) = await GetPageAsync($"/?search={Uri.EscapeDataString(name)}");
        var (_, missing) = await GetPageAsync("/?search=no-such-event-anywhere");

        Assert.Contains($"href=\"events/{evt.Id}\"", found, StringComparison.Ordinal);
        Assert.Contains("1 event match", found, StringComparison.Ordinal);
        Assert.Contains("12 of 12 seats available", found, StringComparison.Ordinal);
        Assert.Contains("No events match", missing, StringComparison.Ordinal);
        Assert.Contains("role=\"search\"", found, StringComparison.Ordinal);
        Assert.Contains("<label for=\"search\">", found, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_reports_invalid_paging_politely()
    {
        var (response, html) = await GetPageAsync("/?page=0");

        await response.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Contains("Page must be 1 or greater.", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Event_page_renders_an_accessible_seat_map()
    {
        var evt = await factory.CreateEventAsync(seatsPerRow: 3, rows: 1);

        var (response, html) = await GetPageAsync($"/events/{evt.Id}");

        await response.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Contains("role=\"region\" aria-label=\"Seat map\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Row A, seat 1, Standard, R100.00\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"false\"", html, StringComparison.Ordinal);
        Assert.Contains("role=\"group\" aria-labelledby=\"row-label-A\"", html, StringComparison.Ordinal);
        Assert.Contains("Sign in to hold seats", html, StringComparison.Ordinal);
        Assert.Contains($"account/login?returnUrl=%2Fevents%2F{evt.Id}", html, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", html, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_pages_and_events_are_404s()
    {
        var (unknownEvent, eventHtml) = await GetPageAsync($"/events/{Guid.NewGuid()}");
        var (unknownPage, pageHtml) = await GetPageAsync("/no/such/page");

        Assert.Equal(HttpStatusCode.NotFound, unknownEvent.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownPage.StatusCode);
        Assert.Contains("Page not found", eventHtml, StringComparison.Ordinal);
        Assert.Contains("Page not found", pageHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Protected_pages_redirect_to_sign_in()
    {
        var response = await factory.CreateBrowserClient().GetAsync("/orders");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/account/login?ReturnUrl=%2Forders", response.RelativeLocation(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signing_in_sets_a_cookie_and_returns_to_the_requested_page()
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);
        var client = factory.CreateBrowserClient();

        var response = await client.SignInAsync(email, url: "/account/login?returnUrl=%2Forders");

        await response.AssertStatusAsync(HttpStatusCode.Redirect);
        Assert.Equal("/orders", response.RelativeLocation());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("TicketForge.Auth=", StringComparison.Ordinal) && c.Contains("httponly", StringComparison.OrdinalIgnoreCase));

        var (orders, html) = await GetPageAsync("/orders", client);
        await orders.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Contains("You have not bought any tickets yet.", html, StringComparison.Ordinal);
        Assert.Contains("Signed in as <strong>Customer</strong>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("%2F%2Fevil.example")]
    [InlineData("https%3A%2F%2Fevil.example")]
    public async Task Sign_in_never_redirects_off_site(string returnUrl)
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);

        var response = await factory.CreateBrowserClient().SignInAsync(email, url: $"/account/login?returnUrl={returnUrl}");

        Assert.Equal("/", response.RelativeLocation());
    }

    [Fact]
    public async Task Wrong_password_shows_an_error_summary()
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);

        var response = await factory.CreateBrowserClient().SignInAsync(email, "wrong");
        var html = await response.Content.ReadAsStringAsync();

        await response.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Contains("class=\"error-summary\" role=\"alert\" tabindex=\"-1\" autofocus", html, StringComparison.Ordinal);
        Assert.Contains("Invalid email or password.", html, StringComparison.Ordinal);
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
        Assert.DoesNotContain(cookies, c => c.StartsWith("TicketForge.Auth=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Empty_sign_in_form_marks_fields_invalid()
    {
        var response = await factory.CreateBrowserClient().SignInAsync("", "");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("Enter your email address.", html, StringComparison.Ordinal);
        Assert.Contains("Enter your password.", html, StringComparison.Ordinal);
        Assert.Matches(InvalidEmailInputPattern(), html);
        Assert.Contains("aria-describedby=\"email-error\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forms_without_an_antiforgery_token_are_rejected()
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsync("/account/login", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "login"),
            new KeyValuePair<string, string>("Input.Email", "a@b.c"),
            new KeyValuePair<string, string>("Input.Password", "x"),
        ]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Registration_creates_an_account_and_signs_in()
    {
        var client = factory.CreateBrowserClient();
        var email = UniqueEmail();

        var response = await client.SubmitFormAsync("/account/register", "register",
        [
            new("Input.DisplayName", "Sipho"),
            new("Input.Email", email),
            new("Input.Password", Password),
            new("Input.ConfirmPassword", Password),
        ]);

        await response.AssertStatusAsync(HttpStatusCode.Redirect);
        var (_, html) = await GetPageAsync("/", client);
        Assert.Contains("Signed in as <strong>Sipho</strong>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Registration_reports_mismatched_passwords_and_duplicates()
    {
        var existing = UniqueEmail();
        await factory.CreateUserAsync(existing);
        var client = factory.CreateBrowserClient();

        var mismatch = await client.SubmitFormAsync("/account/register", "register",
        [
            new("Input.DisplayName", "A"), new("Input.Email", UniqueEmail()),
            new("Input.Password", Password), new("Input.ConfirmPassword", "Different1"),
        ]);
        var duplicate = await client.SubmitFormAsync("/account/register", "register",
        [
            new("Input.DisplayName", "A"), new("Input.Email", existing),
            new("Input.Password", Password), new("Input.ConfirmPassword", Password),
        ]);

        Assert.Contains("The passwords do not match.", await mismatch.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("An account with this email address already exists.", await duplicate.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Customers_cannot_open_admin_pages()
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);
        var client = await factory.CreateSignedInBrowserAsync(email);

        var response = await client.GetAsync("/admin/events/new");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/account/access-denied", response.RelativeLocation(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Admins_can_create_events_through_the_form()
    {
        var email = UniqueEmail("admin");
        await factory.CreateUserAsync(email, admin: true);
        var client = await factory.CreateSignedInBrowserAsync(email);
        var startsAt = factory.Time.GetUtcNow().AddDays(10).AddHours(2); // SAST is UTC+2

        var response = await client.SubmitFormAsync("/admin/events/new", "create-event",
        [
            new("Input.Name", "Form Created Show"),
            new("Input.Venue", "Form Hall"),
            new("Input.Description", ""),
            new("Input.StartsAtLocal", startsAt.ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture)),
            new("Input.Currency", "zar"),
            new("Input.SeatsPerRow", "4"),
            new("Input.Tier1Name", "Front"), new("Input.Tier1Rows", "1"), new("Input.Tier1Price", "350.50"),
            new("Input.Tier2Name", "Back"), new("Input.Tier2Rows", "2"), new("Input.Tier2Price", "120"),
            new("Input.Tier3Name", ""), new("Input.Tier3Rows", ""), new("Input.Tier3Price", ""),
        ]);

        await response.AssertStatusAsync(HttpStatusCode.Redirect);
        var location = response.RelativeLocation();
        Assert.Matches(EventUrlPattern(), location);

        var (page, html) = await GetPageAsync(location, client);
        await page.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Contains("Form Created Show", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Row A, seat 1, Front, R350.50\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Row C, seat 4, Back, R120.00\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_event_form_shows_field_errors()
    {
        var email = UniqueEmail("admin");
        await factory.CreateUserAsync(email, admin: true);
        var client = await factory.CreateSignedInBrowserAsync(email);

        var response = await client.SubmitFormAsync("/admin/events/new", "create-event",
        [
            new("Input.Name", "Ok Name"),
            new("Input.Venue", "Hall"),
            new("Input.StartsAtLocal", "2001-01-01T10:00"),
            new("Input.Currency", "ZAR"),
            new("Input.SeatsPerRow", "4"),
            new("Input.Tier1Name", "Front"), new("Input.Tier1Rows", "1"), new("Input.Tier1Price", "1.999"),
            new("Input.Tier2Name", ""), new("Input.Tier2Rows", "3"), new("Input.Tier2Price", ""),
        ]);
        var html = await response.Content.ReadAsStringAsync();

        await response.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Contains("The price for tier 1 can have at most two decimal places.", html, StringComparison.Ordinal);
        Assert.Contains("Enter a name for price tier 2.", html, StringComparison.Ordinal);
        Assert.Contains("Enter a price greater than zero for price tier 2.", html, StringComparison.Ordinal);
        Assert.Matches(InvalidTier2NamePattern(), html);
    }

    [Fact]
    public async Task Domain_errors_from_the_event_form_are_mapped_to_fields()
    {
        var email = UniqueEmail("admin");
        await factory.CreateUserAsync(email, admin: true);
        var client = await factory.CreateSignedInBrowserAsync(email);

        var response = await client.SubmitFormAsync("/admin/events/new", "create-event",
        [
            new("Input.Name", "Past Show"),
            new("Input.Venue", "Hall"),
            new("Input.StartsAtLocal", "2001-01-01T10:00"),
            new("Input.Currency", "ZAR"),
            new("Input.SeatsPerRow", "4"),
            new("Input.Tier1Name", "Front"), new("Input.Tier1Rows", "1"), new("Input.Tier1Price", "10"),
        ]);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("The event must start in the future.", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Customers_see_their_orders_and_tickets()
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);
        var api = await factory.CreateTokenClientAsync(email, Password);
        var evt = await factory.CreateEventAsync(name: "Order Page Show");
        var hold = await (await api.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();
        var order = await (await api.CheckoutAsync(hold.Id, "page-test")).ReadAsync<OrderResponse>();
        var browser = await factory.CreateSignedInBrowserAsync(email);

        var (_, list) = await GetPageAsync("/orders", browser);
        var (_, detail) = await GetPageAsync($"/orders/{order.Id}?confirmed=true", browser);

        Assert.Contains("Order Page Show", list, StringComparison.Ordinal);
        Assert.Contains("<caption id=\"orders-caption\">", list, StringComparison.Ordinal);
        Assert.Contains("<th scope=\"col\">", list, StringComparison.Ordinal);
        Assert.Contains("Booking confirmed", detail, StringComparison.Ordinal);
        Assert.Contains(order.Tickets[0].Code, detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_customers_order_page_is_404()
    {
        var owner = UniqueEmail();
        await factory.CreateUserAsync(owner);
        var api = await factory.CreateTokenClientAsync(owner, Password);
        var evt = await factory.CreateEventAsync();
        var hold = await (await api.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();
        var order = await (await api.CheckoutAsync(hold.Id, "private")).ReadAsync<OrderResponse>();

        var intruder = UniqueEmail();
        await factory.CreateUserAsync(intruder);
        var browser = await factory.CreateSignedInBrowserAsync(intruder);

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"/orders/{order.Id}")).StatusCode);
    }

    [Fact]
    public async Task Sign_out_requires_a_post_with_an_antiforgery_token()
    {
        var email = UniqueEmail();
        await factory.CreateUserAsync(email);
        var client = await factory.CreateSignedInBrowserAsync(email);

        var forged = await client.PostAsync("/account/logout", new FormUrlEncodedContent([new KeyValuePair<string, string>("returnUrl", "/")]));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        // The forged request must not have signed the user out.
        var (_, home) = await GetPageAsync("/", client);
        Assert.Contains(">Sign out</button>", home, StringComparison.Ordinal);
        var response = await client.PostAsync("/account/logout", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("returnUrl", "https://evil.example"),
            new KeyValuePair<string, string>("__RequestVerificationToken", AntiforgeryToken(home)),
        ]));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.RelativeLocation());
        var (_, after) = await GetPageAsync("/", client);
        Assert.Contains(">Sign in</a>", after, StringComparison.Ordinal);
    }

    [GeneratedRegex("<h1[ >]")]
    private static partial Regex H1Pattern();

    [GeneratedRegex("id=\"email\"[^>]*aria-invalid=\"true\"|aria-invalid=\"true\"[^>]*id=\"email\"")]
    private static partial Regex InvalidEmailInputPattern();

    [GeneratedRegex("id=\"tier2-name\"[^>]*aria-invalid=\"true\"")]
    private static partial Regex InvalidTier2NamePattern();

    [GeneratedRegex("^/events/[0-9a-f-]{36}$")]
    private static partial Regex EventUrlPattern();
}
