using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;
using static TicketForge.Domain.Tests.TestData;

namespace TicketForge.Domain.Tests;

public class HoldTests
{
    [Fact]
    public void Place_holds_every_seat_until_the_expiry()
    {
        var evt = CreateEvent();

        var hold = PlaceHold(evt, "user-1", Now, "A1", "A2");

        Assert.Equal(HoldStatus.Active, hold.Status);
        Assert.Equal(Now.AddMinutes(10), hold.ExpiresAtUtc);
        Assert.Equal(Now, hold.CreatedAtUtc);
        Assert.Equal("user-1", hold.UserId);
        Assert.Equal(evt.Id, hold.EventId);
        Assert.Equal(evt.Seats("A1", "A2").Select(s => s.Id), hold.SeatIds);
        Assert.All(evt.Seats("A1", "A2"), s =>
        {
            Assert.Equal(SeatStatus.Held, s.Status);
            Assert.Equal(hold.Id, s.HoldId);
            Assert.Equal(hold.ExpiresAtUtc, s.HeldUntilUtc);
        });
        Assert.True(hold.IsActiveAt(Now));
        Assert.Equal(2, hold.ExtensionsRemaining(Policy));
    }

    [Fact]
    public void Place_caps_the_expiry_at_the_event_start()
    {
        var evt = CreateEvent(startsAt: Now.AddMinutes(3));

        var hold = PlaceHold(evt, "user-1", Now, "A1");

        Assert.Equal(evt.StartsAtUtc, hold.ExpiresAtUtc);
    }

    [Fact]
    public void Place_fails_once_sales_have_closed()
    {
        var evt = CreateEvent(startsAt: Now.AddHours(1));

        var result = Hold.Place(evt, "user-1", evt.Seats("A1"), Now.AddHours(1), Policy);

        Assert.Equal(HoldErrors.SalesClosed, result.Error);
    }

    [Fact]
    public void Place_requires_at_least_one_seat()
    {
        var evt = CreateEvent();
        Assert.Equal("hold.no_seats", Hold.Place(evt, "user-1", [], Now, Policy).Error!.Code);
    }

    [Fact]
    public void Place_enforces_the_maximum_number_of_seats()
    {
        var evt = CreateEvent();
        var seats = evt.Seats.Where(s => s.Row == "A").Take(Policy.MaxSeatsPerHold + 1).ToList();

        var result = Hold.Place(evt, "user-1", seats, Now, Policy);

        Assert.Equal("hold.too_many_seats", result.Error!.Code);
        Assert.All(seats, s => Assert.Equal(SeatStatus.Available, s.Status)); // nothing was changed
    }

    [Fact]
    public void Place_allows_exactly_the_maximum_number_of_seats()
    {
        var evt = CreateEvent();
        var seats = evt.Seats.Where(s => s.Row == "A").Take(Policy.MaxSeatsPerHold).ToList();

        Assert.True(Hold.Place(evt, "user-1", seats, Now, Policy).IsSuccess);
    }

    [Fact]
    public void Place_rejects_duplicate_seats()
    {
        var evt = CreateEvent();
        var seat = evt.Seat("A1");

        Assert.Equal("hold.duplicate_seats", Hold.Place(evt, "user-1", [seat, seat], Now, Policy).Error!.Code);
    }

    [Fact]
    public void Place_rejects_seats_from_another_event()
    {
        var evt = CreateEvent();
        var other = CreateEvent();

        var result = Hold.Place(evt, "user-1", [evt.Seat("A1"), other.Seat("A2")], Now, Policy);

        Assert.Equal("hold.wrong_event", result.Error!.Code);
    }

    [Fact]
    public void Place_reports_every_unavailable_seat_and_changes_nothing()
    {
        var evt = CreateEvent();
        PlaceHold(evt, "user-1", Now, "A2", "A3");

        var result = Hold.Place(evt, "user-2", evt.Seats("A3", "A1", "A2"), Now, Policy);

        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
        Assert.Equal("Seats A2, A3 are no longer available.", result.Error.Message);
        Assert.Equal(SeatStatus.Available, evt.Seat("A1").Status);
    }

    [Fact]
    public void Place_uses_singular_wording_for_one_unavailable_seat()
    {
        var evt = CreateEvent();
        PlaceHold(evt, "user-1", Now, "A2");

        Assert.Equal("Seat A2 is no longer available.", Hold.Place(evt, "user-2", evt.Seats("A2"), Now, Policy).Error!.Message);
    }

    [Fact]
    public void Seats_of_a_lapsed_hold_can_be_held_by_someone_else()
    {
        var evt = CreateEvent();
        var first = PlaceHold(evt, "user-1", Now, "A1");
        var later = Now.AddMinutes(10);

        var second = PlaceHold(evt, "user-2", later, "A1");

        Assert.Equal(second.Id, evt.Seat("A1").HoldId);

        // Expiring the first hold must not free the seat now owned by the second.
        var freed = first.Expire(evt.Seats, later);
        Assert.Empty(freed);
        Assert.True(evt.Seat("A1").IsHeldBy(second.Id));
        Assert.Equal(HoldStatus.Expired, first.Status);
    }

    [Fact]
    public void Sold_seats_are_never_available()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");
        Orders.Order.Place(evt, hold, evt.Seats("A1"), "key-1", Now);

