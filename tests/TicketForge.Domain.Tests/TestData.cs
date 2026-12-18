using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;

namespace TicketForge.Domain.Tests;

internal static class TestData
{
    public static readonly DateTime Now = new(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    public static readonly HoldPolicy Policy = new()
    {
        Duration = TimeSpan.FromMinutes(10),
        MaxSeatsPerHold = 8,
        MaxExtensions = 2,
    };

    /// <summary>Two tiers: Premium rows A-B at 850.00, Standard rows C-E at 450.00, 10 seats per row.</summary>
    public static Event CreateEvent(int seatsPerRow = 10, DateTime? startsAt = null, IReadOnlyList<PriceTierSpec>? tiers = null)
    {
        var result = Event.Create(
            "Jazz Night",
            "An evening of jazz.",
            "Main Hall",
            startsAt ?? Now.AddDays(7),
            "ZAR",
            seatsPerRow,
            tiers ?? [new PriceTierSpec("Premium", 2, 85_000), new PriceTierSpec("Standard", 3, 45_000)],
            Now);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value;
    }

    public static Seat Seat(this Event evt, string label) =>
        evt.Seats.Single(s => s.Label == label);

    public static List<Seat> Seats(this Event evt, params string[] labels) =>
        labels.Select(evt.Seat).ToList();

    public static Hold PlaceHold(Event evt, string userId, DateTime now, params string[] labels)
    {
        var result = Hold.Place(evt, userId, evt.Seats(labels), now, Policy);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value;
    }
}
