using TicketForge.Domain.Common;
using TicketForge.Domain.Events;
using static TicketForge.Domain.Tests.TestData;

namespace TicketForge.Domain.Tests;

public class EventTests
{
    private static Result<Event> Create(
        string? name = "Jazz Night",
        string? description = "",
        string? venue = "Main Hall",
        DateTime? startsAt = null,
        string? currency = "ZAR",
        int seatsPerRow = 10,
        IReadOnlyList<PriceTierSpec>? tiers = null,
        bool noTiers = false) =>
        Event.Create(
            name,
            description,
            venue,
            startsAt ?? Now.AddDays(1),
            currency,
            seatsPerRow,
            noTiers ? null : tiers ?? [new PriceTierSpec("Standard", 2, 10_000)],
            Now);

    [Fact]
    public void Create_generates_seats_for_every_row_and_tier()
    {
        var evt = CreateEvent(seatsPerRow: 10);

        Assert.Equal(5, evt.RowCount);
        Assert.Equal(50, evt.Seats.Count);
        Assert.All(evt.Seats, s => Assert.Equal(SeatStatus.Available, s.Status));
        Assert.All(evt.Seats, s => Assert.Equal(evt.Id, s.EventId));
        Assert.Equal(50, evt.Seats.Select(s => s.Id).Distinct().Count());
        Assert.Equal(["A", "B", "C", "D", "E"], evt.Seats.Select(s => s.Row).Distinct().ToArray());
        Assert.Equal(Enumerable.Range(1, 10), evt.Seats.Where(s => s.Row == "A").Select(s => s.Number));
    }

    [Fact]
    public void Create_assigns_tiers_front_to_back()
    {
        var evt = CreateEvent();

        Assert.All(evt.Seats.Where(s => s.Row is "A" or "B"), s => Assert.Equal(("Premium", 85_000L), (s.TierName, s.PriceMinor)));
        Assert.All(evt.Seats.Where(s => s.Row is "C" or "D" or "E"), s => Assert.Equal(("Standard", 45_000L), (s.TierName, s.PriceMinor)));

        Assert.Collection(
            evt.Tiers,
            t => Assert.Equal((0, "Premium", "A", "B", 2), (t.Position, t.Name, t.FirstRow, t.LastRow, t.RowCount)),
            t => Assert.Equal((1, "Standard", "C", "E", 3), (t.Position, t.Name, t.FirstRow, t.LastRow, t.RowCount)));
    }

    [Fact]
    public void Create_trims_text_fields()
    {
        var evt = Create(name: "  Jazz  ", venue: "  Hall ", description: "  Fun  ", tiers: [new PriceTierSpec("  VIP ", 1, 100)]).Value;

        Assert.Equal("Jazz", evt.Name);
        Assert.Equal("Hall", evt.Venue);
        Assert.Equal("Fun", evt.Description);
        Assert.Equal("VIP", evt.Tiers[0].Name);
        Assert.All(evt.Seats, s => Assert.Equal("VIP", s.TierName));
    }

    [Fact]
    public void Create_allows_a_missing_description()
    {
        var evt = Create(description: null).Value;
        Assert.Equal(string.Empty, evt.Description);
    }

    [Fact]
    public void Create_supports_the_maximum_layout()
    {
        var evt = Create(seatsPerRow: Event.MaxSeatsPerRow, tiers: [new PriceTierSpec("All", Event.MaxRows, 100)]).Value;

        Assert.Equal(Event.MaxRows * Event.MaxSeatsPerRow, evt.Seats.Count);
        Assert.Equal("Z", evt.Tiers[0].LastRow);
    }

    [Theory]
    [InlineData(null, "Name")]
    [InlineData("ab", "Name")]
    [InlineData("   ", "Name")]
    public void Create_rejects_invalid_names(string? name, string field) =>
        AssertFieldError(Create(name: name), field);

    [Fact]
    public void Create_rejects_overlong_fields()
    {
        AssertFieldError(Create(name: new string('x', Event.NameMaxLength + 1)), "Name");
        AssertFieldError(Create(venue: new string('x', Event.VenueMaxLength + 1)), "Venue");
        AssertFieldError(Create(description: new string('x', Event.DescriptionMaxLength + 1)), "Description");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("x")]
    public void Create_rejects_invalid_venues(string? venue) => AssertFieldError(Create(venue: venue), "Venue");

