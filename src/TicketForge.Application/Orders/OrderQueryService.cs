using Microsoft.EntityFrameworkCore;
using TicketForge.Application.Abstractions;
using TicketForge.Application.Common;
using TicketForge.Domain.Common;
using TicketForge.Domain.Orders;

namespace TicketForge.Application.Orders;

public sealed class OrderQueryService(IAppDbContext db)
{
    /// <summary>The user's orders, newest first.</summary>
    public async Task<IReadOnlyList<OrderDto>> ListForUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        var orders = await db.Orders.AsNoTracking()
            .Where(o => o.UserId == userId)
            .OrderByDescending(o => o.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var eventIds = orders.Select(o => o.EventId).Distinct().ToList();
        var events = await db.Events.AsNoTracking()
            .Where(e => eventIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, cancellationToken);

        return orders.Select(o => o.ToDto(events[o.EventId])).ToList();
    }

    public async Task<Result<OrderDto>> GetAsync(string userId, Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == orderId && o.UserId == userId, cancellationToken);
        if (order is null)
        {
            return OrderErrors.NotFound; // other users' orders are indistinguishable from missing ones
        }

        var evt = await db.Events.AsNoTracking().FirstAsync(e => e.Id == order.EventId, cancellationToken);
        return order.ToDto(evt);
    }
}
