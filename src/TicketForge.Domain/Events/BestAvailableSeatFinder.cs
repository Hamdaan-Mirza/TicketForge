using TicketForge.Domain.Common;

namespace TicketForge.Domain.Events;

/// <summary>
/// Picks the best block of adjacent seats: the front-most row wins, then the block closest to the centre
/// of the row, then the lowest seat number. Runs in O(seats) per request.
/// </summary>
public static class BestAvailableSeatFinder
{
    public static Result<IReadOnlyList<Seat>> Find(
        Event evt,
        IEnumerable<Seat> seats,
        int quantity,
        string? tierName,
        DateTime nowUtc,
        int maxSeats)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(seats);

        if (quantity < 1 || quantity > maxSeats)
        {
            return Error.Validation("best_available.invalid_quantity", $"Choose between 1 and {maxSeats} seats.");
        }

        if (quantity > evt.SeatsPerRow)
        {
            return Error.Validation(
                "best_available.quantity_exceeds_row",
                $"Rows at this venue have {evt.SeatsPerRow} seats, so at most {evt.SeatsPerRow} adjacent seats can be found.");
        }

        var tier = string.IsNullOrWhiteSpace(tierName) ? null : tierName.Trim();
        if (tier is not null && !evt.Tiers.Any(t => string.Equals(t.Name, tier, StringComparison.OrdinalIgnoreCase)))
        {
            return Error.Validation("best_available.unknown_tier", $"There is no price tier called '{tier}'.");
        }

        var rowCentre = (evt.SeatsPerRow + 1) / 2.0;
        IReadOnlyList<Seat>? best = null;
        (int Row, double Distance, int Start) bestScore = default;

        var rows = seats
            .Where(s => s.EventId == evt.Id)
            .Where(s => tier is null || string.Equals(s.TierName, tier, StringComparison.OrdinalIgnoreCase))
            .GroupBy(s => s.RowIndex)
            .OrderBy(g => g.Key);

        foreach (var row in rows)
        {
            var ordered = row.OrderBy(s => s.Number).ToList();
            // runStart is the index where the current unbroken run of available, consecutive seats began.
            var runStart = 0;
            for (var i = 0; i < ordered.Count; i++)
            {
                if (!ordered[i].IsAvailableAt(nowUtc))
                {
                    runStart = i + 1;
                    continue;
                }

                if (i > runStart && ordered[i].Number != ordered[i - 1].Number + 1)
                {
                    runStart = i; // gap in numbering (e.g. tier filter split the row)
                }

                if (i - runStart + 1 < quantity)
                {
                    continue;
                }

                // Window ends at i and starts at i - quantity + 1.
                var window = ordered.GetRange(i - quantity + 1, quantity);
                var centre = (window[0].Number + window[^1].Number) / 2.0;
                var score = (row.Key, Math.Abs(centre - rowCentre), window[0].Number);
                if (best is null || score.CompareTo(bestScore) < 0)
                {
                    best = window;
                    bestScore = score;
                }
            }

            // The first row that yields any block is the front-most; no later row can beat it.
            if (best is not null)
            {
                break;
            }
        }

        if (best is null)
        {
            var where = tier is null ? string.Empty : $" in {tier}";
            return Error.Conflict(
                "best_available.none",
                $"We couldn't find {quantity} seats together{where}. Try fewer seats or choose seats on the map.");
        }

        return Result<IReadOnlyList<Seat>>.Success(best);
    }
}
