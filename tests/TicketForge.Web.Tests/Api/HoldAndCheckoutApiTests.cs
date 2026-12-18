using System.Net;
using System.Net.Http.Json;
using TicketForge.Web.Tests.Infrastructure;

namespace TicketForge.Web.Tests.Api;

public sealed class HoldAndCheckoutApiTests(TicketForgeFactory factory) : IClassFixture<TicketForgeFactory>
{
    [Fact]
    public async Task Full_purchase_flow()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();

        var holdResponse = await customer.HoldAsync(evt, "A1", "A2");
        await holdResponse.AssertStatusAsync(HttpStatusCode.Created);
        var hold = await holdResponse.ReadAsync<HoldResponse>();
        Assert.Equal($"/api/v1/holds/{hold.Id}", holdResponse.Headers.Location!.OriginalString);
        Assert.Equal(("Active", 2, 20_000L), (hold.Status, hold.Seats.Count, hold.Total.MinorUnits));

        var checkout = await customer.CheckoutAsync(hold.Id, "order-1");
        await checkout.AssertStatusAsync(HttpStatusCode.Created);
        var order = await checkout.ReadAsync<OrderResponse>();
        Assert.Equal($"/api/v1/orders/{order.Id}", checkout.Headers.Location!.OriginalString);
        Assert.Equal(["A1", "A2"], order.Tickets.Select(t => t.Seat).ToArray());

        var orders = await (await customer.GetAsync("/api/v1/orders")).ReadAsync<List<OrderResponse>>();
        Assert.Equal(order.Id, Assert.Single(orders).Id);

