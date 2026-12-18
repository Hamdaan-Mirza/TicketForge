namespace TicketForge.Domain.Reservations;

/// <summary>Business limits for seat holds. Configurable per deployment.</summary>
public sealed record HoldPolicy
{
    public static readonly HoldPolicy Default = new();

    /// <summary>How long seats stay held before they are released back to sale.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(10);

    public int MaxSeatsPerHold { get; init; } = 8;

    /// <summary>
    /// How many times a customer may extend a hold. WCAG 2.2.1 (Timing Adjustable) asks that users can extend
    /// a time limit at least ten times, so the default is 10.
    /// </summary>
    public int MaxExtensions { get; init; } = 10;

    public void Validate()
    {
        if (Duration <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("Hold duration must be positive.");
        }

        if (MaxSeatsPerHold < 1)
        {
            throw new InvalidOperationException("MaxSeatsPerHold must be at least 1.");
        }

        if (MaxExtensions < 0)
        {
            throw new InvalidOperationException("MaxExtensions cannot be negative.");
        }
    }
}
