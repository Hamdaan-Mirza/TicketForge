using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application.Common;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public bool HasPreviousPage => Page > 1;

    public bool HasNextPage => Page < TotalPages;
}

public sealed record EventSummaryDto(
    Guid Id,
    string Name,
    string Venue,
    DateTime StartsAtUtc,
    int TotalSeats,
    int AvailableSeats,
    Money FromPrice,
    Money ToPrice);

public sealed record PriceTierDto(string Name, string FirstRow, string LastRow, int RowCount, Money Price);

public sealed record SeatDto(Guid Id, string Row, int Number, string Label, string TierName, Money Price, SeatStatus Status);

public sealed record EventDetailDto(
    Guid Id,
    string Name,
    string Description,
    string Venue,
    DateTime StartsAtUtc,
    bool IsOnSale,
    string Currency,
    int SeatsPerRow,
    IReadOnlyList<PriceTierDto> Tiers,
    IReadOnlyList<SeatDto> Seats)
{
    public int AvailableSeats => Seats.Count(s => s.Status == SeatStatus.Available);
}

public sealed record HoldDto(
    Guid Id,
    Guid EventId,
    string EventName,
    HoldStatus Status,
    DateTime ExpiresAtUtc,
    int ExtensionsRemaining,
    IReadOnlyList<SeatDto> Seats,
    Money Total);

public sealed record TicketDto(string Code, string Seat, string TierName, Money Price);

public sealed record OrderDto(
    Guid Id,
    Guid EventId,
    string EventName,
    string Venue,
    DateTime EventStartsAtUtc,
    DateTime CreatedAtUtc,
    Money Total,
    IReadOnlyList<TicketDto> Tickets);

public sealed record CheckoutResult(OrderDto Order, bool Replayed);
