using Microsoft.EntityFrameworkCore;
using TicketForge.Application.Events;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application.Tests;

public sealed class ReservationServiceTests : IAsyncLifetime
{
    private TestDatabase _db = default!;
    private Guid _eventId;

    public async Task InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        _eventId = await _db.CreateEventAsync(seatsPerRow: 6, rows: 2);
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private async Task<Result<Common.HoldDto>> HoldAsync(string userId, params string[] labels)
    {
        var ids = await _db.SeatIdsAsync(_eventId, labels);
        return await _db.ReserveAsync(r => r.HoldSeatsAsync(userId, _eventId, ids));
    }

    [Fact]
    public async Task Holding_seats_reserves_them_and_notifies_listeners()
    {
        var result = await HoldAsync("user-1", "A2", "A1");

        Assert.True(result.IsSuccess, result.Error?.Message);
        var hold = result.Value;
        Assert.Equal(HoldStatus.Active, hold.Status);
        Assert.Equal(_db.Now.AddMinutes(10), hold.ExpiresAtUtc);
        Assert.Equal(2, hold.ExtensionsRemaining);
        Assert.Equal(["A1", "A2"], hold.Seats.Select(s => s.Label).ToArray());
        Assert.Equal("R200.00", hold.Total.ToString());
        Assert.Equal("Jazz Night", hold.EventName);

        var seat = await _db.SeatAsync(_eventId, "A1");
        Assert.Equal((SeatStatus.Held, hold.Id), (seat.Status, seat.HoldId!.Value));

        var notification = Assert.Single(_db.Notifier.Published);
        Assert.Equal(_eventId, notification.EventId);
        Assert.Equal(["A1", "A2"], notification.Seats.Select(s => s.Label).Order().ToArray());
        Assert.All(notification.Seats, s => Assert.Equal(SeatStatus.Held, s.Status));
    }