        Assert.Equal(ErrorType.Conflict, Hold.Place(evt, "user-2", evt.Seats("A1"), Now.AddDays(1), Policy).Error!.Type);
    }

    [Fact]
    public void Extend_restarts_the_clock_and_counts_extensions()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1", "A2");
        var versionBefore = hold.Version;
        var later = Now.AddMinutes(8);

        var result = hold.Extend(evt, evt.Seats, later, Policy);

        Assert.True(result.IsSuccess);
        Assert.Equal(later.AddMinutes(10), hold.ExpiresAtUtc);
        Assert.Equal(1, hold.ExtensionCount);
        Assert.Equal(1, hold.ExtensionsRemaining(Policy));
        Assert.NotEqual(versionBefore, hold.Version);
        Assert.All(evt.Seats("A1", "A2"), s => Assert.Equal(hold.ExpiresAtUtc, s.HeldUntilUtc));
    }

    [Fact]
    public void Extend_is_limited_by_the_policy()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        Assert.True(hold.Extend(evt, evt.Seats, Now.AddMinutes(1), Policy).IsSuccess);
        Assert.True(hold.Extend(evt, evt.Seats, Now.AddMinutes(2), Policy).IsSuccess);
        var third = hold.Extend(evt, evt.Seats, Now.AddMinutes(3), Policy);

        Assert.Equal("hold.extension_limit", third.Error!.Code);
        Assert.Equal(0, hold.ExtensionsRemaining(Policy));
        Assert.Equal(Now.AddMinutes(12), hold.ExpiresAtUtc);
    }

    [Fact]
    public void Extend_never_goes_past_the_event_start()
    {
        var evt = CreateEvent(startsAt: Now.AddMinutes(15));
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        hold.Extend(evt, evt.Seats, Now.AddMinutes(9), Policy);

        Assert.Equal(evt.StartsAtUtc, hold.ExpiresAtUtc);
    }

    [Fact]
    public void Extend_fails_for_lapsed_released_or_completed_holds()
    {
        var evt = CreateEvent();

        var lapsed = PlaceHold(evt, "user-1", Now, "A1");
        Assert.Equal(HoldErrors.Expired, lapsed.Extend(evt, evt.Seats, Now.AddMinutes(10), Policy).Error);

        var released = PlaceHold(evt, "user-2", Now, "B1");
        released.Release(evt.Seats, Now);
        Assert.Equal(HoldErrors.Released, released.Extend(evt, evt.Seats, Now, Policy).Error);

        var completed = PlaceHold(evt, "user-3", Now, "C1");
        Orders.Order.Place(evt, completed, evt.Seats("C1"), "key", Now);
        Assert.Equal(HoldErrors.AlreadyCompleted, completed.Extend(evt, evt.Seats, Now, Policy).Error);
    }

    [Fact]
    public void Release_frees_the_seats()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1", "A2");

        var result = hold.Release(evt.Seats, Now.AddMinutes(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(HoldStatus.Released, hold.Status);
        Assert.All(evt.Seats("A1", "A2"), s =>
        {
            Assert.Equal(SeatStatus.Available, s.Status);
            Assert.Null(s.HoldId);
            Assert.Null(s.HeldUntilUtc);
        });
    }

    [Fact]
    public void Release_twice_reports_that_the_hold_was_released()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");
        hold.Release(evt.Seats, Now);

        Assert.Equal(HoldErrors.Released, hold.Release(evt.Seats, Now).Error);
    }

    [Fact]
    public void Release_of_a_lapsed_hold_reports_expiry()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        Assert.Equal(HoldErrors.Expired, hold.Release(evt.Seats, Now.AddMinutes(11)).Error);
    }

    [Fact]
    public void Expire_frees_seats_of_a_lapsed_hold()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1", "A2");

        var freed = hold.Expire(evt.Seats, Now.AddMinutes(10));

        Assert.Equal(2, freed.Count);
        Assert.Equal(HoldStatus.Expired, hold.Status);
        Assert.All(evt.Seats("A1", "A2"), s => Assert.Equal(SeatStatus.Available, s.Status));
    }

    [Fact]
    public void Expire_refuses_an_active_hold()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        Assert.Throws<InvalidOperationException>(() => hold.Expire(evt.Seats, Now.AddMinutes(9)));
    }

    [Fact]
    public void HasLapsedAt_is_true_only_for_active_holds_past_expiry()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        Assert.False(hold.HasLapsedAt(Now));
        Assert.True(hold.HasLapsedAt(Now.AddMinutes(10)));
        hold.Expire(evt.Seats, Now.AddMinutes(10));
        Assert.False(hold.HasLapsedAt(Now.AddMinutes(20)));
    }

    [Fact]
    public void Policy_validation_rejects_nonsense()
    {
        Assert.Throws<InvalidOperationException>(() => new HoldPolicy { Duration = TimeSpan.Zero }.Validate());
        Assert.Throws<InvalidOperationException>(() => new HoldPolicy { MaxSeatsPerHold = 0 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new HoldPolicy { MaxExtensions = -1 }.Validate());
        HoldPolicy.Default.Validate();
    }

    [Fact]
    public void Default_policy_allows_ten_extensions_for_wcag_timing_adjustable() =>
        Assert.Equal(10, HoldPolicy.Default.MaxExtensions);
}
