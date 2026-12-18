using System.Security.Cryptography;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;

namespace TicketForge.Domain.Orders;

/// <summary>A completed purchase. Created from an active hold; each seat becomes a ticket.</summary>
public sealed class Order
{
    public const int IdempotencyKeyMaxLength = 64;

    private readonly List<Ticket> _tickets = [];

    private Order()
    {
        UserId = string.Empty;
        IdempotencyKey = string.Empty;
        Currency = string.Empty;
    }

    public Guid Id { get; private set; }

    public string UserId { get; private set; }

    public Guid EventId { get; private set; }

    public Guid HoldId { get; private set; }

    /// <summary>Client-supplied key that makes checkout safe to retry.</summary>
    public string IdempotencyKey { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public long TotalMinor { get; private set; }

    public string Currency { get; private set; }

    public IReadOnlyList<Ticket> Tickets => _tickets;

    public Money Total => new(TotalMinor, Currency);

    public static bool IsValidIdempotencyKey(string? key) =>
        !string.IsNullOrWhiteSpace(key)
        && key.Length <= IdempotencyKeyMaxLength
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');

    /// <summary>Converts the hold into an order, marking every held seat as sold.</summary>
    public static Result<Order> Place(
        Event evt,
        Hold hold,
        IReadOnlyCollection<Seat> seats,
        string idempotencyKey,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(seats);

        if (!IsValidIdempotencyKey(idempotencyKey))
        {
            return OrderErrors.InvalidIdempotencyKey;
        }

        if (hold.EventId != evt.Id)
        {
            throw new InvalidOperationException("Hold does not belong to the event.");
        }

        var holdError = hold.EnsureActive(nowUtc);
        if (holdError is not null)
        {
            return holdError;
        }

        if (!evt.IsOnSaleAt(nowUtc))
        {
            return HoldErrors.SalesClosed;
        }

        var held = seats.Where(s => s.IsHeldBy(hold.Id)).ToList();
        if (held.Count != hold.SeatIds.Count || !held.Select(s => s.Id).ToHashSet().SetEquals(hold.SeatIds))
        {
            // Should be impossible while the hold is active; guards against corrupted state.
            return Error.Conflict("order.seats_mismatch", "Some held seats are no longer reserved for you.");
        }

        var order = new Order
        {
            Id = Guid.NewGuid(),
            UserId = hold.UserId,
            EventId = evt.Id,
            HoldId = hold.Id,
            IdempotencyKey = idempotencyKey,
            CreatedAtUtc = nowUtc,
            Currency = evt.Currency,
        };

        foreach (var seat in held.OrderBy(s => s.RowIndex).ThenBy(s => s.Number))
        {
            seat.MarkSold(hold.Id);
            order._tickets.Add(new Ticket(Ticket.NewCode(), seat.Id, seat.Row, seat.Number, seat.TierName, seat.PriceMinor));
        }

        order.TotalMinor = Money.Sum(order._tickets.Select(t => new Money(t.PriceMinor, evt.Currency)), evt.Currency).MinorUnits;
        hold.Complete();
        return order;
    }
}

/// <summary>One admission. The code is what would be printed on the ticket or encoded in a QR code.</summary>
public sealed class Ticket
{
    // Crockford base32 alphabet: no I, L, O or U so codes are easy to read aloud.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private Ticket()
    {
        Code = string.Empty;
        Row = string.Empty;
        TierName = string.Empty;
    }

    internal Ticket(string code, Guid seatId, string row, int number, string tierName, long priceMinor)
    {
        Code = code;
        SeatId = seatId;
        Row = row;
        Number = number;
        TierName = tierName;
        PriceMinor = priceMinor;
    }

    public string Code { get; private set; }

    public Guid SeatId { get; private set; }

    public string Row { get; private set; }

    public int Number { get; private set; }

    public string TierName { get; private set; }

    public long PriceMinor { get; private set; }

    public string SeatLabel => $"{Row}{Number}";

    /// <summary>Generates a cryptographically random code like "TF-7K2M-9QXD-4B".</summary>
    public static string NewCode()
    {
        Span<char> chars = stackalloc char[10];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return $"TF-{chars[..4]}-{chars[4..8]}-{chars[8..]}";
    }
}

public static class OrderErrors
{
    public static readonly Error InvalidIdempotencyKey = Error.Validation(
        "order.invalid_idempotency_key",
        $"An Idempotency-Key of 1-{Order.IdempotencyKeyMaxLength} characters (letters, digits, '-', '_', '.', ':') is required.");

    public static readonly Error IdempotencyKeyReused = Error.Unprocessable(
        "order.idempotency_key_reused",
        "This Idempotency-Key was already used for a different checkout.");

    public static readonly Error NotFound = Error.NotFound("order.not_found", "Order not found.");
}
