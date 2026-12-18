using System.Text.RegularExpressions;
using TicketForge.Domain.Events;
using TicketForge.Domain.Orders;
using TicketForge.Domain.Reservations;
using static TicketForge.Domain.Tests.TestData;

namespace TicketForge.Domain.Tests;

public partial class OrderTests
{
    [Fact]
    public void Place_sells_every_held_seat_and_completes_the_hold()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "C2", "A1");

        var result = Order.Place(evt, hold, evt.Seats("A1", "C2"), "checkout-1", Now.AddMinutes(5));

        Assert.True(result.IsSuccess);
        var order = result.Value;
        Assert.Equal("user-1", order.UserId);
        Assert.Equal(hold.Id, order.HoldId);
        Assert.Equal(evt.Id, order.EventId);
        Assert.Equal("checkout-1", order.IdempotencyKey);
        Assert.Equal(Now.AddMinutes(5), order.CreatedAtUtc);
        Assert.Equal(130_000, order.TotalMinor);
        Assert.Equal("R1,300.00", order.Total.ToString());
        Assert.Equal(["A1", "C2"], order.Tickets.Select(t => t.SeatLabel).ToArray()); // sorted front to back
        Assert.Equal(HoldStatus.Completed, hold.Status);
        Assert.All(evt.Seats("A1", "C2"), s => Assert.Equal(SeatStatus.Sold, s.Status));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("has space")]
    [InlineData("emoji-😀")]
    public void Place_requires_a_valid_idempotency_key(string? key)
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        var result = Order.Place(evt, hold, evt.Seats("A1"), key!, Now);

        Assert.Equal(OrderErrors.InvalidIdempotencyKey, result.Error);
        Assert.Equal(HoldStatus.Active, hold.Status);
    }

    [Fact]
    public void Idempotency_key_length_is_limited()
    {
        Assert.True(Order.IsValidIdempotencyKey(new string('a', Order.IdempotencyKeyMaxLength)));
        Assert.False(Order.IsValidIdempotencyKey(new string('a', Order.IdempotencyKeyMaxLength + 1)));
        Assert.True(Order.IsValidIdempotencyKey("ui-3f2c:retry_1.a"));
    }

    [Fact]
    public void Place_fails_for_a_lapsed_hold_without_selling()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        var result = Order.Place(evt, hold, evt.Seats("A1"), "key", Now.AddMinutes(10));

        Assert.Equal(HoldErrors.Expired, result.Error);
        Assert.Equal(SeatStatus.Held, evt.Seat("A1").Status);
    }

    [Fact]
    public void Place_fails_for_released_and_completed_holds()
    {
        var evt = CreateEvent();

        var released = PlaceHold(evt, "user-1", Now, "A1");
        released.Release(evt.Seats, Now);
        Assert.Equal(HoldErrors.Released, Order.Place(evt, released, evt.Seats("A1"), "k1", Now).Error);

        var completed = PlaceHold(evt, "user-2", Now, "A2");
        Assert.True(Order.Place(evt, completed, evt.Seats("A2"), "k2", Now).IsSuccess);
        Assert.Equal(HoldErrors.AlreadyCompleted, Order.Place(evt, completed, evt.Seats("A2"), "k3", Now).Error);
    }

    [Fact]
    public void Place_fails_when_sales_have_closed()
    {
        var evt = CreateEvent(startsAt: Now.AddMinutes(30));
        var hold = PlaceHold(evt, "user-1", Now, "A1");

        // The hold is capped at the start time, so at the start it has lapsed.
        Assert.Equal(HoldErrors.Expired, Order.Place(evt, hold, evt.Seats("A1"), "key", evt.StartsAtUtc).Error);
    }

    [Fact]
    public void Place_detects_seats_that_are_no_longer_held()
    {
        var evt = CreateEvent();
        var hold = PlaceHold(evt, "user-1", Now, "A1", "A2");

        // Only one of the two seats is supplied.
        var result = Order.Place(evt, hold, evt.Seats("A1"), "key", Now);

        Assert.Equal("order.seats_mismatch", result.Error!.Code);
        Assert.Equal(HoldStatus.Active, hold.Status);
    }

    [Fact]
    public void Place_rejects_a_hold_for_another_event()
    {
        var evt = CreateEvent();
        var other = CreateEvent();
        var hold = PlaceHold(other, "user-1", Now, "A1");

        Assert.Throws<InvalidOperationException>(() => Order.Place(evt, hold, other.Seats("A1"), "key", Now));
    }

    [Fact]
    public void Ticket_codes_are_readable_and_unique()
    {
        var codes = Enumerable.Range(0, 2_000).Select(_ => Ticket.NewCode()).ToList();

        Assert.All(codes, c => Assert.Matches(TicketCodePattern(), c));
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [GeneratedRegex("^TF-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{2}$")]
    private static partial Regex TicketCodePattern();
}
