using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketForge.Application.Abstractions;
using TicketForge.Application.Common;
using TicketForge.Application.Events;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application.Reservations;

/// <summary>
/// Places, extends, releases and expires seat holds. Seat and hold rows carry optimistic concurrency
/// tokens, so when two customers race for the same seat exactly one write succeeds.
/// </summary>
public sealed partial class ReservationService(
    IAppDbContext db,
    TimeProvider time,
    HoldPolicy policy,
    ISeatUpdateNotifier notifier,
    ILogger<ReservationService> logger)
{
    public static readonly Error SeatsTakenConcurrently = Error.Conflict(
        "hold.seats_unavailable",
        "Someone else just reserved one or more of those seats. Please choose again.");

    public static readonly Error HoldChangedConcurrently = Error.Conflict(
        "hold.concurrent_update",
        "Your hold was changed by another request. Please refresh and try again.");

    public async Task<Result<HoldDto>> HoldSeatsAsync(
        string userId,
        Guid eventId,
        IReadOnlyCollection<Guid>? seatIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        if (seatIds is null || seatIds.Count == 0)
        {
            return Error.Validation("hold.no_seats", "Select at least one seat.");
        }

        // Bound the query size before touching the database.
        if (seatIds.Count > policy.MaxSeatsPerHold)
        {
            return Error.Validation("hold.too_many_seats", $"You can hold at most {policy.MaxSeatsPerHold} seats at a time.");
        }

        var distinct = seatIds.Distinct().ToList();
        if (distinct.Count != seatIds.Count)
        {
            return Error.Validation("hold.duplicate_seats", "The same seat was requested more than once.");
        }

        var evt = await db.Events.FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
        if (evt is null)
        {
            return EventErrors.NotFound;
        }

        var seats = await db.Seats
            .Where(s => s.EventId == eventId && distinct.Contains(s.Id))
            .ToListAsync(cancellationToken);

        if (seats.Count != distinct.Count)
        {
            return Error.Validation("hold.unknown_seats", "One or more seats do not exist for this event.");
        }

        return await PlaceAsync(evt, userId, seats, cancellationToken);
    }

    public async Task<Result<HoldDto>> HoldBestAvailableAsync(
        string userId,
        Guid eventId,
        int quantity,
        string? tierName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var evt = await db.Events.FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
        if (evt is null)
        {
            return EventErrors.NotFound;
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (!evt.IsOnSaleAt(now))
        {
            return HoldErrors.SalesClosed;
        }

        var seats = await db.Seats.Where(s => s.EventId == eventId).ToListAsync(cancellationToken);
        var found = BestAvailableSeatFinder.Find(evt, seats, quantity, tierName, now, policy.MaxSeatsPerHold);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        return await PlaceAsync(evt, userId, found.Value, cancellationToken);
    }

    public async Task<Result<HoldDto>> GetAsync(string userId, Guid holdId, CancellationToken cancellationToken = default)
    {
        var hold = await db.Holds.AsNoTracking()
            .FirstOrDefaultAsync(h => h.Id == holdId && h.UserId == userId, cancellationToken);
        if (hold is null)
        {
            return HoldErrors.NotFound; // also returned for other users' holds: never leak existence
        }

        var evt = await db.Events.AsNoTracking().FirstAsync(e => e.Id == hold.EventId, cancellationToken);
        var seats = await LoadSeatsAsync(hold, tracked: false, cancellationToken);
        return hold.ToDto(evt, seats, time.GetUtcNow().UtcDateTime, policy);
    }

    /// <summary>The user's currently active hold for an event, if any.</summary>
    public async Task<HoldDto?> GetActiveForEventAsync(string userId, Guid eventId, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var hold = await db.Holds.AsNoTracking()
            .Where(h => h.EventId == eventId && h.UserId == userId && h.Status == HoldStatus.Active && h.ExpiresAtUtc > now)
            .FirstOrDefaultAsync(cancellationToken);
        if (hold is null)
        {
            return null;
        }

        var evt = await db.Events.AsNoTracking().FirstAsync(e => e.Id == eventId, cancellationToken);
        var seats = await LoadSeatsAsync(hold, tracked: false, cancellationToken);
        return hold.ToDto(evt, seats, now, policy);
    }

    public async Task<Result<HoldDto>> ExtendAsync(string userId, Guid holdId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadForUpdateAsync(userId, holdId, cancellationToken);
        if (loaded is null)
        {
            return HoldErrors.NotFound;
        }

        var (hold, evt, seats) = loaded.Value;
        var now = time.GetUtcNow().UtcDateTime;

        if (hold.HasLapsedAt(now))
        {
            await ExpireAndSaveAsync(hold, seats, now, cancellationToken);
            return HoldErrors.Expired;
        }

        var extended = hold.Extend(evt, seats, now, policy);
        if (extended.IsFailure)
        {
            return extended.Error!;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return HoldChangedConcurrently;
        }

        return hold.ToDto(evt, seats, now, policy);
    }

    /// <summary>
    /// Gives the seats back. Idempotent: releasing a hold that already ended (released or expired) succeeds.
    /// A hold that was checked out cannot be released.
    /// </summary>
    public async Task<Result> ReleaseAsync(string userId, Guid holdId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadForUpdateAsync(userId, holdId, cancellationToken);
        if (loaded is null)
        {
            return HoldErrors.NotFound;
        }

        var (hold, evt, seats) = loaded.Value;
        var now = time.GetUtcNow().UtcDateTime;

        switch (hold.Status)
        {
            case HoldStatus.Completed:
                return HoldErrors.AlreadyCompleted;
            case HoldStatus.Released or HoldStatus.Expired:
                return Result.Success();
        }

        if (hold.HasLapsedAt(now))
        {
            await ExpireAndSaveAsync(hold, seats, now, cancellationToken);
            return Result.Success();
        }

        var released = hold.Release(seats, now);
        if (released.IsFailure)
        {
            return released.Error!;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return HoldChangedConcurrently;
        }

        await notifier.PublishAsync(Mapping.ToNotification(evt.Id, seats, now), cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Expires holds whose time limit has passed and frees their seats. Called periodically by a background
    /// service; correctness does not depend on it because lapsed holds are already treated as free.
    /// </summary>
    /// <returns>The number of holds expired.</returns>
    public async Task<int> ExpireLapsedHoldsAsync(int batchSize = 200, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        var now = time.GetUtcNow().UtcDateTime;
        var lapsed = await db.Holds
            .Where(h => h.Status == HoldStatus.Active && h.ExpiresAtUtc <= now)
            .OrderBy(h => h.ExpiresAtUtc)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (lapsed.Count == 0)
        {
            return 0;
        }

        var seatIds = lapsed.SelectMany(h => h.SeatIds).Distinct().ToList();
        var seats = await db.Seats.Where(s => seatIds.Contains(s.Id)).ToListAsync(cancellationToken);

        var freedByEvent = new Dictionary<Guid, List<Seat>>();
        foreach (var hold in lapsed)
        {
            var freed = hold.Expire(seats, now);
            if (freed.Count > 0)
            {
                if (!freedByEvent.TryGetValue(hold.EventId, out var list))
                {
                    freedByEvent[hold.EventId] = list = [];
                }

                list.AddRange(freed);
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            // A customer touched one of these holds at the same moment; the next sweep will retry.
            LogSweepConflict(logger, lapsed.Count);
            return 0;
        }

        foreach (var (eventId, freed) in freedByEvent)
        {
            await notifier.PublishAsync(Mapping.ToNotification(eventId, freed, now), cancellationToken);
        }

        return lapsed.Count;
    }

    private async Task<Result<HoldDto>> PlaceAsync(
        Event evt,
        string userId,
        IReadOnlyCollection<Seat> seats,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;

        // Business rule: one active hold per customer per event. Lapsed holds are expired first, in their own
        // save, so the filtered unique index (EventId, UserId) WHERE Status = 'Active' never sees two rows.
        var existing = await db.Holds
            .Where(h => h.EventId == evt.Id && h.UserId == userId && h.Status == HoldStatus.Active)
            .ToListAsync(cancellationToken);

        if (existing.Any(h => h.IsActiveAt(now)))
        {
            return HoldErrors.ActiveHoldExists;
        }

        if (existing.Count > 0)
        {
            var oldSeatIds = existing.SelectMany(h => h.SeatIds).Distinct().ToList();
            var oldSeats = await db.Seats.Where(s => oldSeatIds.Contains(s.Id)).ToListAsync(cancellationToken);
            var freed = existing.SelectMany(h => h.Expire(oldSeats, now)).ToList();
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (ConcurrencyConflictException)
            {
                return HoldChangedConcurrently;
            }

            if (freed.Count > 0)
            {
                await notifier.PublishAsync(Mapping.ToNotification(evt.Id, freed, now), cancellationToken);
            }
        }

        var placed = Hold.Place(evt, userId, seats, now, policy);
        if (placed.IsFailure)
        {
            return placed.Error!;
        }

        var hold = placed.Value;
        db.Holds.Add(hold);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return SeatsTakenConcurrently;
        }
        catch (UniqueConstraintViolationException)
        {
            return HoldErrors.ActiveHoldExists; // the same customer raced themselves (e.g. double click)
        }

        LogHoldPlaced(logger, hold.Id, evt.Id, seats.Count);
        await notifier.PublishAsync(Mapping.ToNotification(evt.Id, seats, now), cancellationToken);
        return hold.ToDto(evt, seats, now, policy);
    }

    private async Task<(Hold Hold, Event Event, List<Seat> Seats)?> LoadForUpdateAsync(
        string userId,
        Guid holdId,
        CancellationToken cancellationToken)
    {
        var hold = await db.Holds.FirstOrDefaultAsync(h => h.Id == holdId && h.UserId == userId, cancellationToken);
        if (hold is null)
        {
            return null;
        }

        var evt = await db.Events.FirstAsync(e => e.Id == hold.EventId, cancellationToken);
        var seats = await LoadSeatsAsync(hold, tracked: true, cancellationToken);
        return (hold, evt, seats);
    }

    private Task<List<Seat>> LoadSeatsAsync(Hold hold, bool tracked, CancellationToken cancellationToken)
    {
        var ids = hold.SeatIds.ToList();
        var query = db.Seats.Where(s => ids.Contains(s.Id));
        return (tracked ? query : query.AsNoTracking()).ToListAsync(cancellationToken);
    }

    private async Task ExpireAndSaveAsync(Hold hold, List<Seat> seats, DateTime now, CancellationToken cancellationToken)
    {
        var freed = hold.Expire(seats, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return; // someone else (e.g. the sweeper) already expired it
        }

        if (freed.Count > 0)
        {
            await notifier.PublishAsync(Mapping.ToNotification(hold.EventId, freed, now), cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Hold {HoldId} placed on {SeatCount} seats for event {EventId}")]
    private static partial void LogHoldPlaced(ILogger logger, Guid holdId, Guid eventId, int seatCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Concurrency conflict while expiring {HoldCount} holds; will retry")]
    private static partial void LogSweepConflict(ILogger logger, int holdCount);
}
