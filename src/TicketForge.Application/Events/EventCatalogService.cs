using Microsoft.EntityFrameworkCore;
using TicketForge.Application.Abstractions;
using TicketForge.Application.Common;
using TicketForge.Domain.Common;
using TicketForge.Domain.Events;

namespace TicketForge.Application.Events;

public sealed record PriceTierInput(string Name, int RowCount, decimal Price);

public sealed record CreateEventCommand(
    string Name,
    string? Description,
    string Venue,
    DateTimeOffset StartsAt,
    string Currency,
    int SeatsPerRow,
    IReadOnlyList<PriceTierInput> Tiers);

public sealed class EventCatalogService(IAppDbContext db, TimeProvider time)
{
    public const int MaxPageSize = 50;
    public const int MaxSearchLength = 100;

    /// <summary>Upcoming events (still on sale), soonest first, optionally filtered by name or venue.</summary>
    public async Task<Result<PagedResult<EventSummaryDto>>> ListUpcomingAsync(
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
        {
            return Error.Validation("paging.invalid_page", "Page must be 1 or greater.");
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            return Error.Validation("paging.invalid_page_size", $"Page size must be between 1 and {MaxPageSize}.");
        }

        var term = search?.Trim();
        if (term?.Length > MaxSearchLength)
        {
            return Error.Validation("events.search_too_long", $"Search text must be at most {MaxSearchLength} characters.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var query = db.Events.AsNoTracking().Where(e => e.StartsAtUtc > now);

        if (!string.IsNullOrEmpty(term))
        {
            var pattern = $"%{EscapeLike(term)}%";
            query = query.Where(e =>
                EF.Functions.Like(e.Name, pattern, LikeEscape) || EF.Functions.Like(e.Venue, pattern, LikeEscape));
        }

        var total = await query.CountAsync(cancellationToken);
        var events = await query
            .OrderBy(e => e.StartsAtUtc)
            .ThenBy(e => e.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var ids = events.Select(e => e.Id).ToList();
        var counts = await db.Seats.AsNoTracking()
            .Where(s => ids.Contains(s.EventId))
            .GroupBy(s => s.EventId)
            .Select(g => new
            {
                EventId = g.Key,
                Total = g.Count(),
                Available = g.Count(s =>
                    s.Status == SeatStatus.Available || (s.Status == SeatStatus.Held && s.HeldUntilUtc <= now)),
            })
            .ToDictionaryAsync(x => x.EventId, cancellationToken);

        var items = events.Select(e =>
        {
            counts.TryGetValue(e.Id, out var c);
            return new EventSummaryDto(
                e.Id,
                e.Name,
                e.Venue,
                e.StartsAtUtc,
                c?.Total ?? 0,
                c?.Available ?? 0,
                new Money(e.Tiers.Min(t => t.PriceMinor), e.Currency),
                new Money(e.Tiers.Max(t => t.PriceMinor), e.Currency));
        }).ToList();

        return new PagedResult<EventSummaryDto>(items, page, pageSize, total);
    }

    /// <summary>Event details with the live seat map.</summary>
    public async Task<Result<EventDetailDto>> GetAsync(Guid eventId, CancellationToken cancellationToken = default)
    {
        var evt = await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken);
        if (evt is null)
        {
            return EventErrors.NotFound;
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.EventId == eventId)
            .OrderBy(s => s.RowIndex)
            .ThenBy(s => s.Number)
            .ToListAsync(cancellationToken);

        var now = time.GetUtcNow().UtcDateTime;
        return new EventDetailDto(
            evt.Id,
            evt.Name,
            evt.Description,
            evt.Venue,
            evt.StartsAtUtc,
            evt.IsOnSaleAt(now),
            evt.Currency,
            evt.SeatsPerRow,
            evt.Tiers.OrderBy(t => t.Position).Select(t => t.ToDto(evt.Currency)).ToList(),
            seats.Select(s => s.ToDto(now)).ToList());
    }

    public async Task<Result<Guid>> CreateAsync(CreateEventCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var tiers = command.Tiers ?? [];
        var priceErrors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var specs = new List<PriceTierSpec>(tiers.Count);
        for (var i = 0; i < tiers.Count; i++)
        {
            var tier = tiers[i];
            if (tier is null)
            {
                priceErrors[$"Tiers[{i}]"] = ["Tier is required."];
                continue;
            }

            if (!TryToMinorUnits(tier.Price, out var minor))
            {
                priceErrors[$"Tiers[{i}].Price"] = ["Price must be a positive amount with at most two decimal places."];
                continue;
            }

            specs.Add(new PriceTierSpec(tier.Name, tier.RowCount, minor));
        }

        if (priceErrors.Count > 0)
        {
            return Error.Validation("event.invalid", "The event details are invalid.", priceErrors);
        }

        var currency = command.Currency?.Trim().ToUpperInvariant();
        var created = Event.Create(
            command.Name,
            command.Description,
            command.Venue,
            command.StartsAt.UtcDateTime,
            currency,
            command.SeatsPerRow,
            specs,
            time.GetUtcNow().UtcDateTime);

        if (created.IsFailure)
        {
            return created.Error!;
        }

        db.Events.Add(created.Value);
        await db.SaveChangesAsync(cancellationToken);
        return created.Value.Id;
    }

    private const char LikeEscapeChar = '\\';
    private static readonly string LikeEscape = LikeEscapeChar.ToString();

    private static string EscapeLike(string value) =>
        value
            .Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
            .Replace("%", LikeEscape + "%", StringComparison.Ordinal)
            .Replace("_", LikeEscape + "_", StringComparison.Ordinal);

    private static bool TryToMinorUnits(decimal price, out long minor)
    {
        minor = 0;
        if (price <= 0 || price > Event.MaxPriceMinor / 100m)
        {
            return false;
        }

        var scaled = price * 100m;
        if (scaled != decimal.Truncate(scaled))
        {
            return false;
        }

        minor = (long)scaled;
        return true;
    }
}

public static class EventErrors
{
    public static readonly Error NotFound = Error.NotFound("event.not_found", "Event not found.");
}
