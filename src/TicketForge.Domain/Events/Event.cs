using TicketForge.Domain.Common;

namespace TicketForge.Domain.Events;

/// <summary>A ticketed event with a generated seating plan. Tickets are on sale until the event starts.</summary>
public sealed class Event
{
    public const int NameMinLength = 3;
    public const int NameMaxLength = 120;
    public const int VenueMinLength = 2;
    public const int VenueMaxLength = 120;
    public const int DescriptionMaxLength = 2000;
    public const int MaxRows = 26;
    public const int MaxSeatsPerRow = 40;
    public const int MaxTiers = 5;
    public const long MaxPriceMinor = 100_000_000; // 1,000,000.00 in major units

    private readonly List<PriceTier> _tiers = [];
    private readonly List<Seat> _seats = [];

    private Event()
    {
        Name = string.Empty;
        Description = string.Empty;
        Venue = string.Empty;
        Currency = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; }

    public string Description { get; private set; }

    public string Venue { get; private set; }

    public DateTime StartsAtUtc { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public string Currency { get; private set; }

    public int SeatsPerRow { get; private set; }

    public IReadOnlyList<PriceTier> Tiers => _tiers;

    /// <summary>Seats generated at creation. Queries normally load seats separately.</summary>
    public IReadOnlyCollection<Seat> Seats => _seats;

    public int RowCount => _tiers.Sum(t => t.RowCount);

    public bool IsOnSaleAt(DateTime nowUtc) => StartsAtUtc > nowUtc;

    public static Result<Event> Create(
        string? name,
        string? description,
        string? venue,
        DateTime startsAtUtc,
        string? currency,
        int seatsPerRow,
        IReadOnlyList<PriceTierSpec>? tiers,
        DateTime nowUtc)
    {
        EnsureUtc(startsAtUtc, nameof(startsAtUtc));
        EnsureUtc(nowUtc, nameof(nowUtc));

        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string field, string message)
        {
            if (!errors.TryGetValue(field, out var list))
            {
                errors[field] = list = [];
            }

            list.Add(message);
        }

        var trimmedName = name?.Trim() ?? string.Empty;
        if (trimmedName.Length is < NameMinLength or > NameMaxLength)
        {
            Add("Name", $"Name must be between {NameMinLength} and {NameMaxLength} characters.");
        }

        var trimmedVenue = venue?.Trim() ?? string.Empty;
        if (trimmedVenue.Length is < VenueMinLength or > VenueMaxLength)
        {
            Add("Venue", $"Venue must be between {VenueMinLength} and {VenueMaxLength} characters.");
        }

        var trimmedDescription = description?.Trim() ?? string.Empty;
        if (trimmedDescription.Length > DescriptionMaxLength)
        {
            Add("Description", $"Description must be at most {DescriptionMaxLength} characters.");
        }

        if (startsAtUtc <= nowUtc)
        {
            Add("StartsAtUtc", "The event must start in the future.");
        }

        if (!Money.IsValidCurrency(currency))
        {
            Add("Currency", "Currency must be a three-letter ISO code such as ZAR.");
        }

        if (seatsPerRow is < 1 or > MaxSeatsPerRow)
        {
            Add("SeatsPerRow", $"Seats per row must be between 1 and {MaxSeatsPerRow}.");
        }

        ValidateTiers(tiers, Add);

        if (errors.Count > 0)
        {
            return Error.Validation(
                "event.invalid",
                "The event details are invalid.",
                errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal));
        }

        var evt = new Event
        {
            Id = Guid.NewGuid(),
            Name = trimmedName,
            Description = trimmedDescription,
            Venue = trimmedVenue,
            StartsAtUtc = startsAtUtc,
            CreatedAtUtc = nowUtc,
            Currency = currency!,
            SeatsPerRow = seatsPerRow,
        };

        evt.GenerateLayout(tiers!);
        return evt;
    }

    private static void ValidateTiers(IReadOnlyList<PriceTierSpec>? tiers, Action<string, string> add)
    {
        if (tiers is null || tiers.Count == 0)
        {
            add("Tiers", "At least one price tier is required.");
            return;
        }

        if (tiers.Count > MaxTiers)
        {
            add("Tiers", $"No more than {MaxTiers} price tiers are allowed.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tiers.Count; i++)
        {
            var tier = tiers[i];
            var field = $"Tiers[{i}]";
            var tierName = tier.Name?.Trim() ?? string.Empty;

            if (tierName.Length is 0 or > PriceTier.NameMaxLength)
            {
                add($"{field}.Name", $"Tier name is required and must be at most {PriceTier.NameMaxLength} characters.");
            }
            else if (!names.Add(tierName))
            {
                add($"{field}.Name", $"Tier name '{tierName}' is used more than once.");
            }

            if (tier.RowCount < 1)
            {
                add($"{field}.RowCount", "Each tier needs at least one row.");
            }

            if (tier.PriceMinor is <= 0 or > MaxPriceMinor)
            {
                add($"{field}.Price", "Price must be greater than zero and at most 1,000,000.00.");
            }
        }

        // Sum as long so absurd inputs cannot overflow.
        var totalRows = tiers.Sum(t => (long)Math.Max(t.RowCount, 0));
        if (totalRows > MaxRows)
        {
            add("Tiers", $"The tiers add up to {totalRows} rows; the maximum is {MaxRows}.");
        }
    }

    private void GenerateLayout(IReadOnlyList<PriceTierSpec> tiers)
    {
        var rowIndex = 0;
        for (var position = 0; position < tiers.Count; position++)
        {
            var spec = tiers[position];
            var firstRow = rowIndex;
            for (var r = 0; r < spec.RowCount; r++, rowIndex++)
            {
                for (var number = 1; number <= SeatsPerRow; number++)
                {
                    _seats.Add(new Seat(Id, rowIndex, number, spec.Name.Trim(), spec.PriceMinor, Currency));
                }
            }

            _tiers.Add(new PriceTier(
                position,
                spec.Name.Trim(),
                spec.RowCount,
                spec.PriceMinor,
                Seat.RowLabel(firstRow),
                Seat.RowLabel(rowIndex - 1)));
        }
    }

    private static void EnsureUtc(DateTime value, string paramName)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Date/time values must be UTC.", paramName);
        }
    }
}