    [Fact]
    public void Create_rejects_events_starting_now_or_in_the_past()
    {
        AssertFieldError(Create(startsAt: Now), "StartsAtUtc");
        AssertFieldError(Create(startsAt: Now.AddMinutes(-1)), "StartsAtUtc");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("zar")]
    [InlineData("RAND")]
    public void Create_rejects_invalid_currency(string? currency) => AssertFieldError(Create(currency: currency), "Currency");

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(Event.MaxSeatsPerRow + 1)]
    public void Create_rejects_invalid_seats_per_row(int seatsPerRow) =>
        AssertFieldError(Create(seatsPerRow: seatsPerRow), "SeatsPerRow");

    [Fact]
    public void Create_requires_at_least_one_tier()
    {
        AssertFieldError(Create(noTiers: true), "Tiers");
        AssertFieldError(Create(tiers: []), "Tiers");
    }

    [Fact]
    public void Create_rejects_too_many_tiers()
    {
        var tiers = Enumerable.Range(1, Event.MaxTiers + 1).Select(i => new PriceTierSpec($"T{i}", 1, 100)).ToList();
        AssertFieldError(Create(tiers: tiers), "Tiers");
    }

    [Fact]
    public void Create_rejects_duplicate_tier_names_ignoring_case() =>
        AssertFieldError(Create(tiers: [new PriceTierSpec("VIP", 1, 100), new PriceTierSpec("vip", 1, 100)]), "Tiers[1].Name");

    [Fact]
    public void Create_rejects_invalid_tier_values()
    {
        AssertFieldError(Create(tiers: [new PriceTierSpec("", 1, 100)]), "Tiers[0].Name");
        AssertFieldError(Create(tiers: [new PriceTierSpec(new string('x', PriceTier.NameMaxLength + 1), 1, 100)]), "Tiers[0].Name");
        AssertFieldError(Create(tiers: [new PriceTierSpec("VIP", 0, 100)]), "Tiers[0].RowCount");
        AssertFieldError(Create(tiers: [new PriceTierSpec("VIP", 1, 0)]), "Tiers[0].Price");
        AssertFieldError(Create(tiers: [new PriceTierSpec("VIP", 1, Event.MaxPriceMinor + 1)]), "Tiers[0].Price");
    }

    [Fact]
    public void Create_rejects_more_than_the_maximum_rows_without_overflowing()
    {
        AssertFieldError(Create(tiers: [new PriceTierSpec("A", 20, 100), new PriceTierSpec("B", 7, 100)]), "Tiers");
        AssertFieldError(Create(tiers: [new PriceTierSpec("A", int.MaxValue, 100), new PriceTierSpec("B", int.MaxValue, 100)]), "Tiers");
    }

    [Fact]
    public void Create_reports_every_problem_at_once()
    {
        var result = Create(name: "", venue: "", currency: "x", seatsPerRow: 0, startsAt: Now.AddDays(-1));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Validation, result.Error!.Type);
        Assert.Equal(
            ["Currency", "Name", "SeatsPerRow", "StartsAtUtc", "Venue"],
            result.Error.FieldErrors!.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Create_requires_utc_times()
    {
        Assert.Throws<ArgumentException>(() => Event.Create(
            "Jazz Night", null, "Hall", DateTime.SpecifyKind(Now.AddDays(1), DateTimeKind.Local), "ZAR", 5,
            [new PriceTierSpec("A", 1, 1)], Now));
        Assert.Throws<ArgumentException>(() => Event.Create(
            "Jazz Night", null, "Hall", Now.AddDays(1), "ZAR", 5,
            [new PriceTierSpec("A", 1, 1)], DateTime.SpecifyKind(Now, DateTimeKind.Unspecified)));
    }

    [Fact]
    public void Event_is_on_sale_until_it_starts()
    {
        var evt = CreateEvent(startsAt: Now.AddHours(1));

        Assert.True(evt.IsOnSaleAt(Now));
        Assert.True(evt.IsOnSaleAt(Now.AddMinutes(59)));
        Assert.False(evt.IsOnSaleAt(Now.AddHours(1)));
        Assert.False(evt.IsOnSaleAt(Now.AddHours(2)));
    }

    private static void AssertFieldError(Result<Event> result, string field)
    {
        Assert.True(result.IsFailure, "Expected validation to fail.");
        Assert.Equal(ErrorType.Validation, result.Error!.Type);
        Assert.NotNull(result.Error.FieldErrors);
        Assert.True(result.Error.FieldErrors!.ContainsKey(field), $"Expected an error for '{field}', got: {string.Join(", ", result.Error.FieldErrors.Keys)}");
    }
}
