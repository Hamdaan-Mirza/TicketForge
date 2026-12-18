using Microsoft.EntityFrameworkCore;
using TicketForge.Domain.Events;
using TicketForge.Domain.Orders;
using TicketForge.Domain.Reservations;

namespace TicketForge.Application.Abstractions;

/// <summary>
/// The unit of work used by application services. Implementations must translate provider-specific
/// failures into <see cref="ConcurrencyConflictException"/> and <see cref="UniqueConstraintViolationException"/>.
/// </summary>
public interface IAppDbContext
{
    DbSet<Event> Events { get; }

    DbSet<Seat> Seats { get; }

    DbSet<Hold> Holds { get; }

    DbSet<Order> Orders { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>A row changed between being read and written (optimistic concurrency check failed).</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException()
    {
    }

    public ConcurrencyConflictException(string message)
        : base(message)
    {
    }

    public ConcurrencyConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A write violated a unique index (e.g. two active holds for the same user and event).</summary>
public sealed class UniqueConstraintViolationException : Exception
{
    public UniqueConstraintViolationException()
    {
    }

    public UniqueConstraintViolationException(string message)
        : base(message)
    {
    }

    public UniqueConstraintViolationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