        var seats = (await (await factory.CreateClient().GetAsync($"/api/v1/events/{evt.Id}")).ReadAsync<EventDetailResponse>()).Seats;
        Assert.Equal("Sold", seats.Single(s => s.Label == "A1").Status);
    }

    [Fact]
    public async Task Retrying_checkout_replays_the_original_order()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();
        var hold = await (await customer.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();

        var first = await customer.CheckoutAsync(hold.Id, "retry-key");
        var retry = await customer.CheckoutAsync(hold.Id, "retry-key");

        await retry.AssertStatusAsync(HttpStatusCode.OK);
        Assert.Equal("true", retry.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal((await first.ReadAsync<OrderResponse>()).Id, (await retry.ReadAsync<OrderResponse>()).Id);
    }

    [Fact]
    public async Task Checkout_requires_an_idempotency_key()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();
        var hold = await (await customer.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();

        var response = await customer.CheckoutAsync(hold.Id, idempotencyKey: null);

        await response.AssertStatusAsync(HttpStatusCode.BadRequest);
        Assert.Equal("order.invalid_idempotency_key", (await response.ReadProblemAsync()).Code);
    }

    [Fact]
    public async Task Reusing_a_key_for_another_hold_is_unprocessable()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();
        var first = await (await customer.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();
        await customer.CheckoutAsync(first.Id, "same-key");
        var second = await (await customer.HoldAsync(evt, "A2")).ReadAsync<HoldResponse>();

        var response = await customer.CheckoutAsync(second.Id, "same-key");

        await response.AssertStatusAsync(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("order.idempotency_key_reused", (await response.ReadProblemAsync()).Code);
    }

    [Fact]
    public async Task Taken_seats_are_a_conflict()
    {
        var evt = await factory.CreateEventAsync();
        var (first, _, _) = await factory.CreateApiUserAsync();
        var (second, _, _) = await factory.CreateApiUserAsync();
        await first.HoldAsync(evt, "A1");

        var response = await second.HoldAsync(evt, "A1", "A2");

        await response.AssertStatusAsync(HttpStatusCode.Conflict);
        var problem = await response.ReadProblemAsync();
        Assert.Equal("hold.seats_unavailable", problem.Code);
        Assert.Equal("Seat A1 is no longer available.", problem.Detail);
    }

    [Fact]
    public async Task Concurrent_customers_racing_for_one_seat_get_exactly_one_hold()
    {
        var evt = await factory.CreateEventAsync();
        var customers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => factory.CreateApiUserAsync()));

        var responses = await Task.WhenAll(customers.Select(c => c.Client.HoldAsync(evt, "B3")));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }

    [Fact]
    public async Task Hold_validation_errors_are_bad_requests()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();

        var tooMany = await customer.HoldAsync(evt, "A1", "A2", "A3", "A4", "A5");
        var none = await customer.PostAsJsonAsync($"/api/v1/events/{evt.Id}/holds", new { seatIds = Array.Empty<Guid>() });
        var unknownEvent = await customer.PostAsJsonAsync($"/api/v1/events/{Guid.NewGuid()}/holds", new { seatIds = new[] { Guid.NewGuid() } });

        Assert.Equal("hold.too_many_seats", (await tooMany.ReadProblemAsync()).Code);
        Assert.Equal("hold.no_seats", (await none.ReadProblemAsync()).Code);
        await unknownEvent.AssertStatusAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Best_available_finds_adjacent_seats()
    {
        var evt = await factory.CreateEventAsync(seatsPerRow: 6);
        var (customer, _, _) = await factory.CreateApiUserAsync();

        var response = await customer.PostAsJsonAsync($"/api/v1/events/{evt.Id}/holds/best-available", new { quantity = 2 });

        await response.AssertStatusAsync(HttpStatusCode.Created);
        Assert.Equal(["A3", "A4"], (await response.ReadAsync<HoldResponse>()).Seats.Select(s => s.Label).ToArray());
    }

    [Fact]
    public async Task Active_hold_endpoint_returns_204_when_there_is_none()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await customer.GetAsync($"/api/v1/events/{evt.Id}/holds/active")).StatusCode);
        var hold = await (await customer.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();
        var active = await (await customer.GetAsync($"/api/v1/events/{evt.Id}/holds/active")).ReadAsync<HoldResponse>();

        Assert.Equal(hold.Id, active.Id);
    }

    [Fact]
    public async Task Extend_and_release()
    {
        var evt = await factory.CreateEventAsync();
        var (customer, _, _) = await factory.CreateApiUserAsync();
        var hold = await (await customer.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();

        var extended = await (await customer.PostAsync($"/api/v1/holds/{hold.Id}/extend", null)).ReadAsync<HoldResponse>();
        Assert.Equal(1, extended.ExtensionsRemaining);

        Assert.Equal(HttpStatusCode.NoContent, (await customer.DeleteAsync($"/api/v1/holds/{hold.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await customer.DeleteAsync($"/api/v1/holds/{hold.Id}")).StatusCode); // idempotent
        Assert.Equal("Released", (await (await customer.GetAsync($"/api/v1/holds/{hold.Id}")).ReadAsync<HoldResponse>()).Status);
    }

    [Fact]
    public async Task Holds_and_orders_of_other_customers_are_404()
    {
        var evt = await factory.CreateEventAsync();
        var (owner, _, _) = await factory.CreateApiUserAsync();
        var (intruder, _, _) = await factory.CreateApiUserAsync();
        var hold = await (await owner.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();

        Assert.Equal(HttpStatusCode.NotFound, (await intruder.GetAsync($"/api/v1/holds/{hold.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.DeleteAsync($"/api/v1/holds/{hold.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.CheckoutAsync(hold.Id, "steal")).StatusCode);

        var order = await (await owner.CheckoutAsync(hold.Id, "mine")).ReadAsync<OrderResponse>();
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.GetAsync($"/api/v1/orders/{order.Id}")).StatusCode);
        Assert.Empty(await (await intruder.GetAsync("/api/v1/orders")).ReadAsync<List<OrderResponse>>());
    }
}

/// <summary>Tests that move the clock get their own app instance, so they cannot disturb other tests.</summary>
public sealed class HoldExpiryApiTests : IAsyncLifetime
{
    private readonly TicketForgeFactory _factory = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task An_expired_hold_cannot_be_extended_or_bought_and_its_seats_return()
    {
        var evt = await _factory.CreateEventAsync();
        var (customer, _, _) = await _factory.CreateApiUserAsync();
        var (other, _, _) = await _factory.CreateApiUserAsync();
        var hold = await (await customer.HoldAsync(evt, "A1")).ReadAsync<HoldResponse>();

        _factory.Time.Advance(TimeSpan.FromMinutes(10));

        var extend = await customer.PostAsync($"/api/v1/holds/{hold.Id}/extend", null);
        await extend.AssertStatusAsync(HttpStatusCode.Gone);
        Assert.Equal("hold.expired", (await extend.ReadProblemAsync()).Code);
        await (await customer.CheckoutAsync(hold.Id, "late")).AssertStatusAsync(HttpStatusCode.Gone);

        await (await other.HoldAsync(evt, "A1")).AssertStatusAsync(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Sales_close_when_the_event_starts()
    {
        var evt = await _factory.CreateEventAsync(startsIn: TimeSpan.FromMinutes(30));
        var (customer, _, _) = await _factory.CreateApiUserAsync();

        _factory.Time.Advance(TimeSpan.FromMinutes(30));

        var response = await customer.HoldAsync(evt, "A1");
        await response.AssertStatusAsync(HttpStatusCode.Conflict);
        Assert.Equal("event.sales_closed", (await response.ReadProblemAsync()).Code);
    }
}
