using Microsoft.EntityFrameworkCore;
using TicketForge.Application.Common;
using TicketForge.Application.Orders;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Orders;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application.Tests;

public sealed class CheckoutAndOrderTests : IAsyncLifetime
{
    private TestDatabase _db = default!;
    private Guid _eventId;

    public async Task InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        _eventId = await _db.CreateEventAsync(seatsPerRow: 6, rows: 2);
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private async Task<HoldDto> HoldAsync(string userId, params string[] labels)
    {
        var ids = await _db.SeatIdsAsync(_eventId, labels);
        var result = await _db.ReserveAsync(r => r.HoldSeatsAsync(userId, _eventId, ids));
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value;
    }

    private Task<Result<CheckoutResult>> CheckoutAsync(string userId, Guid holdId, string? key) =>
        _db.CheckoutAsync(c => c.CheckoutAsync(userId, holdId, key));

    private Task<int> OrderCountAsync() => _db.WithContextAsync(ctx => ctx.Orders.CountAsync());

    [Fact]
    public async Task Checkout_sells_the_seats_and_issues_tickets()
    {
        var hold = await HoldAsync("user-1", "B2", "A1");

        var result = await CheckoutAsync("user-1", hold.Id, "key-1");

        Assert.True(result.IsSuccess, result.Error?.Message);
        var (order, replayed) = result.Value;
        Assert.False(replayed);
        Assert.Equal(("Jazz Night", "Main Hall", "R200.00"), (order.EventName, order.Venue, order.Total.ToString()));
        Assert.Equal(["A1", "B2"], order.Tickets.Select(t => t.Seat).ToArray());
        Assert.All(order.Tickets, t => Assert.StartsWith("TF-", t.Code, StringComparison.Ordinal));
        Assert.Equal(_db.Now, order.CreatedAtUtc);

        Assert.Equal(HoldStatus.Completed, (await _db.HoldAsync(hold.Id)).Status);
        Assert.Equal(SeatStatus.Sold, (await _db.SeatAsync(_eventId, "A1")).Status);
        Assert.Equal(SeatStatus.Sold, (await _db.SeatAsync(_eventId, "B2")).Status);
        Assert.Equal(2, _db.Notifier.AllChanges.Count(c => c.Status == SeatStatus.Sold));
    }

