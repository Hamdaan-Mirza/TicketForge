using TicketForge.Domain.Common;

namespace TicketForge.Domain.Events;

public enum SeatStatus
{
    Available,
    Held,
    Sold,
}

/// <summary>
/// A single seat for one event. <see cref="Version"/> is an optimistic concurrency token that changes on
/// every state transition, so two requests racing for the same seat cannot both succeed.
/// </summary>
public sealed class Seat
{
    private Seat()
    {
        Row = string.Empty;
        TierName = string.Empty;
        Currency = string.Empty;
    }

    internal Seat(Guid eventId, int rowIndex, int number, string tierName, long priceMinor, string currency)
    {
        Id = Guid.NewGuid();
        EventId = eventId;
        RowIndex = rowIndex;
        Row = RowLabel(rowIndex);
        Number = number;
        TierName = tierName;
        PriceMinor = priceMinor;
        Currency = currency;
        Status = SeatStatus.Available;
        Version = Guid.NewGuid();
    }

    public Guid Id { get; private set; }

    public Guid EventId { get; private set; }

    /// <summary>Zero-based row index; 0 is the front row (closest to the stage).</summary>
    public int RowIndex { get; private set; }

    public string Row { get; private set; }

    public int Number { get; private set; }

    public string TierName { get; private set; }

    public long PriceMinor { get; private set; }

    public string Currency { get; private set; }

    public SeatStatus Status { get; private set; }

    public Guid? HoldId { get; private set; }

    public DateTime? HeldUntilUtc { get; private set; }

    public Guid Version { get; private set; }

    public string Label => $"{Row}{Number}";

    public Money Price => new(PriceMinor, Currency);

    /// <summary>Converts a zero-based row index to a label: 0 → "A", 25 → "Z".</summary>
    public static string RowLabel(int rowIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(rowIndex, Event.MaxRows);
        return ((char)('A' + rowIndex)).ToString();
    }

    /// <summary>
    /// The status a customer should see. A hold that has lapsed but not yet been swept by the background
    /// job is treated as available, so correctness never depends on the sweeper's timing.
    /// </summary>
    public SeatStatus StatusAt(DateTime nowUtc) =>
        Status == SeatStatus.Held && HeldUntilUtc <= nowUtc ? SeatStatus.Available : Status;

    public bool IsAvailableAt(DateTime nowUtc) => StatusAt(nowUtc) == SeatStatus.Available;

    public bool IsHeldBy(Guid holdId) => Status == SeatStatus.Held && HoldId == holdId;

    internal void PlaceHold(Guid holdId, DateTime heldUntilUtc, DateTime nowUtc)
    {
        if (!IsAvailableAt(nowUtc))
        {
            throw new InvalidOperationException($"Seat {Label} is not available.");
        }

        Status = SeatStatus.Held;
        HoldId = holdId;
        HeldUntilUtc = heldUntilUtc;
        Touch();
    }

    internal void ExtendHold(Guid holdId, DateTime heldUntilUtc)
    {
        if (!IsHeldBy(holdId))
        {
            throw new InvalidOperationException($"Seat {Label} is not held by hold {holdId}.");
        }

        HeldUntilUtc = heldUntilUtc;
        Touch();
    }

    /// <summary>Releases the seat if, and only if, it is still held by <paramref name="holdId"/>.</summary>
    /// <returns><c>true</c> if the seat changed.</returns>
    internal bool ReleaseHold(Guid holdId)
    {
        if (!IsHeldBy(holdId))
        {
            return false;
        }

        Status = SeatStatus.Available;
        HoldId = null;
        HeldUntilUtc = null;
        Touch();
        return true;
    }

    internal void MarkSold(Guid holdId)
    {
        if (!IsHeldBy(holdId))
        {
            throw new InvalidOperationException($"Seat {Label} is not held by hold {holdId}.");
        }

        Status = SeatStatus.Sold;
        HeldUntilUtc = null;
        Touch();
    }

    private void Touch() => Version = Guid.NewGuid();
}
