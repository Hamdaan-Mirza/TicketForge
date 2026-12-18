using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketForge.Application.Abstractions;
using TicketForge.Application.Common;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Orders;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application.Orders;

/// <summary>
/// Turns an active hold into an order. Idempotent per (user, Idempotency-Key): retrying the same request
/// returns the original order instead of charging twice; reusing a key for another hold is rejected.
/// </summary>
public sealed partial class CheckoutService(
    IAppDbContext db,
    TimeProvider time,
    ISeatUpdateNotifier notifier,
    ILogger<CheckoutService> logger)
{
    public static readonly Error CheckoutConflict = Error.Conflict(
        "checkout.conflict",
        "Your hold changed while checking out. Please refresh and try again.");

    public async Task<Result<CheckoutResult>> CheckoutAsync(
        string userId,
        Guid holdId,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        if (!Order.IsValidIdempotencyKey(idempotencyKey))
        {
            return OrderErrors.InvalidIdempotencyKey;
        }

        var key = idempotencyKey!;
        var replay = await TryReplayAsync(userId, holdId, key, cancellationToken);
        if (replay is not null)
        {
            return replay;
        }

        var hold = await db.Holds.FirstOrDefaultAsync(h => h.Id == holdId && h.UserId == userId, cancellationToken);
        if (hold is null)
        {
            return HoldErrors.NotFound;
        }

        var evt = await db.Events.FirstAsync(e => e.Id == hold.EventId, cancellationToken);
        var seatIds = hold.SeatIds.ToList();
        var seats = await db.Seats.Where(s => seatIds.Contains(s.Id)).ToListAsync(cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;

        if (hold.HasLapsedAt(now))
        {
            var freed = hold.Expire(seats, now);
            await SaveIgnoringConflictAsync(cancellationToken);
            await PublishAsync(evt.Id, freed, now, cancellationToken);
            return HoldErrors.Expired;
        }

        var placed = Order.Place(evt, hold, seats, key, now);
        if (placed.IsFailure)
        {
            // A concurrent request with the same key may have completed this hold between our reads (we read the
            // hold and its seats in separate queries). If so, that order is the answer to this request too.
            return await TryReplayAsync(userId, holdId, key, cancellationToken) ?? placed.Error!;
        }

        var order = placed.Value;
        db.Orders.Add(order);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is ConcurrencyConflictException or UniqueConstraintViolationException)
        {
            // A concurrent retry with the same key may have won the race: return its order if so.
            return await TryReplayAsync(userId, holdId, key, cancellationToken) ?? CheckoutConflict;
        }

        LogOrderPlaced(logger, order.Id, hold.Id, order.Tickets.Count);
        await PublishAsync(evt.Id, seats, now, cancellationToken);
        return new CheckoutResult(order.ToDto(evt), Replayed: false);
    }

    private async Task<Result<CheckoutResult>?> TryReplayAsync(
        string userId,
        Guid holdId,
        string key,
        CancellationToken cancellationToken)
    {
        var existing = await db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.UserId == userId && o.IdempotencyKey == key, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        if (existing.HoldId != holdId)
        {
            return OrderErrors.IdempotencyKeyReused;
        }

        var evt = await db.Events.AsNoTracking().FirstAsync(e => e.Id == existing.EventId, cancellationToken);
        return new CheckoutResult(existing.ToDto(evt), Replayed: true);
    }

    private async Task SaveIgnoringConflictAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            // Already expired by someone else; nothing to do.
        }
    }

    private Task PublishAsync(Guid eventId, IReadOnlyCollection<Seat> seats, DateTime now, CancellationToken cancellationToken) =>
        seats.Count == 0
            ? Task.CompletedTask
            : notifier.PublishAsync(Mapping.ToNotification(eventId, seats, now), cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Order {OrderId} placed from hold {HoldId} with {TicketCount} tickets")]
    private static partial void LogOrderPlaced(ILogger logger, Guid orderId, Guid holdId, int ticketCount);
}