    [Fact]
    public async Task Holding_requires_seats()
    {
        Assert.Equal("hold.no_seats", (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, null))).Error!.Code);
        Assert.Equal("hold.no_seats", (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, []))).Error!.Code);
    }

    [Fact]
    public async Task Holding_enforces_the_seat_limit_before_touching_the_database()
    {
        var ids = Enumerable.Range(0, _db.Policy.MaxSeatsPerHold + 1).Select(_ => Guid.NewGuid()).ToArray();

        var result = await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", Guid.NewGuid(), ids));

        Assert.Equal("hold.too_many_seats", result.Error!.Code);
    }

    [Fact]
    public async Task Holding_rejects_duplicate_unknown_and_foreign_seats()
    {
        var a1 = (await _db.SeatIdsAsync(_eventId, "A1"))[0];
        var otherEvent = await _db.CreateEventAsync("Other Show");
        var foreign = (await _db.SeatIdsAsync(otherEvent, "A1"))[0];

        Assert.Equal("hold.duplicate_seats", (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, [a1, a1]))).Error!.Code);
        Assert.Equal("hold.unknown_seats", (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, [a1, Guid.NewGuid()]))).Error!.Code);
        Assert.Equal("hold.unknown_seats", (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, [a1, foreign]))).Error!.Code);
        Assert.Empty(_db.Notifier.Published);
    }

    [Fact]
    public async Task Holding_for_an_unknown_event_is_not_found()
    {
        var result = await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", Guid.NewGuid(), [Guid.NewGuid()]));
        Assert.Equal(EventErrors.NotFound, result.Error);
    }

    [Fact]
    public async Task Seats_held_by_someone_else_cannot_be_held()
    {
        await HoldAsync("user-1", "A1");

        var result = await HoldAsync("user-2", "A1", "A2");

        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
        Assert.Equal("hold.seats_unavailable", result.Error.Code);
        Assert.Equal(SeatStatus.Available, (await _db.SeatAsync(_eventId, "A2")).Status);
    }

    [Fact]
    public async Task A_customer_can_have_only_one_active_hold_per_event()
    {
        await HoldAsync("user-1", "A1");

        Assert.Equal(HoldErrors.ActiveHoldExists, (await HoldAsync("user-1", "B1")).Error);

        // ...but may hold seats for a different event.
        var other = await _db.CreateEventAsync("Other Show");
        var ids = await _db.SeatIdsAsync(other, "A1");
        Assert.True((await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", other, ids))).IsSuccess);
    }

    [Fact]
    public async Task After_a_hold_lapses_the_customer_can_hold_again_even_the_same_seats()
    {
        var first = (await HoldAsync("user-1", "A1", "A2")).Value;
        _db.Time.Advance(TimeSpan.FromMinutes(10));

        var second = await HoldAsync("user-1", "A2", "A3");

        Assert.True(second.IsSuccess, second.Error?.Message);
        Assert.Equal(HoldStatus.Expired, (await _db.HoldAsync(first.Id)).Status);
        Assert.Equal(SeatStatus.Available, (await _db.SeatAsync(_eventId, "A1")).Status);
        Assert.Equal(second.Value.Id, (await _db.SeatAsync(_eventId, "A2")).HoldId);
    }

    [Fact]
    public async Task Seats_of_another_customers_lapsed_hold_can_be_taken()
    {
        var first = (await HoldAsync("user-1", "A1")).Value;
        _db.Time.Advance(TimeSpan.FromMinutes(10));

        var second = await HoldAsync("user-2", "A1");

        Assert.True(second.IsSuccess);
        Assert.Equal(second.Value.Id, (await _db.SeatAsync(_eventId, "A1")).HoldId);

        // The stale hold is still recorded as active until swept; sweeping must not touch the seat.
        Assert.Equal(1, await _db.ReserveAsync(r => r.ExpireLapsedHoldsAsync()));
        Assert.Equal(HoldStatus.Expired, (await _db.HoldAsync(first.Id)).Status);
        Assert.Equal(second.Value.Id, (await _db.SeatAsync(_eventId, "A1")).HoldId);
    }

    [Fact]
    public async Task Holds_are_refused_once_sales_close()
    {
        var soon = await _db.CreateEventAsync("Starting Soon", startsIn: TimeSpan.FromMinutes(5));
        var ids = await _db.SeatIdsAsync(soon, "A1");
        _db.Time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(HoldErrors.SalesClosed, (await _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", soon, ids))).Error);
        Assert.Equal(HoldErrors.SalesClosed, (await _db.ReserveAsync(r => r.HoldBestAvailableAsync("user-1", soon, 1, null))).Error);
    }

    [Fact]
    public async Task Extending_restarts_the_clock_until_the_limit()
    {
        var hold = (await HoldAsync("user-1", "A1")).Value;

        _db.Time.Advance(TimeSpan.FromMinutes(8));
        var once = await _db.ReserveAsync(r => r.ExtendAsync("user-1", hold.Id));
        Assert.Equal((_db.Now.AddMinutes(10), 1), (once.Value.ExpiresAtUtc, once.Value.ExtensionsRemaining));
        Assert.Equal(_db.Now.AddMinutes(10), (await _db.SeatAsync(_eventId, "A1")).HeldUntilUtc);

        Assert.True((await _db.ReserveAsync(r => r.ExtendAsync("user-1", hold.Id))).IsSuccess);
        var third = await _db.ReserveAsync(r => r.ExtendAsync("user-1", hold.Id));
        Assert.Equal("hold.extension_limit", third.Error!.Code);
    }

    [Fact]
    public async Task Extending_a_lapsed_hold_expires_it_and_frees_the_seats()
    {
        var hold = (await HoldAsync("user-1", "A1")).Value;
        _db.Time.Advance(TimeSpan.FromMinutes(10));

        var result = await _db.ReserveAsync(r => r.ExtendAsync("user-1", hold.Id));

        Assert.Equal(HoldErrors.Expired, result.Error);
        Assert.Equal(ErrorType.Gone, result.Error!.Type);
        Assert.Equal(HoldStatus.Expired, (await _db.HoldAsync(hold.Id)).Status);
        Assert.Equal(SeatStatus.Available, (await _db.SeatAsync(_eventId, "A1")).Status);
        Assert.Contains(_db.Notifier.AllChanges, c => c.Label == "A1" && c.Status == SeatStatus.Available);
    }

    [Fact]
    public async Task Releasing_frees_the_seats_and_is_idempotent()
    {
        var hold = (await HoldAsync("user-1", "A1", "A2")).Value;

        Assert.True((await _db.ReserveAsync(r => r.ReleaseAsync("user-1", hold.Id))).IsSuccess);
        Assert.True((await _db.ReserveAsync(r => r.ReleaseAsync("user-1", hold.Id))).IsSuccess);

        Assert.Equal(HoldStatus.Released, (await _db.HoldAsync(hold.Id)).Status);
        Assert.All(await _db.SeatsAsync(_eventId), s => Assert.Equal(SeatStatus.Available, s.Status));
        Assert.Equal(2, _db.Notifier.AllChanges.Count(c => c.Status == SeatStatus.Available));
    }

    [Fact]
    public async Task Releasing_a_lapsed_hold_succeeds_and_expires_it()
    {
        var hold = (await HoldAsync("user-1", "A1")).Value;
        _db.Time.Advance(TimeSpan.FromMinutes(11));

        Assert.True((await _db.ReserveAsync(r => r.ReleaseAsync("user-1", hold.Id))).IsSuccess);
        Assert.Equal(HoldStatus.Expired, (await _db.HoldAsync(hold.Id)).Status);
    }

    [Fact]
    public async Task A_purchased_hold_cannot_be_released()
    {
        var hold = (await HoldAsync("user-1", "A1")).Value;
        await _db.CheckoutAsync(c => c.CheckoutAsync("user-1", hold.Id, "key-1"));

        Assert.Equal(HoldErrors.AlreadyCompleted, (await _db.ReserveAsync(r => r.ReleaseAsync("user-1", hold.Id))).Error);
        Assert.Equal(SeatStatus.Sold, (await _db.SeatAsync(_eventId, "A1")).Status);
    }

    [Fact]
    public async Task Other_customers_holds_are_invisible()
    {
        var hold = (await HoldAsync("user-1", "A1")).Value;

        Assert.Equal(HoldErrors.NotFound, (await _db.ReserveAsync(r => r.GetAsync("user-2", hold.Id))).Error);
        Assert.Equal(HoldErrors.NotFound, (await _db.ReserveAsync(r => r.ExtendAsync("user-2", hold.Id))).Error);
        Assert.Equal(HoldErrors.NotFound, (await _db.ReserveAsync(r => r.ReleaseAsync("user-2", hold.Id))).Error);
        Assert.Null(await _db.ReserveAsync(r => r.GetActiveForEventAsync("user-2", _eventId)));
        Assert.Equal(HoldStatus.Active, (await _db.HoldAsync(hold.Id)).Status);
    }

    [Fact]
    public async Task Active_hold_lookup_ignores_lapsed_holds()
    {
        var hold = (await HoldAsync("user-1", "A1")).Value;

        Assert.Equal(hold.Id, (await _db.ReserveAsync(r => r.GetActiveForEventAsync("user-1", _eventId)))!.Id);
        _db.Time.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(await _db.ReserveAsync(r => r.GetActiveForEventAsync("user-1", _eventId)));

        // Reading a lapsed hold reports it as expired even before the sweeper runs.
        Assert.Equal(HoldStatus.Expired, (await _db.ReserveAsync(r => r.GetAsync("user-1", hold.Id))).Value.Status);
    }

    [Fact]
    public async Task Best_available_holds_the_front_centre_block()
    {
        var result = await _db.ReserveAsync(r => r.HoldBestAvailableAsync("user-1", _eventId, 2, null));

        Assert.Equal(["A3", "A4"], result.Value.Seats.Select(s => s.Label).ToArray());
    }

    [Fact]
    public async Task Best_available_skips_taken_seats()
    {
        await HoldAsync("user-1", "A3", "A4");

        var result = await _db.ReserveAsync(r => r.HoldBestAvailableAsync("user-2", _eventId, 2, "standard"));

        Assert.Equal(["A1", "A2"], result.Value.Seats.Select(s => s.Label).ToArray());
    }

    [Fact]
    public async Task Best_available_validates_input()
    {
        Assert.Equal("best_available.invalid_quantity", (await _db.ReserveAsync(r => r.HoldBestAvailableAsync("user-1", _eventId, 0, null))).Error!.Code);
        Assert.Equal("best_available.unknown_tier", (await _db.ReserveAsync(r => r.HoldBestAvailableAsync("user-1", _eventId, 1, "VIP"))).Error!.Code);
        Assert.Equal(EventErrors.NotFound, (await _db.ReserveAsync(r => r.HoldBestAvailableAsync("user-1", Guid.NewGuid(), 1, null))).Error);
    }

    [Fact]
    public async Task Sweeper_expires_only_lapsed_holds_and_notifies()
    {
        var early = (await HoldAsync("user-1", "A1")).Value;
        _db.Time.Advance(TimeSpan.FromMinutes(5));
        var late = (await HoldAsync("user-2", "B1")).Value;
        _db.Time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(1, await _db.ReserveAsync(r => r.ExpireLapsedHoldsAsync()));
        Assert.Equal(0, await _db.ReserveAsync(r => r.ExpireLapsedHoldsAsync()));

        Assert.Equal(HoldStatus.Expired, (await _db.HoldAsync(early.Id)).Status);
        Assert.Equal(HoldStatus.Active, (await _db.HoldAsync(late.Id)).Status);
        Assert.Contains(_db.Notifier.Published, n => n.Seats.Any(c => c.Label == "A1" && c.Status == SeatStatus.Available));
    }

    [Fact]
    public async Task Sweeper_respects_the_batch_size()
    {
        await HoldAsync("user-1", "A1");
        await HoldAsync("user-2", "A2");
        await HoldAsync("user-3", "A3");
        _db.Time.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(2, await _db.ReserveAsync(r => r.ExpireLapsedHoldsAsync(batchSize: 2)));
        Assert.Equal(1, await _db.ReserveAsync(r => r.ExpireLapsedHoldsAsync(batchSize: 2)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _db.ReserveAsync(r => r.ExpireLapsedHoldsAsync(batchSize: 0)));
    }

    [Fact]
    public async Task Concurrent_requests_for_the_same_seat_produce_exactly_one_hold()
    {
        var seat = await _db.SeatIdsAsync(_eventId, "A1");
        var users = new[] { "user-1", "user-2", "user-3", "user-4", "user-5" };

        var results = await Task.WhenAll(users.Select(u =>
            Task.Run(() => _db.ReserveAsync(r => r.HoldSeatsAsync(u, _eventId, seat)))));

        Assert.Single(results, r => r.IsSuccess);
        Assert.All(results.Where(r => r.IsFailure), r => Assert.Equal(ErrorType.Conflict, r.Error!.Type));

        var activeHolds = await _db.WithContextAsync(ctx => ctx.Holds.CountAsync(h => h.Status == HoldStatus.Active));
        Assert.Equal(1, activeHolds);
        var winner = results.Single(r => r.IsSuccess).Value;
        Assert.Equal(winner.Id, (await _db.SeatAsync(_eventId, "A1")).HoldId);
    }

    [Fact]
    public async Task Concurrent_double_submit_by_one_customer_produces_one_hold()
    {
        var a1 = await _db.SeatIdsAsync(_eventId, "A1");
        var b1 = await _db.SeatIdsAsync(_eventId, "B1");

        var results = await Task.WhenAll(
            Task.Run(() => _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, a1))),
            Task.Run(() => _db.ReserveAsync(r => r.HoldSeatsAsync("user-1", _eventId, b1))));

        Assert.Single(results, r => r.IsSuccess);
        Assert.Equal(HoldErrors.ActiveHoldExists, results.Single(r => r.IsFailure).Error);
        Assert.Equal(1, await _db.WithContextAsync(ctx => ctx.Holds.CountAsync(h => h.UserId == "user-1" && h.Status == HoldStatus.Active)));
    }
}
