using Microsoft.AspNetCore.SignalR;
using TicketForge.Application.Abstractions;

namespace TicketForge.Web.Realtime;

public interface ISeatHubClient
{
    Task SeatsChanged(SeatsChangedNotification notification);
}

/// <summary>
/// Public, read-only hub: clients join an event's group to receive live seat availability.
/// Seat availability is public information, so no authentication is required.
/// </summary>
public sealed class SeatHub : Hub<ISeatHubClient>
{
    public const string Path = "/hubs/seats";

    public static string GroupName(Guid eventId) => $"event:{eventId:N}";

    public Task JoinEvent(Guid eventId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupName(eventId));

    public Task LeaveEvent(Guid eventId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(eventId));
}

/// <summary>
/// Fans seat changes out to SignalR clients and to live Blazor components on this server.
/// Never throws: a failed broadcast must not fail the purchase that triggered it.
/// </summary>
public sealed partial class SeatUpdateBroadcaster(
    IHubContext<SeatHub, ISeatHubClient> hub,
    ILogger<SeatUpdateBroadcaster> logger) : ISeatUpdateNotifier
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, List<Subscription>> _subscribers = [];

    /// <summary>Registers an in-process listener for one event. Dispose the result to unsubscribe.</summary>
    public IDisposable Subscribe(Guid eventId, Func<SeatsChangedNotification, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new Subscription(this, eventId, handler);
        lock (_gate)
        {
            if (!_subscribers.TryGetValue(eventId, out var list))
            {
                _subscribers[eventId] = list = [];
            }

            list.Add(subscription);
        }

        return subscription;
    }

    internal int SubscriberCount(Guid eventId)
    {
        lock (_gate)
        {
            return _subscribers.TryGetValue(eventId, out var list) ? list.Count : 0;
        }
    }

    public async Task PublishAsync(SeatsChangedNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (notification.Seats.Count == 0)
        {
            return;
        }

        try
        {
            await hub.Clients.Group(SeatHub.GroupName(notification.EventId)).SeatsChanged(notification);
        }
        catch (Exception ex)
        {
            LogBroadcastFailed(logger, ex, notification.EventId);
        }

        Subscription[] snapshot;
        lock (_gate)
        {
            snapshot = _subscribers.TryGetValue(notification.EventId, out var list) ? [.. list] : [];
        }

        foreach (var subscription in snapshot)
        {
            try
            {
                await subscription.Handler(notification);
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(logger, ex, notification.EventId);
            }
        }
    }

    private void Unsubscribe(Subscription subscription)
    {
        lock (_gate)
        {
            if (_subscribers.TryGetValue(subscription.EventId, out var list)
                && list.Remove(subscription)
                && list.Count == 0)
            {
                _subscribers.Remove(subscription.EventId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to broadcast seat changes for event {EventId}")]
    private static partial void LogBroadcastFailed(ILogger logger, Exception exception, Guid eventId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A seat change subscriber failed for event {EventId}")]
    private static partial void LogSubscriberFailed(ILogger logger, Exception exception, Guid eventId);

    private sealed class Subscription(SeatUpdateBroadcaster owner, Guid eventId, Func<SeatsChangedNotification, Task> handler)
        : IDisposable
    {
        private int _disposed;

        public Guid EventId { get; } = eventId;

        public Func<SeatsChangedNotification, Task> Handler { get; } = handler;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Unsubscribe(this);
            }
        }
    }
}
