using TicketForge.Domain.Events;

namespace TicketForge.Application.Abstractions;

/// <summary>One seat whose availability changed.</summary>
public sealed record SeatChange(Guid SeatId, string Label, SeatStatus Status);

/// <summary>Published after a successful write that changed seat availability.</summary>
public sealed record SeatsChangedNotification(Guid EventId, IReadOnlyList<SeatChange> Seats);

/// <summary>
/// Pushes seat availability changes to connected clients (SignalR, live Blazor components).
/// Implementations must not throw: a failed broadcast must never fail the business operation.
/// </summary>
public interface ISeatUpdateNotifier
{
    Task PublishAsync(SeatsChangedNotification notification, CancellationToken cancellationToken = default);
}
