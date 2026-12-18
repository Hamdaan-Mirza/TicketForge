using TicketForge.Domain.Common;
using TicketForge.Domain.Events;

namespace TicketForge.Domain.Reservations;

public enum HoldStatus
{
    Active,
    Released,
    Expired,
    Completed,
}

/// <summary>A customer's temporary, time-limited claim on a set of seats, pending checkout.</summary>
public sealed class Hold
{
    private Hold()
    {
        UserId = string.Empty;
        SeatIds = [];
    }

    public Guid Id { get; private set; }

    public Guid EventId { get; private set; }

    public string UserId { get; private set; }

    public List<Guid> SeatIds { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime ExpiresAtUtc { get; private set; }

    public HoldStatus Status { get; private set; }

    public int ExtensionCount { get; private set; }

    /// <summary>Optimistic concurrency token; changes on every state transition.</summary>
    public Guid Version { get; private set; }

    public bool IsActiveAt(DateTime nowUtc) => Status == HoldStatus.Active && ExpiresAtUtc > nowUtc;

    /// <summary>Has the time limit passed while the hold is still recorded as active?</summary>
    public bool HasLapsedAt(DateTime nowUtc) => Status == HoldStatus.Active && ExpiresAtUtc <= nowUtc;

    public int ExtensionsRemaining(HoldPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return Math.Max(0, policy.MaxExtensions - ExtensionCount);
    }

    /// <summary>Places a hold on <paramref name="seats"/>, which must all be available and belong to the event.</summary>
    public static Result<Hold> Place(
        Event evt,
        string userId,
        IReadOnlyCollection<Seat> seats,
        DateTime nowUtc,
        HoldPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(seats);
        ArgumentNullException.ThrowIfNull(policy);

        if (!evt.IsOnSaleAt(nowUtc))
        {
            return HoldErrors.SalesClosed;
        }

        if (seats.Count == 0)
        {
            return Error.Validation("hold.no_seats", "Select at least one seat.");
        }

        if (seats.Count > policy.MaxSeatsPerHold)
        {
            return Error.Validation(
                "hold.too_many_seats",
                $"You can hold at most {policy.MaxSeatsPerHold} seats at a time.");
        }

        if (seats.Select(s => s.Id).Distinct().Count() != seats.Count)
        {
            return Error.Validation("hold.duplicate_seats", "The same seat was requested more than once.");
        }

        if (seats.Any(s => s.EventId != evt.Id))
        {
            return Error.Validation("hold.wrong_event", "One or more seats do not belong to this event.");
        }

        var unavailable = seats.Where(s => !s.IsAvailableAt(nowUtc)).OrderBy(s => s.RowIndex).ThenBy(s => s.Number).ToList();
        if (unavailable.Count > 0)
        {
            var labels = string.Join(", ", unavailable.Select(s => s.Label));
            return Error.Conflict(
                "hold.seats_unavailable",
                unavailable.Count == 1
                    ? $"Seat {labels} is no longer available."
                    : $"Seats {labels} are no longer available.");
        }

        var hold = new Hold
        {
            Id = Guid.NewGuid(),
            EventId = evt.Id,
            UserId = userId,
            SeatIds = seats.Select(s => s.Id).ToList(),
            CreatedAtUtc = nowUtc,
            ExpiresAtUtc = Min(nowUtc + policy.Duration, evt.StartsAtUtc),
            Status = HoldStatus.Active,
            Version = Guid.NewGuid(),
        };

        foreach (var seat in seats)
        {
            seat.PlaceHold(hold.Id, hold.ExpiresAtUtc, nowUtc);
        }

        return hold;
    }

    /// <summary>Restarts the time limit. Limited by <see cref="HoldPolicy.MaxExtensions"/>.</summary>
    public Result Extend(Event evt, IEnumerable<Seat> seats, DateTime nowUtc, HoldPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(seats);
        ArgumentNullException.ThrowIfNull(policy);

        var notActive = EnsureActive(nowUtc);
        if (notActive is not null)
        {
            return notActive;
        }

        if (!evt.IsOnSaleAt(nowUtc))
        {
            return HoldErrors.SalesClosed;
        }

        if (ExtensionCount >= policy.MaxExtensions)
        {
            return Error.Conflict(
                "hold.extension_limit",
                "This hold cannot be extended any further. Please complete your purchase.");
        }

        ExtensionCount++;
        ExpiresAtUtc = Min(nowUtc + policy.Duration, evt.StartsAtUtc);
        Version = Guid.NewGuid();
        foreach (var seat in SeatsOfThisHold(seats))
        {
            seat.ExtendHold(Id, ExpiresAtUtc);
        }

        return Result.Success();
    }

    /// <summary>Customer gives the seats back.</summary>
    public Result Release(IEnumerable<Seat> seats, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(seats);

        var notActive = EnsureActive(nowUtc);
        if (notActive is not null)
        {
            return notActive;
        }

        Status = HoldStatus.Released;
        Version = Guid.NewGuid();
        ReleaseSeats(seats);
        return Result.Success();
    }

    /// <summary>Marks a lapsed hold as expired and frees any seats it still owns.</summary>
    /// <returns>The seats that were freed.</returns>
    public IReadOnlyList<Seat> Expire(IEnumerable<Seat> seats, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(seats);
        if (!HasLapsedAt(nowUtc))
        {
            throw new InvalidOperationException("Only a lapsed active hold can be expired.");
        }

        Status = HoldStatus.Expired;
        Version = Guid.NewGuid();
        return ReleaseSeats(seats);
    }

    internal void Complete()
    {
        Status = HoldStatus.Completed;
        Version = Guid.NewGuid();
    }

    /// <summary>Returns the error describing why the hold cannot be used, or null if it is active.</summary>
    internal Error? EnsureActive(DateTime nowUtc) => Status switch
    {
        HoldStatus.Active when ExpiresAtUtc > nowUtc => null,
        HoldStatus.Active or HoldStatus.Expired => HoldErrors.Expired,
        HoldStatus.Released => HoldErrors.Released,
        HoldStatus.Completed => HoldErrors.AlreadyCompleted,
        _ => throw new InvalidOperationException($"Unknown hold status {Status}."),
    };

    private List<Seat> ReleaseSeats(IEnumerable<Seat> seats)
    {
        var freed = new List<Seat>();
        foreach (var seat in SeatsOfThisHold(seats))
        {
            if (seat.ReleaseHold(Id))
            {
                freed.Add(seat);
            }
        }

        return freed;
    }

    private IEnumerable<Seat> SeatsOfThisHold(IEnumerable<Seat> seats)
    {
        var mine = SeatIds.ToHashSet();
        return seats.Where(s => mine.Contains(s.Id) && s.IsHeldBy(Id));
    }

    private static DateTime Min(DateTime a, DateTime b) => a <= b ? a : b;
}

public static class HoldErrors
{
    public static readonly Error SalesClosed =
        Error.Conflict("event.sales_closed", "Ticket sales for this event have closed.");

    public static readonly Error Expired =
        Error.Gone("hold.expired", "Your hold has expired and the seats were released. Please select seats again.");

    public static readonly Error Released =
        Error.Conflict("hold.released", "This hold was released.");

    public static readonly Error AlreadyCompleted =
        Error.Conflict("hold.completed", "This hold has already been checked out.");

    public static readonly Error NotFound =
        Error.NotFound("hold.not_found", "Hold not found.");

    public static readonly Error ActiveHoldExists =
        Error.Conflict(
            "hold.active_hold_exists",
            "You already have seats held for this event. Complete or release that hold first.");
}
