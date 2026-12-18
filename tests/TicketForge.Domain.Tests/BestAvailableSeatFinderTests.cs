using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using static TicketForge.Domain.Tests.TestData;

namespace TicketForge.Domain.Tests;

public class BestAvailableSeatFinderTests
{
    private const int Max = 8;

    private static string[] Labels(Result<IReadOnlyList<Seat>> result)
    {
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value.Select(s => s.Label).ToArray();
    }

    [Fact]
    public void Picks_the_centre_of_the_front_row()
    {
        var evt = CreateEvent(seatsPerRow: 10);

        Assert.Equal(["A5", "A6"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 2, null, Now, Max)));
        Assert.Equal(["A4", "A5", "A6", "A7"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 4, null, Now, Max)));
    }

    [Fact]
    public void Breaks_ties_towards_the_lower_seat_number()
    {
        var evt = CreateEvent(seatsPerRow: 10);

        // A single seat: A5 and A6 are equally central.
        Assert.Equal(["A5"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 1, null, Now, Max)));
    }

    [Fact]
    public void Works_around_unavailable_seats()
    {
        var evt = CreateEvent(seatsPerRow: 10);
        PlaceHold(evt, "someone", Now, "A5", "A6");

        // Best remaining block of two in row A is either A3-A4 or A7-A8 (equal distance) → lower wins.
        Assert.Equal(["A3", "A4"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 2, null, Now, Max)));
    }

    [Fact]
    public void Moves_back_a_row_when_the_front_row_has_no_block()
    {
        var evt = CreateEvent(seatsPerRow: 4);
        PlaceHold(evt, "someone", Now, "A2", "A3");

        Assert.Equal(["B2", "B3"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 2, null, Now, Max)));
    }

    [Fact]
    public void Filters_by_tier_ignoring_case()
    {
        var evt = CreateEvent(seatsPerRow: 10);

        Assert.Equal(["C5", "C6"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 2, "standard", Now, Max)));
    }

    [Fact]
    public void Treats_lapsed_holds_as_free()
    {
        var evt = CreateEvent(seatsPerRow: 2);
        PlaceHold(evt, "someone", Now, "A1", "A2");

        Assert.Equal(["B1", "B2"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 2, null, Now, Max)));
        Assert.Equal(["A1", "A2"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 2, null, Now.AddMinutes(10), Max)));
    }

    [Fact]
    public void Requires_seats_to_be_adjacent()
    {
        var evt = CreateEvent(seatsPerRow: 3, tiers: [new PriceTierSpec("Only", 1, 100)]);
        PlaceHold(evt, "someone", Now, "A2");

        var result = BestAvailableSeatFinder.Find(evt, evt.Seats, 2, null, Now, Max);

        Assert.Equal("best_available.none", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
    }

    [Fact]
    public void Reports_when_a_tier_has_no_block()
    {
        var evt = CreateEvent(seatsPerRow: 2);
        var premium = evt.Seats.Where(s => s.TierName == "Premium").Select(s => s.Label).ToArray();
        PlaceHold(evt, "someone", Now, premium);

        var result = BestAvailableSeatFinder.Find(evt, evt.Seats, 1, "Premium", Now, Max);

        Assert.Contains("in Premium", result.Error!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(Max + 1)]
    public void Rejects_invalid_quantities(int quantity)
    {
        var evt = CreateEvent();
        Assert.Equal("best_available.invalid_quantity", BestAvailableSeatFinder.Find(evt, evt.Seats, quantity, null, Now, Max).Error!.Code);
    }

    [Fact]
    public void Rejects_quantities_wider_than_a_row()
    {
        var evt = CreateEvent(seatsPerRow: 3);
        Assert.Equal("best_available.quantity_exceeds_row", BestAvailableSeatFinder.Find(evt, evt.Seats, 4, null, Now, Max).Error!.Code);
    }

    [Fact]
    public void Rejects_unknown_tiers()
    {
        var evt = CreateEvent();
        Assert.Equal("best_available.unknown_tier", BestAvailableSeatFinder.Find(evt, evt.Seats, 2, "Balcony", Now, Max).Error!.Code);
    }

    [Fact]
    public void Blank_tier_means_any_tier()
    {
        var evt = CreateEvent();
        Assert.Equal(["A5", "A6"], Labels(BestAvailableSeatFinder.Find(evt, evt.Seats, 2, "  ", Now, Max)));
    }

    [Fact]
    public void Ignores_seats_from_other_events()
    {
        var evt = CreateEvent(seatsPerRow: 2, tiers: [new PriceTierSpec("Only", 1, 100)]);
        var other = CreateEvent(seatsPerRow: 2, tiers: [new PriceTierSpec("Only", 1, 100)]);
        PlaceHold(evt, "someone", Now, "A1", "A2");

        var result = BestAvailableSeatFinder.Find(evt, evt.Seats.Concat(other.Seats), 1, null, Now, Max);

        Assert.Equal("best_available.none", result.Error!.Code);
    }
}
