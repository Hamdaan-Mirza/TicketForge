using TicketForge.Domain.Events;
using static TicketForge.Domain.Tests.TestData;

namespace TicketForge.Domain.Tests;

public class SeatTests
{
    [Theory]
    [InlineData(0, "A")]
    [InlineData(1, "B")]
    [InlineData(25, "Z")]
    public void RowLabel_maps_indexes_to_letters(int index, string expected) =>
        Assert.Equal(expected, Seat.RowLabel(index));

    [Theory]
    [InlineData(-1)]
    [InlineData(26)]
    public void RowLabel_rejects_out_of_range_indexes(int index) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Seat.RowLabel(index));

    [Fact]
    public void Label_and_price_are_derived()
    {
        var seat = CreateEvent().Seat("C7");

        Assert.Equal("C", seat.Row);
        Assert.Equal(7, seat.Number);
        Assert.Equal(2, seat.RowIndex);
        Assert.Equal("R450.00", seat.Price.ToString());
    }

    [Fact]
    public void A_held_seat_becomes_available_once_the_hold_lapses()
    {
        var evt = CreateEvent();
        PlaceHold(evt, "user-1", Now, "A1");
        var seat = evt.Seat("A1");

        Assert.Equal(SeatStatus.Held, seat.StatusAt(Now));
        Assert.Equal(SeatStatus.Held, seat.StatusAt(Now.AddMinutes(10).AddTicks(-1)));
        Assert.Equal(SeatStatus.Available, seat.StatusAt(Now.AddMinutes(10)));
        Assert.True(seat.IsAvailableAt(Now.AddMinutes(11)));

        // The stored state is unchanged until the hold is expired explicitly.
        Assert.Equal(SeatStatus.Held, seat.Status);
    }

    [Fact]
    public void Every_state_change_rotates_the_concurrency_token()
    {
        var evt = CreateEvent();
        var seat = evt.Seat("A1");
        var original = seat.Version;

        var hold = PlaceHold(evt, "user-1", Now, "A1");
        var afterHold = seat.Version;
        hold.Release(evt.Seats, Now);

        Assert.NotEqual(original, afterHold);
        Assert.NotEqual(afterHold, seat.Version);
    }
}
