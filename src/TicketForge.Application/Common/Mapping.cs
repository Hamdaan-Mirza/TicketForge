using TicketForge.Application.Abstractions;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Orders;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application.Common;

internal static class Mapping
{
    public static SeatDto ToDto(this Seat seat, DateTime nowUtc) =>
        new(seat.Id, seat.Row, seat.Number, seat.Label, seat.TierName, seat.Price, seat.StatusAt(nowUtc));

    public static PriceTierDto ToDto(this PriceTier tier, string currency) =>
        new(tier.Name, tier.FirstRow, tier.LastRow, tier.RowCount, new Money(tier.PriceMinor, currency));

    public static HoldDto ToDto(this Hold hold, Event evt, IEnumerable<Seat> seats, DateTime nowUtc, HoldPolicy policy)
    {
        var heldSeats = seats
            .Where(s => hold.SeatIds.Contains(s.Id))
            .OrderBy(s => s.RowIndex)
            .ThenBy(s => s.Number)
            .ToList();

        // A lapsed hold that has not been swept yet is reported as expired.
        var status = hold.HasLapsedAt(nowUtc) ? HoldStatus.Expired : hold.Status;

        return new HoldDto(
            hold.Id,
            hold.EventId,
            evt.Name,
            status,
            hold.ExpiresAtUtc,
            hold.ExtensionsRemaining(policy),
            heldSeats.Select(s => s.ToDto(nowUtc)).ToList(),
            Money.Sum(heldSeats.Select(s => s.Price), evt.Currency));
    }

    public static OrderDto ToDto(this Order order, Event evt) =>
        new(
            order.Id,
            order.EventId,
            evt.Name,
            evt.Venue,
            evt.StartsAtUtc,
            order.CreatedAtUtc,
            order.Total,
            order.Tickets
                .Select(t => new TicketDto(t.Code, t.SeatLabel, t.TierName, new Money(t.PriceMinor, order.Currency)))
                .ToList());

    public static SeatsChangedNotification ToNotification(Guid eventId, IEnumerable<Seat> seats, DateTime nowUtc) =>
        new(
            eventId,
            seats
                .DistinctBy(s => s.Id)
                .Select(s => new SeatChange(s.Id, s.Label, s.StatusAt(nowUtc)))
                .ToList());
}
