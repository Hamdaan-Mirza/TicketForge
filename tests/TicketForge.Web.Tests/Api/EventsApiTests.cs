using System.Net;
using System.Net.Http.Json;
using TicketForge.Web.Tests.Infrastructure;

namespace TicketForge.Web.Tests.Api;

public sealed class EventsApiTests(TicketForgeFactory factory) : IClassFixture<TicketForgeFactory>
{
    private readonly HttpClient _anonymous = factory.CreateClient();

    [Fact]
    public async Task Admins_can_create_events()
    {
        var admin = await factory.CreateAdminApiClientAsync();

        var response = await admin.PostAsJsonAsync("/api/v1/events", TestHelpers.EventRequest(factory, "Created Show", seatsPerRow: 5, rows: 3));

        await response.AssertStatusAsync(HttpStatusCode.Created);
        var evt = await response.ReadAsync<EventDetailResponse>();
        Assert.Equal($"/api/v1/events/{evt.Id}", response.Headers.Location!.OriginalString);
        Assert.Equal(("Created Show", 15, true), (evt.Name, evt.Seats.Count, evt.IsOnSale));
        Assert.All(evt.Seats, s => Assert.Equal("Available", s.Status));
        Assert.Equal(10_000, evt.Seats[0].Price.MinorUnits);
    }

    [Fact]
    public async Task Creating_events_requires_the_admin_role()
    {
        var (customer, _, _) = await factory.CreateApiUserAsync();

        var asCustomer = await customer.PostAsJsonAsync("/api/v1/events", TestHelpers.EventRequest(factory));
        var asAnonymous = await _anonymous.PostAsJsonAsync("/api/v1/events", TestHelpers.EventRequest(factory));

        Assert.Equal(HttpStatusCode.Forbidden, asCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, asAnonymous.StatusCode);
    }

    [Fact]
    public async Task Invalid_events_return_field_errors()
    {
        var admin = await factory.CreateAdminApiClientAsync();

        var response = await admin.PostAsJsonAsync("/api/v1/events", new
        {
            name = "x",
            venue = "",
            startsAt = factory.Time.GetUtcNow().AddDays(-1),
            currency = "rand",
            seatsPerRow = 0,
            tiers = new[] { new { name = "A", rowCount = 1, price = 1.234m } },
        });

        await response.AssertStatusAsync(HttpStatusCode.BadRequest);
        var problem = await response.ReadProblemAsync();
        Assert.Equal("event.invalid", problem.Code);
        Assert.True(problem.Errors!.ContainsKey("Tiers[0].Price"));
    }

    [Fact]
    public async Task Domain_rules_are_reported_per_field()
    {
        var admin = await factory.CreateAdminApiClientAsync();

        var response = await admin.PostAsJsonAsync("/api/v1/events", new
        {
            name = "x",
            venue = "",
            startsAt = factory.Time.GetUtcNow().AddDays(-1),
            currency = "rand",
            seatsPerRow = 0,
            tiers = new[] { new { name = "A", rowCount = 30, price = 10m } },
        });

        var problem = await response.ReadProblemAsync();
        Assert.Equal(
            ["Currency", "Name", "SeatsPerRow", "StartsAtUtc", "Tiers", "Venue"],
            problem.Errors!.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Malformed_json_is_a_bad_request()
    {
        var admin = await factory.CreateAdminApiClientAsync();

        var response = await admin.PostAsync("/api/v1/events", new StringContent("{ \"name\": ", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Anyone_can_browse_events()
    {
        var name = $"Browse {Guid.NewGuid():N}";
        var created = await factory.CreateEventAsync(name: name);

        var page = await (await _anonymous.GetAsync($"/api/v1/events?search={Uri.EscapeDataString(name)}")).ReadAsync<PagedResponse<EventSummaryResponse>>();
        var detail = await (await _anonymous.GetAsync($"/api/v1/events/{created.Id}")).ReadAsync<EventDetailResponse>();

        var summary = Assert.Single(page.Items);
        Assert.Equal((created.Id, 12, 12), (summary.Id, summary.TotalSeats, summary.AvailableSeats));
        Assert.Equal(12, detail.Seats.Count);
    }

    [Fact]
    public async Task Listing_validates_paging()
    {
        var response = await _anonymous.GetAsync("/api/v1/events?pageSize=500");

        await response.AssertStatusAsync(HttpStatusCode.BadRequest);
        Assert.Equal("paging.invalid_page_size", (await response.ReadProblemAsync()).Code);
    }

    [Fact]
    public async Task Unknown_events_are_404_problems()
    {
        var response = await _anonymous.GetAsync($"/api/v1/events/{Guid.NewGuid()}");

        await response.AssertStatusAsync(HttpStatusCode.NotFound);
        var problem = await response.ReadProblemAsync();
        Assert.Equal(("event.not_found", 404), (problem.Code, problem.Status));
        Assert.False(string.IsNullOrEmpty(problem.TraceId));
    }

    [Fact]
    public async Task Non_guid_ids_do_not_match_the_route()
    {
        var response = await _anonymous.GetAsync("/api/v1/events/not-a-guid");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