    [Fact]
    public async Task Retrying_with_the_same_key_returns_the_original_order()
    {
        var hold = await HoldAsync("user-1", "A1");
        var first = (await CheckoutAsync("user-1", hold.Id, "key-1")).Value;

        var retry = await CheckoutAsync("user-1", hold.Id, "key-1");

        Assert.True(retry.Value.Replayed);
        Assert.Equal(first.Order.Id, retry.Value.Order.Id);
        Assert.Equal(first.Order.Tickets.Select(t => t.Code), retry.Value.Order.Tickets.Select(t => t.Code));
        Assert.Equal(1, await OrderCountAsync());
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_hold_is_rejected()
    {
        var hold = await HoldAsync("user-1", "A1");
        await CheckoutAsync("user-1", hold.Id, "key-1");
        var second = await HoldAsync("user-1", "A2");

        var result = await CheckoutAsync("user-1", second.Id, "key-1");

        Assert.Equal(OrderErrors.IdempotencyKeyReused, result.Error);
        Assert.Equal(ErrorType.Unprocessable, result.Error!.Type);
        Assert.Equal(HoldStatus.Active, (await _db.HoldAsync(second.Id)).Status);
    }

    [Fact]
    public async Task Keys_are_scoped_per_customer()
    {
        var mine = await HoldAsync("user-1", "A1");
        var theirs = await HoldAsync("user-2", "A2");

        Assert.True((await CheckoutAsync("user-1", mine.Id, "same-key")).IsSuccess);
        Assert.True((await CheckoutAsync("user-2", theirs.Id, "same-key")).IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("contains space")]
    public async Task Checkout_requires_a_valid_key(string? key)
    {
        var hold = await HoldAsync("user-1", "A1");

        Assert.Equal(OrderErrors.InvalidIdempotencyKey, (await CheckoutAsync("user-1", hold.Id, key)).Error);
    }

    [Fact]
    public async Task Checkout_of_someone_elses_or_unknown_hold_is_not_found()
    {
        var hold = await HoldAsync("user-1", "A1");

        Assert.Equal(HoldErrors.NotFound, (await CheckoutAsync("user-2", hold.Id, "key-1")).Error);
        Assert.Equal(HoldErrors.NotFound, (await CheckoutAsync("user-1", Guid.NewGuid(), "key-1")).Error);
        Assert.Equal(0, await OrderCountAsync());
    }

    [Fact]
    public async Task Checkout_after_the_hold_lapses_is_gone_and_frees_the_seats()
    {
        var hold = await HoldAsync("user-1", "A1");
        _db.Time.Advance(TimeSpan.FromMinutes(10));

        var result = await CheckoutAsync("user-1", hold.Id, "key-1");

        Assert.Equal(HoldErrors.Expired, result.Error);
        Assert.Equal(HoldStatus.Expired, (await _db.HoldAsync(hold.Id)).Status);
        Assert.Equal(SeatStatus.Available, (await _db.SeatAsync(_eventId, "A1")).Status);
        Assert.Equal(0, await OrderCountAsync());
    }

    [Fact]
    public async Task Checkout_of_a_released_hold_is_a_conflict()
    {
        var hold = await HoldAsync("user-1", "A1");
        await _db.ReserveAsync(r => r.ReleaseAsync("user-1", hold.Id));

        Assert.Equal(HoldErrors.Released, (await CheckoutAsync("user-1", hold.Id, "key-1")).Error);
    }

    [Fact]
    public async Task Checking_out_a_completed_hold_with_a_new_key_is_a_conflict()
    {
        var hold = await HoldAsync("user-1", "A1");
        await CheckoutAsync("user-1", hold.Id, "key-1");

        Assert.Equal(HoldErrors.AlreadyCompleted, (await CheckoutAsync("user-1", hold.Id, "key-2")).Error);
        Assert.Equal(1, await OrderCountAsync());
    }

    [Fact]
    public async Task Concurrent_retries_with_the_same_key_create_one_order()
    {
        var hold = await HoldAsync("user-1", "A1", "A2");

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            Task.Run(() => CheckoutAsync("user-1", hold.Id, "key-1"))));

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error?.Message));
        Assert.Single(results.Select(r => r.Value.Order.Id).Distinct());
        Assert.Single(results, r => !r.Value.Replayed);
        Assert.Equal(1, await OrderCountAsync());
    }

    [Fact]
    public async Task Orders_are_listed_newest_first_and_only_for_their_owner()
    {
        var first = await HoldAsync("user-1", "A1");
        var firstOrder = (await CheckoutAsync("user-1", first.Id, "k1")).Value.Order;
        _db.Time.Advance(TimeSpan.FromMinutes(1));
        var second = await HoldAsync("user-1", "A2");
        var secondOrder = (await CheckoutAsync("user-1", second.Id, "k2")).Value.Order;
        var other = await HoldAsync("user-2", "A3");
        await CheckoutAsync("user-2", other.Id, "k3");

        var mine = await _db.WithContextAsync(ctx => new OrderQueryService(ctx).ListForUserAsync("user-1"));

        Assert.Equal([secondOrder.Id, firstOrder.Id], mine.Select(o => o.Id).ToArray());
        Assert.Empty(await _db.WithContextAsync(ctx => new OrderQueryService(ctx).ListForUserAsync("user-5")));
    }

    [Fact]
    public async Task An_order_is_only_visible_to_its_owner()
    {
        var hold = await HoldAsync("user-1", "A1");
        var order = (await CheckoutAsync("user-1", hold.Id, "k1")).Value.Order;

        var own = await _db.WithContextAsync(ctx => new OrderQueryService(ctx).GetAsync("user-1", order.Id));
        var other = await _db.WithContextAsync(ctx => new OrderQueryService(ctx).GetAsync("user-2", order.Id));
        var missing = await _db.WithContextAsync(ctx => new OrderQueryService(ctx).GetAsync("user-1", Guid.NewGuid()));

        Assert.Equal(order.Tickets.Select(t => t.Code), own.Value.Tickets.Select(t => t.Code));
        Assert.Equal(OrderErrors.NotFound, other.Error);
        Assert.Equal(OrderErrors.NotFound, missing.Error);
    }
}
